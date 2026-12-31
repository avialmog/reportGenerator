namespace ReportGenerator.Core;

/// <summary>All: כל התנאים. Any: לפחות אחד. None: אף אחד.</summary>
public enum GroupMode { All, Any, None }

/// <summary>
/// קבוצה של תנאים. התנאים עצמם נשארים ברשימה אחת, וכל אחד מצביע על הקבוצה שלו. Parent הוא הקבוצה שמכילה אותה, ו-0 הוא הרמה הראשית.
/// קבוצה עם Id 0 קובעת איך מחברים את הרמה הראשית. בלעדיה כל התנאים שם צריכים להתקיים.
/// </summary>
public sealed record FilterGroup(int Id, int Parent = 0, GroupMode Mode = GroupMode.All);

/// <summary>בונה את ה-WHERE מתנאים מקוננים. תנאי שהפרמטר שלו ריק פשוט לא קיים, גם בתוך "או", וקבוצה שהתרוקנה לא מסננת.</summary>
internal static class FilterTree
{
    public const int MaxDepth = 10;

    /// <summary>Unless הם הפרמטרים שאם כולם ריקים החלק לא קיים. null: הוא קיים תמיד.</summary>
    private sealed record Part(string Sql, IReadOnlyList<string>? Unless)
    {
        private bool Leaf => Unless is [var p] && Sql.StartsWith(Lead(p));
        private string Test => Leaf ? Sql[Lead(Unless![0]).Length..^1] : Sql;
        public string InAll => Unless is null || Leaf ? Sql : $"(({string.Join(" AND ", Unless.Select(p => $"{p} IS NULL"))}) OR {Sql})";
        public string InAny => Unless is null ? Sql : $"({(Unless.Count == 1 ? $"{Unless[0]} IS NOT NULL" : $"({string.Join(" OR ", Unless.Select(p => $"{p} IS NOT NULL"))})")} AND {Test})";
    }
    private static string Lead(string parameter) => $"({parameter} IS NULL OR ";

    /// <param name="condition">כותב תנאי אחד. בשאילתה לעריכה, תנאי עם פרמטר מתחיל ב-"(@שם IS NULL OR".</param>
    /// <returns>חלקים שמחוברים ב-AND.</returns>
    public static List<string> Build(ReportDefinition report, Func<ReportFilter, string> condition)
    {
        var filters = report.Filters ?? []; var groups = report.FilterGroups ?? [];
        if (groups.Count == 0 && filters.All(f => f.Group == 0)) return filters.Select(condition).ToList();
        if (groups.Select(g => g.Id).Distinct().Count() < groups.Count || groups.Any(g => g.Id != 0 && g.Parent != 0 && groups.All(p => p.Id != g.Parent)) || filters.Any(f => f.Group != 0 && groups.All(g => g.Id != f.Group)))
            throw new ReportException("הקבוצות של התנאים לא תקינות. יש לבנות אותן מחדש בלשונית הסינון.");
        var parts = filters.Select(f => { var sql = condition(f); return (f.Group, Part: new Part(sql, f.Parameter is { } p && sql.StartsWith(Lead("@" + p)) ? ["@" + p] : null)); }).ToList();

        var seen = 0;
        List<Part> Items(int id, int depth)
        {
            if (depth > MaxDepth) throw new ReportException($"אפשר לקנן תנאים עד {MaxDepth} רמות.");
            return [.. parts.Where(p => p.Group == id).Select(p => p.Part), .. groups.Where(g => g.Id != 0 && g.Parent == id).Select(g => { seen++; return Group(Items(g.Id, depth + 1), g.Mode); }).OfType<Part>()];
        }
        var top = Items(0, 0);
        if (seen != groups.Count(g => g.Id != 0)) throw new ReportException("הקבוצות של התנאים לא תקינות. יש לבנות אותן מחדש בלשונית הסינון."); // קבוצה שמכילה את עצמה
        var mode = groups.FirstOrDefault(g => g.Id == 0)?.Mode ?? GroupMode.All;
        return mode == GroupMode.All ? top.Select(p => p.InAll).ToList() : Group(top, mode) is { } all ? [all.InAll] : [];
    }

    private static Part? Group(List<Part> items, GroupMode mode)
    {
        if (items.Count == 0) return null;
        if (items.Count == 1 && mode != GroupMode.None) return items[0];
        var unless = items.Any(i => i.Unless is null) ? null : items.SelectMany(i => i.Unless!).Distinct().ToList();
        var sql = $"({string.Join(mode == GroupMode.All ? " AND " : " OR ", items.Select(i => mode == GroupMode.All ? i.InAll : i.InAny))})";
        // ב-SQL ההיפוך של תנאי על ערך ריק הוא "לא ידוע", והשורה הייתה נעלמת
        return new Part(mode == GroupMode.None ? $"(CASE WHEN {sql} THEN 0 ELSE 1 END = 1)" : sql, unless);
    }
}
