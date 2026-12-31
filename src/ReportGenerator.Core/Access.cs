namespace ReportGenerator.Core;

/// <summary>
/// מה מותר לראות. Topics ו-Tables הם רשימת היתר: טבלה שלא נמצאת בהן לא מוצגת. HiddenFields הם שדות חסומים, "סכמה.טבלה.שדה" או שם שדה בכל הטבלאות.
/// </summary>
public sealed record Profile(string Name, IReadOnlyList<string>? Topics = null, IReadOnlyList<string>? Tables = null, IReadOnlyList<string>? HiddenFields = null,
    IReadOnlyList<string>? Procedures = null, bool AllowSql = false, bool AllRows = false, bool AllowScripts = false);

/// <summary>
/// מה נכלל במחולל, לכל המשתמשים. OnlyTopics: רק טבלאות ששויכו לנושא. HiddenFields הם "סכמה.טבלה.שדה".
/// </summary>
public sealed record Catalog(bool OnlyTopics = false, IReadOnlyList<string>? HiddenTables = null, IReadOnlyList<string>? HiddenFields = null)
{
    public DatabaseSchema Apply(DatabaseSchema schema, IReadOnlyDictionary<string, string> topics)
    {
        if (!OnlyTopics && HiddenTables is null or { Count: 0 } && HiddenFields is null or { Count: 0 }) return schema;
        var (tables, fields) = (new HashSet<string>(HiddenTables ?? [], StringComparer.OrdinalIgnoreCase), new HashSet<string>(HiddenFields ?? [], StringComparer.OrdinalIgnoreCase));
        return schema.Only(t => !tables.Contains(t.Id) && (!OnlyTopics || topics.ContainsKey(t.Id)), (t, c) => !fields.Contains($"{t.Id}.{c.Name}"));
    }
}

/// <summary>ההרשאות של מי ששלח את הבקשה. Profile ריק: בלי הגבלה. Rows: המשתמש רואה רק שורות של העובדים שהכלל מתיר לו.</summary>
public sealed record UserAccess(string? Name, bool IsAdmin, Profile? Profile, RowRule? Rows = null)
{
    /// <summary>כשלא הוגדרו משתמשים, ובדוחות שמופעלים עם מפתח API.</summary>
    public static readonly UserAccess Full = new(null, true, null);

    /// <summary>שאילתה חופשית עוקפת את הגבלת השדות, ולכן היא דורשת היתר מפורש. היא גם עוקפת את הסינון לפי עובדים, ולכן היא חסומה כשיש כזה.</summary>
    public bool AllowSql => IsAdmin || Profile?.AllowSql == true && Rows is null;

    /// <summary>לכתוב ולשנות סקריפטים. סקריפט שכבר נמצא בדוח שמור רץ אצל כולם, כי הוא רואה רק את השורות שהמשתמש עצמו קיבל.</summary>
    public bool AllowScripts => IsAdmin || Profile?.AllowScripts == true;

    /// <summary>
    /// מחזיר מבנה שיש בו רק מה שמותר. כל שלבי הדוח עובדים מול המבנה הזה, ולכן טבלה או שדה חסומים פשוט לא קיימים עבורם.
    /// </summary>
    public DatabaseSchema Filter(DatabaseSchema schema, IReadOnlyDictionary<string, string> topics)
    {
        if (IsAdmin) return schema;
        var p = Profile ?? new Profile("");
        static HashSet<string> Set(IReadOnlyList<string>? list) => new(list ?? [], StringComparer.OrdinalIgnoreCase);
        var (allowedTopics, allowedTables, hidden, procedures) = (Set(p.Topics), Set(p.Tables), Set(p.HiddenFields), Set(p.Procedures));

        return schema.Only(t => allowedTables.Contains(t.Id) || (topics.TryGetValue(t.Id, out var topic) && allowedTopics.Contains(topic)),
            (t, c) => !hidden.Contains(c.Name) && !hidden.Contains($"{t.Id}.{c.Name}"), x => Rows is null && procedures.Contains(x.Id)); // לתוך פרוצדורה אי אפשר להכניס סינון
    }
}
