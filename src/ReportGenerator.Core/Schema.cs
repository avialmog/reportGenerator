namespace ReportGenerator.Core;

public enum FieldKind { Text, Integer, Decimal, Date, Boolean, Other }

public sealed record Column(string Name, string SqlType, FieldKind Kind, bool IsKey, string? Description = null);

/// <summary>טבלה או תצוגה. Id הוא "סכמה.שם" וכך מזהים אותה בכל מקום.</summary>
public sealed record Table(string Schema, string Name, bool IsView, IReadOnlyList<Column> Columns, string? Description = null)
{
    public string Id => $"{Schema}.{Name}";
}

public sealed record ColumnPair(string Left, string Right);

/// <summary>מפתח זר: Child מחזיק את המפתח ו-Parent הוא הטבלה שאליה הוא מצביע. מפתח יכול לכלול כמה עמודות.</summary>
public sealed record ForeignKey(string Name, string Child, string Parent, IReadOnlyList<ColumnPair> Columns);

/// <summary>Kind הוא null כשסוג הפרמטר לא נתמך, למשל פרמטר מסוג טבלה.</summary>
public sealed record ProcedureParameter(string Name, string SqlType, FieldKind? Kind, bool IsOutput, byte Precision = 0, byte Scale = 0);
public sealed record Procedure(string Schema, string Name, IReadOnlyList<ProcedureParameter> Parameters)
{
    public string Id => $"{Schema}.{Name}";
}

public sealed class DatabaseSchema(IReadOnlyList<Table> tables, IReadOnlyList<ForeignKey> foreignKeys, IReadOnlyList<Procedure>? procedures = null)
{
    private readonly Dictionary<string, Table> _byId = tables.ToDictionary(t => t.Id);
    private readonly ILookup<string, ForeignKey> _keys = foreignKeys.SelectMany(k => new[] { k.Child, k.Parent }.Distinct().Select(t => (Table: t, Key: k))).ToLookup(x => x.Table, x => x.Key);

    public IReadOnlyList<Table> Tables { get; } = tables;
    public IReadOnlyList<ForeignKey> ForeignKeys { get; } = foreignKeys;
    public IReadOnlyList<Procedure> Procedures { get; } = procedures ?? [];

    /// <summary>המפתחות שיוצאים מהטבלה או מגיעים אליה.</summary>
    public IEnumerable<ForeignKey> KeysOf(string table) => _keys[table];

    public Procedure GetProcedure(string id) =>
        Procedures.FirstOrDefault(p => p.Id == id) ?? throw new ReportException($"הפרוצדורה {id} לא קיימת, או שאין הרשאה להריץ אותה.");

    public Table GetTable(string id) =>
        _byId.TryGetValue(id, out var t) ? t : throw new ReportException($"הטבלה {id} לא קיימת במסד הנתונים.");

    public Column GetColumn(string table, string column) =>
        GetTable(table).Columns.FirstOrDefault(c => c.Name == column)
        ?? throw new ReportException($"השדה {column} לא קיים בטבלה {table}.");
}

/// <summary>שגיאה שההודעה שלה מיועדת למשתמש.</summary>
public sealed class ReportException(string message) : Exception(message);

public static class SqlTypes
{
    /// <summary>מחזיר null לסוגים שאי אפשר להציג בדוח, למשל נתונים בינאריים וגאוגרפיים.</summary>
    public static FieldKind? KindOf(string sqlType) => sqlType.ToLowerInvariant() switch
    {
        "tinyint" or "smallint" or "int" or "bigint" => FieldKind.Integer,
        "decimal" or "numeric" or "money" or "smallmoney" or "float" or "real" => FieldKind.Decimal,
        "date" or "datetime" or "datetime2" or "smalldatetime" => FieldKind.Date,
        "bit" => FieldKind.Boolean,
        "char" or "varchar" or "nchar" or "nvarchar" or "sysname" => FieldKind.Text,
        "uniqueidentifier" or "time" or "datetimeoffset" => FieldKind.Other,
        _ => null,
    };
}
