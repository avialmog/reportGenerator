using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record ProcedureOutcome(ReportResult Result, IReadOnlyDictionary<string, object?> Outputs, bool MoreResultSets);

/// <summary>קורא את המבנה של מסד הנתונים ומריץ שאילתות ופרוצדורות.</summary>
public sealed class SqlServerDatabase(IConfiguration config)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private DatabaseSchema? _schema;

    public async Task<DatabaseSchema> GetSchemaAsync(bool refresh, CancellationToken ct)
    {
        if (!refresh && _schema is { } ready) return ready;
        await _lock.WaitAsync(ct);
        try
        {
            if (!refresh && _schema is { } other) return other;
            await using var db = await OpenAsync(ct);
            var tables = await ReadTablesAsync(db, ct);
            var ids = tables.Select(t => t.Id).ToHashSet();
            var keys = (await ReadKeysAsync(db, ct)).Where(k => ids.Contains(k.Child) && ids.Contains(k.Parent)).ToList();
            var procedures = config.GetValue("Reports:AllowProcedures", true) ? await ReadProceduresAsync(db, ct) : [];
            return _schema = new DatabaseSchema(tables, keys, procedures);
        }
        finally { _lock.Release(); }
    }

    public async Task<ReportResult> QueryAsync(ReportQuery query, int limit, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var cmd = Command(db, query.Sql);
        foreach (var (name, value) in query.Parameters) AddParameter(cmd, name, value);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<object?[]>();
        while (rows.Count <= limit && await reader.ReadAsync(ct)) rows.Add(ReadRow(reader));
        return Limited(query.Columns, rows, limit);
    }

    public async Task<ProcedureOutcome> ExecuteAsync(Procedure procedure, IReadOnlyList<BoundArgument> arguments, int limit, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var cmd = Command(db, $"{SqlBuilder.Quote(procedure.Schema)}.{SqlBuilder.Quote(procedure.Name)}");
        cmd.CommandType = CommandType.StoredProcedure;
        var outputs = new List<DbParameter>();
        foreach (var a in arguments)
        {
            var p = AddParameter(cmd, a.Parameter.Name, a.Value, a.Parameter.SqlType);
            if (!a.Parameter.IsOutput) continue;
            p.Direction = ParameterDirection.InputOutput;
            if (a.Parameter.Kind == FieldKind.Text) p.Size = -1;
            if (a.Parameter.SqlType is "decimal" or "numeric") { p.Precision = a.Parameter.Precision; p.Scale = a.Parameter.Scale; }
            outputs.Add(p);
        }

        IReadOnlyList<OutputColumn> columns = [];
        var rows = new List<object?[]>();
        var sets = 0;
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            do
            {
                if (reader.FieldCount == 0) continue;
                if (++sets == 1) columns = ResultColumns(reader);
                // קוראים עד הסוף גם מעבר למגבלה: עצירה באמצע הייתה קוטעת את הפרוצדורה לפני שסיימה
                while (await reader.ReadAsync(ct)) if (sets == 1 && rows.Count <= limit) rows.Add(ReadRow(reader));
            }
            while (await reader.NextResultAsync(ct));
        }
        var values = outputs.ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value);
        return new ProcedureOutcome(Limited(columns, rows, limit), values, sets > 1);
    }

    private static ReportResult Limited(IReadOnlyList<OutputColumn> columns, List<object?[]> rows, int limit)
    {
        var truncated = rows.Count > limit;
        if (truncated) rows.RemoveRange(limit, rows.Count - limit);
        return new ReportResult(columns, rows, truncated);
    }

    private static List<OutputColumn> ResultColumns(DbDataReader reader)
    {
        var used = new HashSet<string>();
        var columns = new List<OutputColumn>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            if (string.IsNullOrWhiteSpace(name)) name = $"עמודה {i + 1}";
            var unique = name;
            for (var n = 2; !used.Add(unique); n++) unique = $"{name} ({n})";
            columns.Add(new OutputColumn(unique, Type.GetTypeCode(reader.GetFieldType(i)) switch
            {
                TypeCode.Byte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 => FieldKind.Integer,
                TypeCode.Decimal or TypeCode.Double or TypeCode.Single => FieldKind.Decimal,
                TypeCode.DateTime => FieldKind.Date,
                TypeCode.Boolean => FieldKind.Boolean,
                TypeCode.String => FieldKind.Text,
                _ => FieldKind.Other,
            }, new FieldFormat()));
        }
        return columns;
    }

    private static object?[] ReadRow(DbDataReader reader)
    {
        var row = new object?[reader.FieldCount];
        for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i) is byte[] ? "(נתון בינארי)" : reader.GetValue(i);
        return row;
    }

    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        var text = config.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(text)) throw new ReportException("לא הוגדר חיבור למסד הנתונים. יש להגדיר את ConnectionStrings:Default (ראו README).");
        DbConnection db = new SqlConnection(text);
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }

    private DbCommand Command(DbConnection db, string sql)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = config.GetValue("Reports:TimeoutSeconds", 60);
        return cmd;
    }

    private static DbParameter AddParameter(DbCommand cmd, string name, object? value, string? sqlType = null)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        // הסוג נקבע לפני הערך, כדי שגם NULL יישלח עם הסוג הנכון
        DbType? type = sqlType switch
        {
            "tinyint" or "smallint" or "int" or "bigint" => DbType.Int64,
            "decimal" or "numeric" or "money" or "smallmoney" => DbType.Decimal,
            "float" or "real" => DbType.Double,
            "date" or "datetime" or "datetime2" or "smalldatetime" => DbType.DateTime2,
            "datetimeoffset" => DbType.DateTimeOffset,
            "bit" => DbType.Boolean,
            "uniqueidentifier" => DbType.Guid,
            "char" or "varchar" or "nchar" or "nvarchar" => DbType.String,
            null when value is DateTime => DbType.DateTime2,
            _ => null,
        };
        if (type is { } t) p.DbType = t;
        p.Value = (type == DbType.Double && value is decimal d ? (double)d : value) ?? DBNull.Value;
        cmd.Parameters.Add(p);
        return p;
    }

    // הצירוף ל-sys.types לפי system_type_id נותן את סוג הבסיס גם לשדות עם סוג שהמשתמש הגדיר
    private async Task<List<Table>> ReadTablesAsync(DbConnection db, CancellationToken ct)
    {
        var rows = await ReadAsync(db, """
            SELECT s.name, o.name, RTRIM(o.type), c.name, ty.name, CAST(CASE WHEN pk.column_id IS NULL THEN 0 ELSE 1 END AS bit)
            FROM sys.objects AS o
            JOIN sys.schemas AS s ON s.schema_id = o.schema_id
            JOIN sys.columns AS c ON c.object_id = o.object_id
            JOIN sys.types AS ty ON ty.user_type_id = c.system_type_id
            LEFT JOIN (
                SELECT ic.object_id, ic.column_id
                FROM sys.index_columns AS ic
                JOIN sys.indexes AS i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                WHERE i.is_primary_key = 1
            ) AS pk ON pk.object_id = c.object_id AND pk.column_id = c.column_id
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
            ORDER BY s.name, o.name, c.column_id
            """, ct);
        return rows.GroupBy(r => (Schema: (string)r[0]!, Name: (string)r[1]!, IsView: (string)r[2]! == "V"))
            .Select(g => new Table(g.Key.Schema, g.Key.Name, g.Key.IsView, g
                .Where(r => SqlTypes.KindOf((string)r[4]!) is not null)
                .Select(r => new Column((string)r[3]!, (string)r[4]!, SqlTypes.KindOf((string)r[4]!)!.Value, (bool)r[5]!)).ToList()))
            .Where(t => t.Columns.Count > 0).ToList();
    }

    private async Task<List<ForeignKey>> ReadKeysAsync(DbConnection db, CancellationToken ct)
    {
        var rows = await ReadAsync(db, """
            SELECT cs.name, fk.name, ct.name, cc.name, ps.name, pt.name, pc.name
            FROM sys.foreign_keys AS fk
            JOIN sys.foreign_key_columns AS k ON k.constraint_object_id = fk.object_id
            JOIN sys.tables AS ct ON ct.object_id = k.parent_object_id
            JOIN sys.schemas AS cs ON cs.schema_id = ct.schema_id
            JOIN sys.columns AS cc ON cc.object_id = k.parent_object_id AND cc.column_id = k.parent_column_id
            JOIN sys.tables AS pt ON pt.object_id = k.referenced_object_id
            JOIN sys.schemas AS ps ON ps.schema_id = pt.schema_id
            JOIN sys.columns AS pc ON pc.object_id = k.referenced_object_id AND pc.column_id = k.referenced_column_id
            ORDER BY fk.object_id, k.constraint_column_id
            """, ct);
        return rows.GroupBy(r => (Child: $"{r[0]}.{r[2]}", Name: (string)r[1]!, Parent: $"{r[4]}.{r[5]}"))
            .Select(g => new ForeignKey(g.Key.Name, g.Key.Child, g.Key.Parent, g.Select(r => new ColumnPair((string)r[3]!, (string)r[6]!)).ToList())).ToList();
    }

    private async Task<List<Procedure>> ReadProceduresAsync(DbConnection db, CancellationToken ct)
    {
        var rows = await ReadAsync(db, """
            SELECT s.name, p.name, a.name, ty.name, a.is_output, a.precision, a.scale
            FROM sys.procedures AS p
            JOIN sys.schemas AS s ON s.schema_id = p.schema_id
            LEFT JOIN sys.parameters AS a ON a.object_id = p.object_id AND a.parameter_id > 0
            LEFT JOIN sys.types AS ty ON ty.user_type_id = a.system_type_id
            WHERE p.is_ms_shipped = 0
              AND HAS_PERMS_BY_NAME(QUOTENAME(s.name) + '.' + QUOTENAME(p.name), 'OBJECT', 'EXECUTE') = 1
            ORDER BY s.name, p.name, a.parameter_id
            """, ct);
        return rows.GroupBy(r => (Schema: (string)r[0]!, Name: (string)r[1]!))
            .Select(g => new Procedure(g.Key.Schema, g.Key.Name, g.Where(r => r[2] is not null).Select(r =>
            {
                var type = r[3] as string ?? "טבלה";
                return new ProcedureParameter((string)r[2]!, type, SqlTypes.KindOf(type), (bool)r[4]!, (byte)r[5]!, (byte)r[6]!);
            }).ToList())).ToList();
    }

    private async Task<List<object?[]>> ReadAsync(DbConnection db, string sql, CancellationToken ct)
    {
        await using var cmd = Command(db, sql);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(ct)) rows.Add(ReadRow(reader));
        return rows;
    }
}
