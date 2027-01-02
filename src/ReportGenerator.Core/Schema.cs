namespace ReportGenerator.Core;

/// <summary>Month הוא סוג של פרמטר בלבד: חודש ושנה, בתבנית yyyy-MM.</summary>
public enum FieldKind { Text, Integer, Decimal, Date, Boolean, Other, Month }

public sealed record Column(string Name, string SqlType, FieldKind Kind, bool IsKey, string? Description = null, NumberDate NumberDate = NumberDate.None);

/// <summary>טבלה או תצוגה. Id הוא "סכמה.שם" וכך מזהים אותה בכל מקום.</summary>
public sealed record Table(string Schema, string Name, bool IsView, IReadOnlyList<Column> Columns, string? Description = null)
{
    public string Id => $"{Schema}.{Name}";
    /// <summary>תנאי על השורות שהמשתמש רואה, לפי הרשאות הרוחב. הוא נכנס לכל שאילתה שהטבלה מופיעה בה.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? RowFilter { get; init; }
    /// <summary>טבלה שהגיעה מקובץ שנטען, ולא מהמסד.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public FileRows? File { get; init; }
    /// <summary>הטקסט של שאילתת WITH, כשה"טבלה" היא CTE של הדוח.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Cte { get; init; }
}

public sealed record ColumnPair(string Left, string Right);

/// <summary>מפתח זר: Child מחזיק את המפתח ו-Parent הוא הטבלה שאליה הוא מצביע. מפתח יכול לכלול כמה עמודות.</summary>
public sealed record ForeignKey(string Name, string Child, string Parent, IReadOnlyList<ColumnPair> Columns);

/// <summary>קישור בין טבלאות שהמשתמש שמר לשימוש בכל הדוחות.</summary>
public sealed record SavedLink(string Left, string Right, IReadOnlyList<ColumnPair> Columns);

/// <summary>Kind הוא null כשסוג הפרמטר לא נתמך, למשל פרמטר מסוג טבלה.</summary>
public sealed record ProcedureParameter(string Name, string SqlType, FieldKind? Kind, bool IsOutput, byte Precision = 0, byte Scale = 0);
public sealed record Procedure(string Schema, string Name, IReadOnlyList<ProcedureParameter> Parameters, string? Blocked = null)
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

    /// <summary>מספרי העובדים שמותרים למשתמש, כמערך JSON.</summary>
    public string? RowValues { get; private init; }

    internal DatabaseSchema With(IReadOnlyList<Table> more) => new([.. Tables, .. more], ForeignKeys, Procedures) { RowValues = RowValues };

    /// <summary>המבנה עם הרשאות הרוחב. זה תמיד השלב האחרון, כי עותק נוסף של המבנה היה מאבד את הערכים.</summary>
    public DatabaseSchema WithRows(RowFilters filters, string values) =>
        new(Tables.Select(t => filters.Conditions.TryGetValue(t.Id, out var condition) ? t with { RowFilter = condition } : t).ToList(), ForeignKeys, Procedures) { RowValues = values };

    /// <summary>מוסיף קבצים שנטענו, עם הקישורים והתאריכים שהוגדרו להם. נקרא לפני WithRows.</summary>
    public DatabaseSchema WithFiles(IReadOnlyList<Table> files, IReadOnlyDictionary<string, NumberDate> dates, IReadOnlyList<SavedLink> links)
    {
        files = files.Where(f => !_byId.ContainsKey(f.Id)).ToList();
        if (files.Count == 0) return this;
        var ids = files.Select(f => f.Id).ToHashSet();
        return new DatabaseSchema([.. Tables, .. new DatabaseSchema(files, []).WithDates(dates).Tables], ForeignKeys, Procedures).WithLinks(links.Where(l => ids.Contains(l.Left) || ids.Contains(l.Right)).ToList());
    }

    /// <summary>מסמן שדות מספר וטקסט שמייצגים תאריך. המפתח הוא שם שדה, או "סכמה.טבלה.שדה" שגובר עליו.</summary>
    public DatabaseSchema WithDates(IReadOnlyDictionary<string, NumberDate> dates)
    {
        if (dates.Count == 0) return this;
        Column Mark(Table t, Column c) => c.Kind is FieldKind.Integer or FieldKind.Decimal or FieldKind.Text && (dates.TryGetValue($"{t.Id}.{c.Name}", out var d) || dates.TryGetValue(c.Name, out d)) && d != NumberDate.None ? c with { NumberDate = d } : c;
        return new DatabaseSchema(Tables.Select(t => t with { Columns = t.Columns.Select(c => Mark(t, c)).ToList() }).ToList(), ForeignKeys, Procedures);
    }

    /// <summary>עותק של המבנה עם מה שעובר את הסינון בלבד. מפתח נשאר רק אם שתי הטבלאות שלו נשארו.</summary>
    public DatabaseSchema Only(Func<Table, bool> table, Func<Table, Column, bool> column, Func<Procedure, bool>? procedure = null)
    {
        var kept = Tables.Where(table).Select(t => t.Columns.All(c => column(t, c)) ? t : t with { Columns = t.Columns.Where(c => column(t, c)).ToList() }).Where(t => t.Columns.Count > 0).ToList();
        var ids = kept.Select(t => t.Id).ToHashSet();
        return new DatabaseSchema(kept, ForeignKeys.Where(k => ids.Contains(k.Child) && ids.Contains(k.Parent)).ToList(), procedure is null ? Procedures : Procedures.Where(procedure).ToList());
    }

    public const string SavedLinkPrefix = "קישור שמור: ";

    /// <summary>מוסיף קישורים שהוגדרו ביד, למסדים שאין בהם מפתחות זרים. קישור לטבלה או לשדה שלא קיימים במסד הזה לא נכנס.</summary>
    public DatabaseSchema WithLinks(IReadOnlyList<SavedLink> links)
    {
        if (links.Count == 0) return this;
        bool Has(string t, string c) => _byId.TryGetValue(t, out var table) && table.Columns.Any(x => x.Name == c);
        bool CoversKey(string t, IEnumerable<string> columns) => _byId[t].Columns.Where(c => c.IsKey).Select(c => c.Name).ToList() is { Count: > 0 } key && key.All(columns.Contains);
        var extra = links.Where(l => l.Left != l.Right && l.Columns is { Count: > 0 } && l.Columns.All(p => Has(l.Left, p.Left) && Has(l.Right, p.Right))).Select(l =>
        {
            var name = $"{SavedLinkPrefix}{l.Left}, {l.Right} ({string.Join(", ", l.Columns.Select(p => p.Left))})";
            // הצד שהקישור מכסה את המפתח הראשי שלו הוא צד ה"אחד"
            return !CoversKey(l.Right, l.Columns.Select(p => p.Right)) && CoversKey(l.Left, l.Columns.Select(p => p.Left))
                ? new ForeignKey(name, l.Right, l.Left, l.Columns.Select(p => new ColumnPair(p.Right, p.Left)).ToList())
                : new ForeignKey(name, l.Left, l.Right, l.Columns);
        }).DistinctBy(k => k.Name).ToList();
        return extra.Count == 0 ? this : new DatabaseSchema(Tables, [.. ForeignKeys, .. extra], Procedures);
    }

    /// <summary>מוצא שדה לפי "סכמה.טבלה.שדה". גם שמות שיש בהם נקודה נמצאים.</summary>
    public (string Table, Column Column) FindField(string path)
    {
        for (var i = path.IndexOf('.'); i > 0; i = path.IndexOf('.', i + 1))
            if (_byId.TryGetValue(path[..i], out var t) && t.Columns.FirstOrDefault(c => c.Name == path[(i + 1)..]) is { } column) return (t.Id, column);
        throw new ReportException($"השדה [{path}] לא קיים. כותבים שדה כך: [סכמה.טבלה.שדה].");
    }

    /// <summary>המפתחות שיוצאים מהטבלה או מגיעים אליה.</summary>
    public IEnumerable<ForeignKey> KeysOf(string table) => _keys[table];

    public Procedure GetProcedure(string id)
    {
        var p = Procedures.FirstOrDefault(p => p.Id == id) ?? throw new ReportException($"הפרוצדורה {id} לא קיימת, או שאין הרשאה להריץ אותה.");
        return p.Blocked is null ? p : throw BlockedError(p.Id, p.Blocked);
    }
    public static ReportException BlockedError(string id, string reason) => new($"הפרוצדורה {id} חסומה, כי מהדוח אפשר להריץ רק פרוצדורות שקוראות נתונים. הסיבה: {reason}.");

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
