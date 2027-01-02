using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record ProcedureOutcome(ReportResult Result, IReadOnlyDictionary<string, object?> Outputs, bool MoreResultSets);

public sealed record QueryParameter(string Name, object? Value, string SqlType)
{
    public string Declaration => SqlType switch { "nvarchar" => "nvarchar(max)", "decimal" => "decimal(38, 10)", _ => SqlType };

    public static string TypeOf(FieldKind kind) => kind switch { FieldKind.Integer => "bigint", FieldKind.Decimal => "decimal", FieldKind.Date or FieldKind.Month => "datetime2", FieldKind.Boolean => "bit", _ => "nvarchar" };
}

/// <summary>קורא את המבנה של מסדי הנתונים ומריץ שאילתות ופרוצדורות. כל חיבור תחת ConnectionStrings הוא מסד שאפשר לבחור.</summary>
public sealed partial class SqlServerDatabase(IConfiguration config, DictionaryStore? dictionary = null, FileStore? files = null)
{
    /// <summary>מנעול לכל מסד בנפרד, כדי ששרת שלא עונה לא יעכב עבודה מול האחרים.</summary>
    private sealed class Entry { public readonly SemaphoreSlim Lock = new(1, 1); public DatabaseSchema? Schema; }
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>מזהה פנימי בלבד: אם פרטי החיבור השתנו, תוצאות ומבנה מהחיבור הקודם לא בשימוש. לא לרשום ביומן, כי יש בו סיסמה.</summary>
    public string Identity(string name) => name + "\n" + config.GetConnectionString(name);

    /// <summary>בודק פרטי חיבור, ומחזיר את שמות המסדים שהחשבון יכול לפתוח.</summary>
    public static async Task<IReadOnlyList<string>> TestAsync(string connectionString, CancellationToken ct)
    {
        await using DbConnection db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT name FROM sys.databases WHERE HAS_DBACCESS(name) = 1 ORDER BY name";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var names = new List<string>();
        while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>שמות המסדים. ברירת המחדל ראשונה.</summary>
    public IReadOnlyList<string> Names => config.GetSection("ConnectionStrings").GetChildren().Where(c => !string.IsNullOrWhiteSpace(c.Value)).Select(c => c.Key)
        .OrderByDescending(n => n.Equals(config["Reports:DefaultDatabase"], StringComparison.OrdinalIgnoreCase)).ThenByDescending(n => n.Equals("Default", StringComparison.OrdinalIgnoreCase)).ThenBy(n => n, StringComparer.CurrentCulture).ToList();

    /// <summary>מאמת שם של מסד. שם ריק הוא מסד ברירת המחדל.</summary>
    public string Resolve(string? name)
    {
        var names = Names;
        if (names.Count == 0) throw new ReportException(config.GetValue("Desktop", false) ? "לא הוגדר חיבור למסד נתונים. מוסיפים אותו בתפריט חיבורים." : $"לא הוגדר חיבור למסד נתונים. מוסיפים אותו תחת ConnectionStrings בקובץ {config["SettingsFile"] ?? "appsettings.Local.json"}, שומרים ולוחצים על רענון.");
        if (string.IsNullOrWhiteSpace(name)) return names[0];
        return names.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ReportException($"מסד הנתונים {name} לא מוגדר בשרת הזה. יש לבחור מסד אחר.");
    }

    private readonly ConcurrentDictionary<DatabaseSchema, (Descriptions Words, DatabaseSchema Schema)> _linked = new();

    /// <summary>המבנה כמו שמשתמש מסוים רואה אותו, יחד עם הקישורים השמורים.</summary>
    /// <param name="everything">true: גם מה שהוצא מהמחולל. רק למסך שבו מנהל קובע מה ייכלל.</param>
    public async Task<DatabaseSchema> GetSchemaAsync(string? database, bool refresh, UserAccess access, CancellationToken ct, bool everything = false)
    {
        var schema = await GetSchemaAsync(database, refresh, ct);
        if (dictionary is null) return await RowsAsync(access.Filter(schema, new Dictionary<string, string>()).WithFiles(files?.Tables(access) ?? [], new Dictionary<string, NumberDate>(), []), schema, access, refresh, ct);
        var words = await dictionary.GetAsync(ct);
        if (everything && access.IsAdmin) return schema;
        if (refresh) _linked.Clear();
        if (!_linked.TryGetValue(schema, out var known) || !ReferenceEquals(known.Words, words))
            _linked[schema] = known = (words, words.Catalog!.Apply(schema, words.Topics!).WithDates(words.Dates!).WithLinks(words.Links!));
        return await RowsAsync(access.Filter(known.Schema, words.Topics!).WithFiles(files?.Tables(access) ?? [], words.Dates!, words.Links!), schema, access, refresh, ct);
    }

    private readonly ConcurrentDictionary<(DatabaseSchema, RowRule), RowFilters> _filters = new();
    private readonly ConcurrentDictionary<string, (DateTime Until, string Values)> _allowed = new();

    /// <summary>מוסיף את הרשאות הרוחב. אם השאילתה שלהן נכשלת גם הבקשה נכשלת, כדי שתקלה לא תפתח את כל השורות.</summary>
    private async Task<DatabaseSchema> RowsAsync(DatabaseSchema visible, DatabaseSchema full, UserAccess access, bool refresh, CancellationToken ct)
    {
        if (access.Rows is not { } rule) return visible;
        if (_filters.Count > 100) _filters.Clear(); // כללים ומבנים ישנים
        var filters = _filters.GetOrAdd((full, rule), k => RowFilters.Of(k.Item1, k.Item2));
        // הרשימה נשמרת לדקה, כדי לא להריץ את השאילתה בכל שינוי עיצוב
        var key = $"{Identity(Resolve(rule.Database))}\n{access.Name}\n{rule.Sql}";
        if (refresh || !_allowed.TryGetValue(key, out var known) || known.Until < DateTime.UtcNow)
        {
            if (_allowed.Count > 1000) _allowed.Clear();
            _allowed[key] = known = (DateTime.UtcNow.AddMinutes(1), JsonSerializer.Serialize(await AllowedAsync(rule, access.Name ?? "", ct)));
        }
        return visible.WithRows(filters, known.Values);
    }

    /// <summary>מספרי העובדים שמותרים למשתמש: העמודה הראשונה של השאילתה.</summary>
    public async Task<IReadOnlyList<object>> AllowedAsync(RowRule rule, string user, CancellationToken ct)
    {
        try
        {
            var used = SqlGuard.Check(rule.Sql);
            if (used.FirstOrDefault(p => !p.Equals(RowRule.UserParameter, StringComparison.OrdinalIgnoreCase)) is { } other) throw new ReportException($"אפשר להשתמש רק בפרמטר @user, ולא ב-@{other}.");
            List<QueryParameter> parameters = used.Count == 0 ? [] : [new(used[0], user, "nvarchar")];
            if (await DescribeAsync(rule.Database, rule.Sql, parameters, ct) is { } error) throw new ReportException(error);
            var result = await QueryTextAsync(rule.Database, rule.Sql, parameters, RowRule.MaxValues, ct);
            if (result.Truncated) throw new ReportException($"היא החזירה יותר מ-{RowRule.MaxValues:N0} עובדים. למשתמשים שרואים את כולם מסמנים את זה בפרופיל.");
            return result.Rows.Select(r => r[0]).OfType<object>().Select(v => v is string s ? s.TrimEnd() : v).Distinct().ToList();
        }
        catch (ReportException e) { throw new ReportException("השאילתה של הרשאות הרוחב נכשלה: " + e.Message); }
        catch (SqlException e) { throw new ReportException("השאילתה של הרשאות הרוחב נכשלה: " + e.Message); }
    }

    /// <summary>המבנה המלא, בלי סינון. רק למסך של מנהל.</summary>
    public async Task<RowFilters> FiltersAsync(string? database, RowRule rule, CancellationToken ct) => RowFilters.Of(await GetSchemaAsync(database, false, ct), rule);

    private async Task<DatabaseSchema> GetSchemaAsync(string? database, bool refresh, CancellationToken ct)
    {
        var name = Resolve(database);
        var entry = _entries.GetOrAdd(Identity(name), _ => new Entry());
        if (!refresh && entry.Schema is { } ready) return ready;
        await entry.Lock.WaitAsync(ct);
        try
        {
            if (!refresh && entry.Schema is { } other) return other;
            RunProgress.Stage("schema-connect");
            await using var db = await OpenAsync(name, ct);
            var count = await ReadAsync(db, "SELECT COUNT(*) FROM sys.columns AS c JOIN sys.objects AS o ON o.object_id = c.object_id WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0", ct);
            RunProgress.Stage("schema-tables", count is [[int all, ..], ..] ? all : 0);
            var tables = await AliasesAsync(db, await ReadTablesAsync(db, ct), ct);
            tables = tables.Where(t => t.Id != $"dbo.{ValuesTable}").ToList(); // הערכים של כל המשתמשים לא מוצגים בדוחות
            var ids = tables.Select(t => t.Id).ToHashSet();
            RunProgress.Stage("schema-links");
            var keys = (await ReadKeysAsync(db, ct)).Where(k => ids.Contains(k.Child) && ids.Contains(k.Parent)).ToList();
            RunProgress.Stage("schema-procedures");
            var procedures = config.GetValue("Reports:AllowProcedures", true) ? await ReadProceduresAsync(db, ct) : [];
            return entry.Schema = new DatabaseSchema(tables, keys, procedures);
        }
        finally { RunProgress.Stage("query"); entry.Lock.Release(); } // אחרי המבנה, אותה בקשה יכולה להריץ דוח
    }

    public const string AliasTables = "Table_dt", AliasColumns = "Table_columns";

    /// <summary>
    /// מסד יכול להחזיק את השמות בעברית בשתי טבלאות: Table_dt (tablename, tablealias, keycount) ו-Table_columns (tablename, columnname, index, columnalias).
    /// הם גוברים על MS_Description, והמילון של התוכנה גובר עליהם. tablename הוא שם הטבלה, עם סכמה או בלעדיה.
    /// </summary>
    private async Task<IReadOnlyList<Table>> AliasesAsync(DbConnection db, IReadOnlyList<Table> tables, CancellationToken ct)
    {
        async Task<Dictionary<string, string>> Read(string name, params string[] columns)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool Has(Table t) => columns.All(c => t.Columns.Any(x => x.Name.Equals(c, StringComparison.OrdinalIgnoreCase)));
            var source = tables.Where(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && Has(t)).OrderByDescending(t => t.Schema == "dbo").FirstOrDefault();
            if (source is null) return found;
            try
            {
                await using var cmd = Command(db, $"SELECT {string.Join(", ", columns.Select(c => $"CONVERT(nvarchar(300), {SqlBuilder.Quote(source.Columns.First(x => x.Name.Equals(c, StringComparison.OrdinalIgnoreCase)).Name)})"))} FROM {SqlBuilder.Quote(source.Schema)}.{SqlBuilder.Quote(source.Name)}");
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var values = Enumerable.Range(0, columns.Length).Select(i => reader.IsDBNull(i) ? "" : new string(reader.GetString(i).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim()).ToList();
                    if (values.All(v => v.Length > 0)) found[string.Join("\n", values.SkipLast(1))] = values[^1].Length > 100 ? values[^1][..100] : values[^1];
                }
            }
            catch (SqlException) when (!ct.IsCancellationRequested) { found.Clear(); } // בלי הרשאה לקרוא אותן המסד עדיין נפתח, עם השמות המקוריים
            return found;
        }
        var names = await Read(AliasTables, "tablename", "tablealias"); var fields = await Read(AliasColumns, "tablename", "columnname", "columnalias");
        if (names.Count == 0 && fields.Count == 0) return tables;
        string? Of(Dictionary<string, string> from, Table t, string rest) => from.GetValueOrDefault(t.Id + rest) ?? from.GetValueOrDefault(t.Name + rest);
        return tables.Select(t => t with { Description = Of(names, t, "") ?? t.Description, Columns = t.Columns.Select(c => Of(fields, t, "\n" + c.Name) is { } alias ? c with { Description = alias } : c).ToList() }).ToList();
    }

    public async Task<ReportResult> QueryAsync(string? database, ReportQuery query, int limit, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var cmd = Command(db, query.Sql);
        foreach (var (name, value) in query.Parameters) AddParameter(cmd, name, value);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<object?[]>();
        while (rows.Count <= limit && await reader.ReadAsync(ct)) { rows.Add(ReadRow(reader)); RunProgress.Row(); }
        return Limited(query.Columns, rows, limit);
    }

    /// <summary>
    /// בודק שאילתה בלי להריץ אותה: SQL Server מנתח אותה מול המבנה האמיתי, כולל שמות טבלאות, שדות והרשאות.
    /// </summary>
    /// <returns>הודעת השגיאה של השרת, או null אם השאילתה תקינה.</returns>
    public async Task<string?> DescribeAsync(string? database, string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var cmd = Command(db, "SELECT error_message FROM sys.dm_exec_describe_first_result_set(@tsql, @params, 0) WHERE error_number IS NOT NULL");
        AddParameter(cmd, "@tsql", sql, "nvarchar");
        AddParameter(cmd, "@params", parameters.Count == 0 ? null : string.Join(", ", parameters.Select(p => $"@{p.Name} {p.Declaration}")), "nvarchar");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? reader.IsDBNull(0) ? "השאילתה לא תקינה." : reader.GetString(0) : null;
    }

    /// <summary>השמות והסוגים של העמודות, או הודעת השגיאה של השרת.</summary>
    public async Task<(IReadOnlyList<CteColumn> Columns, string? Error)> DescribeColumnsAsync(string? database, string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var cmd = Command(db, "SELECT name, system_type_name, error_number, error_message FROM sys.dm_exec_describe_first_result_set(@tsql, @params, 0) WHERE is_hidden = 0 OR error_number IS NOT NULL ORDER BY column_ordinal");
        AddParameter(cmd, "@tsql", sql, "nvarchar");
        AddParameter(cmd, "@params", parameters.Count == 0 ? null : string.Join(", ", parameters.Select(p => $"@{p.Name} {p.Declaration}")), "nvarchar");
        await using var reader = await cmd.ExecuteReaderAsync(ct); var columns = new List<CteColumn>();
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(2)) return ([], reader.IsDBNull(3) ? "השאילתה לא תקינה." : reader.GetString(3));
            if (!reader.IsDBNull(0)) columns.Add(new(reader.GetString(0), reader.IsDBNull(1) ? "" : reader.GetString(1).Split('(')[0]));
        }
        return (columns, null);
    }

    /// <summary>מריץ שאילתה שנערכה ביד. הטרנזקציה לא מאושרת לעולם ומתבטלת בסגירה, כך שגם אם משהו חמק מהבדיקה, דבר לא נשמר.</summary>
    public async Task<ReportResult> QueryTextAsync(string? database, string sql, IReadOnlyList<QueryParameter> parameters, int limit, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await using var cmd = Command(db, sql);
        cmd.Transaction = transaction;
        foreach (var p in parameters) AddParameter(cmd, "@" + p.Name, p.Value, p.SqlType);
        List<OutputColumn> columns;
        var rows = new List<object?[]>();
        await using (var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SingleResult, ct))
        {
            columns = ResultColumns(reader);
            while (rows.Count <= limit && await reader.ReadAsync(ct)) { rows.Add(ReadRow(reader)); RunProgress.Row(); }
            if (rows.Count > limit) cmd.Cancel(); // בלי זה הסגירה הייתה קוראת את כל שאר השורות
        }
        return Limited(columns, rows, limit);
    }

    public const int MaxResultSets = 50;

    /// <summary>
    /// מריץ סקריפט שלם בחיבור אחד ובטרנזקציה אחת, שתמיד מתבטלת בסוף. מוחזרות כל הטבלאות שהוא הציג.
    /// גם פרוצדורות שהוא מפעיל נבדקות, שהן רק קוראות.
    /// </summary>
    public async Task<IReadOnlyList<ReportResult>> BatchAsync(string? database, string sql, IReadOnlyList<(string? Schema, string Name)> calls, IReadOnlyList<QueryParameter> parameters, int limit, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await DemandReadOnlyAsync(db, calls, ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await using var cmd = Command(db, sql);
        cmd.Transaction = transaction;
        foreach (var p in parameters) AddParameter(cmd, "@" + p.Name, p.Value, p.SqlType);
        var results = new List<ReportResult>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            do
            {
                if (reader.FieldCount == 0) continue;
                if (results.Count == MaxResultSets) throw new ReportException($"הסקריפט מחזיר יותר מ-{MaxResultSets} תוצאות.");
                var (columns, rows) = (ResultColumns(reader), new List<object?[]>());
                while (await reader.ReadAsync(ct)) { RunProgress.Row(); if (rows.Count <= limit) rows.Add(ReadRow(reader)); }
                results.Add(Limited(columns, rows, limit));
            }
            while (await reader.NextResultAsync(ct));
        return results;
    }

    /// <summary>בודק את התחביר של סקריפט בלי להריץ אותו. אי אפשר לבדוק מראש שמות של טבלאות, כי ייתכן שהוא יוצר אותן בעצמו.</summary>
    public async Task ParseAsync(string? database, string sql, IReadOnlyList<(string? Schema, string Name)> calls, IReadOnlyList<QueryParameter> parameters, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await DemandReadOnlyAsync(db, calls, ct);
        try
        {
            await using (var on = Command(db, "SET PARSEONLY ON")) await on.ExecuteNonQueryAsync(ct);
            // הפרמטרים מוגדרים באותה שורה, כדי שמספרי השורות בשגיאה יתאימו למה שכתוב על המסך
            await using var cmd = Command(db, string.Concat(parameters.Select(p => $"DECLARE @{p.Name} {p.Declaration}; ")) + sql);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally { await using var off = Command(db, "SET PARSEONLY OFF"); await off.ExecuteNonQueryAsync(CancellationToken.None); }
    }

    private async Task DemandReadOnlyAsync(DbConnection db, IReadOnlyList<(string? Schema, string Name)> calls, CancellationToken ct)
    {
        foreach (var (s, n) in calls)
            if (await ProcedureGuard.CheckAsync(s ?? "dbo", n, async (x, y) => await DefinitionAsync(db, x, y, ct)) is { } reason) throw new ReportException($"הסקריפט מפעיל את {s ?? "dbo"}.{n}, ומהדוח אפשר להריץ רק פרוצדורות שקוראות נתונים. הסיבה: {reason}.");
    }

    /// <summary>העמודות ששאילתה ערוכה מחזירה, בלי להריץ אותה.</summary>
    public async Task<IReadOnlyList<OutputColumn>> ColumnsAsync(string? database, string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var cmd = Command(db, sql);
        foreach (var p in parameters) AddParameter(cmd, "@" + p.Name, p.Value, p.SqlType);
        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SchemaOnly, ct);
        return ResultColumns(reader);
    }

    /// <summary>סופר שורות של שאילתה ערוכה, ועוצר מיד אחרי הגבול. אי אפשר לעטוף אותה ב-COUNT, כי ייתכן שיש בה ORDER BY או WITH.</summary>
    public async Task<long> CountTextAsync(string? database, string sql, IReadOnlyList<QueryParameter> parameters, int stopAfter, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await using var cmd = Command(db, sql);
        cmd.Transaction = transaction;
        foreach (var p in parameters) AddParameter(cmd, "@" + p.Name, p.Value, p.SqlType);
        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SingleResult, ct);
        long count = 0;
        while (count <= stopAfter && await reader.ReadAsync(ct)) count++;
        if (count > stopAfter) cmd.Cancel();
        return count;
    }

    public async Task<ProcedureOutcome> ExecuteAsync(string? database, Procedure procedure, IReadOnlyList<BoundArgument> arguments, int limit, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        // הקוד נבדק שוב, כי ייתכן שהפרוצדורה השתנתה מאז שהמבנה נקרא. הטרנזקציה לא מאושרת לעולם, כך ששום שינוי לא נשמר.
        if (await ProcedureGuard.CheckAsync(procedure.Schema, procedure.Name, async (s, n) => await DefinitionAsync(db, s, n, ct)) is { } reason) throw DatabaseSchema.BlockedError(procedure.Id, reason);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await using var cmd = Command(db, $"{SqlBuilder.Quote(procedure.Schema)}.{SqlBuilder.Quote(procedure.Name)}");
        cmd.Transaction = transaction; cmd.CommandType = CommandType.StoredProcedure;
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
                while (await reader.ReadAsync(ct)) { RunProgress.Row(); if (sets == 1 && rows.Count <= limit) rows.Add(ReadRow(reader)); }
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

    private async Task<DbConnection> OpenAsync(string? database, CancellationToken ct)
    {
        DbConnection db = new SqlConnection(config.GetConnectionString(Resolve(database)));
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
            SELECT s.name, o.name, RTRIM(o.type), c.name, ty.name, CAST(CASE WHEN pk.column_id IS NULL THEN 0 ELSE 1 END AS bit),
                CAST(td.value AS nvarchar(200)), CAST(cd.value AS nvarchar(200))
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
            LEFT JOIN sys.extended_properties AS td ON td.class = 1 AND td.major_id = o.object_id AND td.minor_id = 0 AND td.name = 'MS_Description'
            LEFT JOIN sys.extended_properties AS cd ON cd.class = 1 AND cd.major_id = o.object_id AND cd.minor_id = c.column_id AND cd.name = 'MS_Description'
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
            ORDER BY s.name, o.name, c.column_id
            """, ct);
        return rows.GroupBy(r => (Schema: (string)r[0]!, Name: (string)r[1]!, IsView: (string)r[2]! == "V"))
            .Select(g => new Table(g.Key.Schema, g.Key.Name, g.Key.IsView, g
                .Where(r => SqlTypes.KindOf((string)r[4]!) is not null)
                .Select(r => new Column((string)r[3]!, (string)r[4]!, SqlTypes.KindOf((string)r[4]!)!.Value, (bool)r[5]!, r[7] as string)).ToList(), g.First()[6] as string))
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
        // גם פרוצדורות שאין הרשאה להריץ ישירות, כי פרוצדורה אחרת יכולה להפעיל אותן
        var code = (await ReadAsync(db, "SELECT s.name, p.name, m.definition FROM sys.procedures AS p JOIN sys.schemas AS s ON s.schema_id = p.schema_id LEFT JOIN sys.sql_modules AS m ON m.object_id = p.object_id WHERE p.is_ms_shipped = 0", ct))
            .DistinctBy(r => $"{r[0]}.{r[1]}".ToLowerInvariant()).ToDictionary(r => $"{r[0]}.{r[1]}", r => r[2] as string, StringComparer.OrdinalIgnoreCase);
        var procedures = rows.GroupBy(r => (Schema: (string)r[0]!, Name: (string)r[1]!))
            .Select(g => new Procedure(g.Key.Schema, g.Key.Name, g.Where(r => r[2] is not null).Select(r =>
            {
                var type = r[3] as string ?? "טבלה";
                return new ProcedureParameter((string)r[2]!, type, SqlTypes.KindOf(type), (bool)r[4]!, (byte)r[5]!, (byte)r[6]!);
            }).ToList())).ToList();
        for (var i = 0; i < procedures.Count; i++)
            procedures[i] = procedures[i] with { Blocked = await ProcedureGuard.CheckAsync(procedures[i].Schema, procedures[i].Name, (s, n) => Task.FromResult((code.TryGetValue($"{s}.{n}", out var text), text))) };
        return procedures;
    }

    private async Task<(bool, string?)> DefinitionAsync(DbConnection db, string schema, string name, CancellationToken ct)
    {
        await using var cmd = Command(db, "SELECT m.definition FROM sys.procedures AS p JOIN sys.schemas AS s ON s.schema_id = p.schema_id LEFT JOIN sys.sql_modules AS m ON m.object_id = p.object_id WHERE s.name = @schema AND p.name = @name");
        AddParameter(cmd, "@schema", schema, "nvarchar"); AddParameter(cmd, "@name", name, "nvarchar");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (true, reader.IsDBNull(0) ? null : reader.GetString(0)) : (false, null);
    }

    private async Task<List<object?[]>> ReadAsync(DbConnection db, string sql, CancellationToken ct)
    {
        await using var cmd = Command(db, sql);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(ct)) { rows.Add(ReadRow(reader)); RunProgress.Step(); }
        return rows;
    }
}
