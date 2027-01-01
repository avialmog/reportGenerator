namespace ReportGenerator.Core;

public enum RowKind { GroupHeader, Detail, GroupFooter, Total }

/// <summary>
/// שורה בדוח המוכן. Cells הוא באורך מספר העמודות המוצגות. Text הוא כיתוב של שורת קבוצה או סיכום,
/// והוא תמיד בעמודה הראשונה, שבשורה כזאת ריקה.
/// </summary>
public sealed record ReportRow(RowKind Kind, int Level, object?[] Cells, string? Text = null, bool PageBreakAfter = false, CellStyle?[]? Styles = null);

public sealed record ReportLayout(IReadOnlyList<OutputColumn> Columns, IReadOnlyList<ReportRow> Rows, bool Truncated);

/// <summary>מסדר את השורות בקבוצות, ומוסיף ראש קבוצה, סוף קבוצה, סיכומי ביניים וסיכום כללי.</summary>
public static class LayoutBuilder
{
    /// <param name="sortRows">true לתוצאה של פרוצדורה, שאי אפשר לבקש ממנה סדר שורות.</param>
    public static ReportLayout Build(ReportResult result, ReportDefinition report, bool sortRows)
    {
        var groups = report.Groups ?? [];
        var totals = report.Totals ?? [];
        Validate(result, groups, totals);

        // שדה שמוצג בראש קבוצה לא חוזר בכל שורת פירוט
        var inHeaders = groups.SelectMany(g => (g.Header ?? []).Where(h => h.Function == Summary.Value).Select(h => h.Field).Append(g.Field)).ToHashSet();
        var visible = Enumerable.Range(0, result.Columns.Count).Where(i => !result.Columns[i].Format.Hidden && !inHeaders.Contains(i)).ToList();
        if (visible.Count == 0 && result.Columns.Count > 0)
            throw new ReportException("כל השדות מוסתרים או נמצאים בראש קבוצה. יש להשאיר לפחות שדה אחד בשורות הפירוט.");

        IReadOnlyList<object?[]> rows = result.Rows;
        if (sortRows) rows = Sorted(rows, groups, report.Sorts ?? []);

        var output = new List<ReportRow>();
        AddLevel(0, 0, rows.Count);
        if (totals.Count > 0) AddFooter(totals, 0, rows.Count, RowKind.Total, 0, result.Truncated ? "סיכום כללי (חלקי)" : "סיכום כללי");
        return new ReportLayout(visible.Select(i => result.Columns[i]).ToList(), output, result.Truncated);

        void AddLevel(int level, int from, int to)
        {
            if (level == groups.Count)
            {
                for (var i = from; i < to; i++) output.Add(new ReportRow(RowKind.Detail, level, visible.Select(c => rows[i][c]).ToArray(), Styles: Styled(rows[i])));
                return;
            }
            var g = groups[level];
            for (var start = from; start < to;)
            {
                var end = start + 1;
                while (end < to && Compare(rows[start][g.Field], rows[end][g.Field]) == 0) end++;
                var title = Display(rows[start][g.Field], g.Field);

                // שדה הקיבוץ תמיד ראשון, אלא אם המשתמש כבר מיקם אותו בעצמו
                var header = g.Header ?? [];
                if (!header.Any(h => h.Field == g.Field && h.Function == Summary.Value)) header = [new BandItem(g.Field), .. header];
                output.Add(Line(RowKind.GroupHeader, level, string.Join("  |  ", header.Select(h => Caption(h, start, end, first: true)))));

                AddLevel(level + 1, start, end);
                AddFooter(g.Footer ?? [], start, end, RowKind.GroupFooter, level, title);
                if (g.PageBreak && end < to) output[^1] = output[^1] with { PageBreakAfter = true };
                start = end;
            }
        }

        // שורה לכל סוג סיכום, כל ערך מתחת לעמודה שלו. מה שאין לו עמודה נכתב כטקסט.
        void AddFooter(IReadOnlyList<BandItem> items, int from, int to, RowKind kind, int level, string title)
        {
            var loose = items.Where(i => i.Function == Summary.Value || !visible.Contains(i.Field)).ToList();
            foreach (var byFunction in items.Except(loose).GroupBy(i => i.Function))
            {
                var cells = new object?[visible.Count];
                foreach (var item in byFunction) cells[visible.IndexOf(item.Field)] = Summarize(item, from, to);
                var label = byFunction.Select(i => i.Label).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                var text = label ?? (byFunction.Key == Summary.Sum ? (kind == RowKind.Total ? title : $"סה״כ {title}") : $"{Name(byFunction.Key)}: {title}");
                if (cells[0] is null) output.Add(new ReportRow(kind, level, cells, text));
                else { output.Add(Line(kind, level, text)); output.Add(new ReportRow(kind, level, cells)); }
            }
            if (loose.Count > 0) output.Add(Line(kind, level, string.Join("  |  ", loose.Select(i => Caption(i, from, to, first: false)))));
        }

        CellStyle?[]? Styled(object?[] row) => result.Styles?.TryGetValue(row, out var s) == true ? visible.Select(c => CellStyle.Merge(s.All, s.Cells.GetValueOrDefault(c))).ToArray() : null;

        ReportRow Line(RowKind kind, int level, string text) => new(kind, level, new object?[visible.Count], text);

        string Display(object? v, int field) => v is null or "" ? "(ריק)" : ValueFormatter.Format(v, result.Columns[field]);

        string Caption(BandItem item, int from, int to, bool first)
        {
            var c = result.Columns[item.Field];
            var label = !string.IsNullOrWhiteSpace(item.Label) ? item.Label : item.Function == Summary.Value ? c.Header : $"{Name(item.Function)} {c.Header}";
            var value = item.Function == Summary.Value ? from == to ? null : rows[first ? from : to - 1][item.Field] : Summarize(item, from, to);
            return $"{label}: {Display(value, item.Field)}";
        }

        object? Summarize(BandItem item, int from, int to) => LayoutBuilder.Summarize(rows, item.Field, item.Function, from, to);
    }

    internal static object? Summarize(IReadOnlyList<object?[]> rows, int field, Summary function, int from, int to)
    {
        var values = new List<object>();
        for (var i = from; i < to; i++) if (rows[i][field] is { } v) values.Add(v);
        return function switch
        {
            Summary.Count => (long)values.Count,
            Summary.Sum => Sum(values),
            Summary.Average => values.Count == 0 ? null : Sum(values) switch { double d => d / values.Count, decimal m => m / values.Count, _ => null },
            Summary.Min => values.Count == 0 ? null : values.Aggregate((a, b) => Compare(b, a) < 0 ? b : a),
            Summary.Max => values.Count == 0 ? null : values.Aggregate((a, b) => Compare(b, a) > 0 ? b : a),
            _ => null,
        };
    }

    public static string Name(Summary s) => s switch { Summary.Sum => "סה״כ", Summary.Average => "ממוצע", Summary.Count => "מספר", Summary.Min => "מינימום", Summary.Max => "מקסימום", _ => "" };

    private static object Sum(List<object> values)
    {
        if (!values.Any(v => v is double or float))
            try { return values.Sum(Convert.ToDecimal); } catch (OverflowException) { }
        return values.Sum(Convert.ToDouble);
    }

    /// <summary>השורות בסדר שהדוח מבקש, לתוצאה שלא מוינה במסד.</summary>
    public static ReportResult Sort(ReportResult result, ReportDefinition report)
    {
        Validate(result, report.Groups ?? [], report.Totals ?? []);
        return result with { Rows = Sorted(result.Rows, report.Groups ?? [], report.Sorts ?? []) };
    }

    private static List<object?[]> Sorted(IReadOnlyList<object?[]> rows, IReadOnlyList<GroupLevel> groups, IReadOnlyList<ReportSort> sorts)
    {
        var keys = groups.Select(g => new ReportSort(g.Field, g.Descending)).Concat(sorts).DistinctBy(s => s.Field).ToList();
        var comparer = Comparer<object?>.Create(Compare);
        IOrderedEnumerable<object?[]> ordered = rows.OrderBy(_ => 0); // מיון יציב: בלי מפתחות נשאר הסדר של הפרוצדורה
        foreach (var k in keys) ordered = k.Descending ? ordered.ThenByDescending(r => r[k.Field], comparer) : ordered.ThenBy(r => r[k.Field], comparer);
        return ordered.ToList();
    }

    /// <summary>כמו ברירת המחדל של SQL Server: בלי הבדל בין אותיות גדולות לקטנות ובלי רווחים בסוף.</summary>
    internal static int Compare(object? a, object? b) => (a, b) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        (string x, string y) => string.Compare(x.TrimEnd(), y.TrimEnd(), StringComparison.InvariantCultureIgnoreCase),
        (IComparable x, _) when a.GetType() == b.GetType() => x.CompareTo(b),
        _ => string.CompareOrdinal(a.ToString(), b.ToString()),
    };

    private static void Validate(ReportResult r, IReadOnlyList<GroupLevel> groups, IReadOnlyList<BandItem> totals)
    {
        foreach (var c in r.Columns)
        {
            if (c.Format.Decimals is < 0 or > 10) throw new ReportException("מספר הספרות אחרי הנקודה צריך להיות בין 0 ל-10.");
            if (c.Format.Width is < 40 or > 800) throw new ReportException("רוחב העמודה צריך להיות בין 40 ל-800.");
            if (c.Format.DateFormat is { } d && !FieldFormat.DateFormats.Contains(d)) throw new ReportException("תבנית התאריך לא מוכרת.");
        }
        if (groups.Select(g => g.Field).Distinct().Count() != groups.Count) throw new ReportException("אותו שדה נבחר לשתי קבוצות.");
        foreach (var item in groups.SelectMany(g => (g.Header ?? []).Concat(g.Footer ?? []).Append(new BandItem(g.Field))).Concat(totals))
        {
            if (item.Field < 0 || item.Field >= r.Columns.Count) throw new ReportException("הקבוצות או הסיכומים מתייחסים לשדה שלא נמצא בדוח.");
            var c = r.Columns[item.Field];
            if (item.Function is Summary.Sum or Summary.Average && c.Kind is not (FieldKind.Integer or FieldKind.Decimal) && r.Rows.Any(x => x[item.Field] is not null))
                throw new ReportException($"{Name(item.Function)} אפשרי רק לשדה מספרי, ו-{c.Header} אינו כזה.");
        }
    }
}
