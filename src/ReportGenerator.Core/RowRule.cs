namespace ReportGenerator.Core;

/// <summary>
/// הרשאות רוחב: אילו שורות משתמש רואה. Sql היא שאילתה שמקבלת את ‎@user ומחזירה את מספרי העובדים שמותרים לו, והיא יכולה לרוץ במסד אחר (Database).
/// Key הוא שדה העובד הראשי, ו-Columns הם השדות "סכמה.טבלה.שדה" שמסוננים לפי הרשימה. טבלה עם כמה שדות כאלה צריכה להתאים בכולם.
/// </summary>
public sealed record RowRule(string Key, IReadOnlyList<string> Columns, string Sql, string? Database = null)
{
    public const string UserParameter = "user", ValuesParameter = "@rows";
    public const int MaxValues = 50_000;
}

/// <param name="Conditions">תנאי לכל טבלה מסוננת. השורה הנבדקת נקראת בו r0.</param>
/// <param name="Direct">טבלאות שיש בהן שדה עובד.</param>
/// <param name="Inherited">טבלאות שמסוננות דרך טבלה שהן מצביעות עליה, למשל שורות הזמנה דרך ההזמנה.</param>
/// <param name="Open">טבלאות שהכלל לא נוגע בהן.</param>
public sealed record RowFilters(IReadOnlyDictionary<string, string> Conditions, IReadOnlyList<string> Direct, IReadOnlyList<string> Inherited, IReadOnlyList<string> Open)
{
    /// <summary>מחושב על המבנה המלא של המסד, כדי שטבלה תסונן גם אם הטבלה שדרכה היא מסוננת מוסתרת מהמשתמש.</summary>
    public static RowFilters Of(DatabaseSchema schema, RowRule rule)
    {
        var fields = rule.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase); var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var direct = new Dictionary<string, List<Column>>();
        foreach (var t in schema.Tables) foreach (var c in t.Columns) if (fields.Contains($"{t.Id}.{c.Name}")) { found.Add($"{t.Id}.{c.Name}"); if (!direct.TryGetValue(t.Id, out var list)) direct[t.Id] = list = []; list.Add(c); }
        // שדה ששמו השתנה היה משאיר את הטבלה בלי סינון. טבלה שלא קיימת במסד הזה היא לא בעיה, כי אי אפשר להציג אותה.
        if (fields.Except(found, StringComparer.OrdinalIgnoreCase).FirstOrDefault(f => schema.Tables.Any(t => f.StartsWith(t.Id + ".", StringComparison.OrdinalIgnoreCase))) is { } missing)
            throw new ReportException($"הרשאות הרוחב מתייחסות לשדה {missing}, שלא קיים במסד. מנהל צריך לעדכן אותן במסך המשתמשים.");

        // הטבלה הראשית של העובדים היא לא "הורה": שדה שמצביע אליה הוא שדה עובד, והמנהל בוחר אם לסנן לפיו
        var key = schema.Tables.FirstOrDefault(t => rule.Key.StartsWith(t.Id + ".", StringComparison.OrdinalIgnoreCase))?.Id;
        var parents = new Dictionary<string, List<ForeignKey>>();
        List<ForeignKey> ParentsOf(string table) => parents.TryGetValue(table, out var known) ? known : parents[table] = schema.KeysOf(table).Where(k => k.Child == table && k.Parent != table && k.Parent != key).ToList();
        var covered = direct.Keys.ToHashSet();
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var t in schema.Tables) if (!covered.Contains(t.Id) && ParentsOf(t.Id).Any(k => covered.Contains(k.Parent))) { covered.Add(t.Id); grew = true; }
        }

        string Condition(string table, int depth, HashSet<string> path)
        {
            if (direct.TryGetValue(table, out var columns)) return string.Join(" AND ", columns.Select(c => $"r{depth}.{SqlBuilder.Quote(c.Name)} IN (SELECT v FROM OPENJSON({RowRule.ValuesParameter}) WITH (v {TypeOf(c)} '$'))"));
            path = [.. path, table];
            var via = ParentsOf(table).Where(k => covered.Contains(k.Parent) && !path.Contains(k.Parent)).ToList();
            if (via.Count == 0) return "1 = 0"; // רק במעגל של מפתחות שלא מוביל לעובד
            return string.Join(" AND ", via.Select(k => $"EXISTS (SELECT 1 FROM {Name(schema.GetTable(k.Parent))} AS r{depth + 1} WHERE {string.Join(" AND ", k.Columns.Select(p => $"r{depth + 1}.{SqlBuilder.Quote(p.Right)} = r{depth}.{SqlBuilder.Quote(p.Left)}"))} AND {Condition(k.Parent, depth + 1, path)})"));
        }
        return new(covered.ToDictionary(t => t, t => Condition(t, 0, [])), direct.Keys.Order().ToList(), covered.Except(direct.Keys).Order().ToList(), schema.Tables.Select(t => t.Id).Where(t => !covered.Contains(t)).Order().ToList());
    }

    private static string Name(Table t) => $"{SqlBuilder.Quote(t.Schema)}.{SqlBuilder.Quote(t.Name)}";
    private static string TypeOf(Column c) => c.Kind switch { FieldKind.Integer => "bigint", FieldKind.Decimal => "decimal(38, 10)", FieldKind.Text => "nvarchar(4000)", FieldKind.Other when c.SqlType == "uniqueidentifier" => "uniqueidentifier", _ => throw new ReportException($"אי אפשר לסנן עובדים לפי השדה {c.Name}, כי הוא מסוג {c.SqlType}.") };
}
