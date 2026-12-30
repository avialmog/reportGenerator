using System.Globalization;
using System.Text;

namespace ReportGenerator.Core;

/// <summary>Separate: כל שאילתה מוצגת לחוד. האחרים מאחדים את השורות של כולן לתוצאה אחת.</summary>
public enum CombineMode { Separate, UnionAll, Union, Intersect, Except }
public sealed record CombinePart(string Name, ReportDefinition Report);

/// <summary>כמה דוחות או שאילתות שרצים יחד. Source מוסיף עמודה עם שם השאילתה שממנה הגיעה כל שורה.</summary>
public sealed record CombineSettings(CombineMode Mode, IReadOnlyList<CombinePart> Parts, bool Source = false)
{
    public const int MaxParts = 20;
    /// <summary>בחיתוך ובהפרש עמודת המקור הייתה הופכת כל שורה לשונה, ולכן היא לא בשימוש.</summary>
    public bool ShowSource => Source && (Mode is CombineMode.UnionAll or CombineMode.Union);
}

/// <summary>חלק של שאילתה מאוחדת. Names הם השמות של כל העמודות בחלק, ו-Shown הן אלה שמוצגות: המיקום ב-Names והתיאור.</summary>
public sealed record PartQuery(string Name, string Sql, IReadOnlyList<string> Names, IReadOnlyList<(int Index, OutputColumn Column)> Shown);

public static class Combiner
{
    /// <summary>החלקים, כשפרמטר בעל אותו שם מקבל את ההגדרה ואת הערך של הדוח הראשי.</summary>
    public static IReadOnlyList<CombinePart> Parts(ReportDefinition report)
    {
        var c = report.Combine ?? throw new InvalidOperationException();
        if (c.Parts is not { Count: > 0 }) throw new ReportException("עוד לא נוספו שאילתות לשילוב.");
        if (c.Parts.Count > CombineSettings.MaxParts) throw new ReportException($"אפשר לשלב עד {CombineSettings.MaxParts} שאילתות.");
        if (c.Parts.Any(p => p.Report.Combine is not null)) throw new ReportException("אי אפשר לשלב דוח שהוא בעצמו שילוב.");
        if (c.Mode != CombineMode.Separate && c.Parts.Count < 2) throw new ReportException("כדי לאחד צריך לפחות שתי שאילתות.");
        var all = Parameters(report);
        return c.Parts.Select(p => p with { Report = p.Report with { Fields = p.Report.Fields ?? [], Parameters = (p.Report.Parameters ?? []).Select(x => all.First(y => Same(x, y)) with { Name = x.Name, RangeStart = x.RangeStart }).ToList() } }).ToList();
    }

    /// <summary>כל הפרמטרים של הדוח ושל החלקים שלו, כל שם פעם אחת.</summary>
    public static IReadOnlyList<ReportParameter> Parameters(ReportDefinition report)
    {
        var all = (report.Parameters ?? []).ToList();
        foreach (var p in (report.Combine?.Parts ?? []).SelectMany(p => p.Report.Parameters ?? [])) if (!all.Any(x => Same(x, p))) all.Add(p);
        return all;
    }
    private static bool Same(ReportParameter a, ReportParameter b) => a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>פרוצדורה יכולה לשנות נתונים, ולכן דוח שיש בו פרוצדורה לא רץ פעם שנייה בלי שהתבקש.</summary>
    public static bool HasProcedure(ReportDefinition report) => report.Procedure is not null || (report.Combine?.Parts ?? []).Any(p => p.Report.Procedure is not null);

    /// <summary>העמודות של התוצאה המאוחדת. השמות והעיצוב מגיעים מהשאילתה הראשונה.</summary>
    public static IReadOnlyList<OutputColumn> Columns(CombineSettings settings, IReadOnlyList<(string Name, IReadOnlyList<OutputColumn> Columns)> parts)
    {
        var first = parts[0].Columns; var result = first.ToList();
        if (first.Count == 0) throw new ReportException($"אין שדות מוצגים ב\"{parts[0].Name}\".");
        foreach (var (name, columns) in parts.Skip(1))
        {
            if (columns.Count != first.Count) throw new ReportException($"כדי לאחד שאילתות צריך אותו מספר שדות. ב\"{parts[0].Name}\" יש {first.Count}, וב\"{name}\" יש {columns.Count}.");
            foreach (var (i, c) in columns.Index())
            {
                if (Family(c.Kind) != Family(first[i].Kind)) throw new ReportException($"השדה ה-{i + 1} לא מאותו סוג: \"{first[i].Header}\" ב\"{parts[0].Name}\" ו\"{c.Header}\" ב\"{name}\". יש לסדר את השדות באותו סדר בכל השאילתות.");
                if (c.Kind == FieldKind.Decimal) result[i] = result[i] with { Kind = FieldKind.Decimal };
            }
        }
        if (settings.ShowSource) result.Insert(0, new OutputColumn("מקור", FieldKind.Text, new FieldFormat()));
        // השדות של הדוח המאוחד מזוהים לפי הכותרת, ולכן היא חייבת להיות יחידה
        var used = new HashSet<string>();
        for (var i = 0; i < result.Count; i++) { var name = result[i].Header; for (var n = 2; !used.Add(name); n++) name = $"{result[i].Header} ({n})"; result[i] = result[i] with { Header = name }; }
        return result;
        static string Family(FieldKind k) => k is FieldKind.Integer or FieldKind.Decimal ? "number" : k.ToString();
    }

    /// <summary>שאילתה אחת עם UNION, עם INTERSECT או עם EXCEPT. העמודות בתוצאה הן c0, c1 וכן הלאה.</summary>
    public static string Sql(CombineSettings settings, IReadOnlyList<PartQuery> parts)
    {
        var word = settings.Mode switch { CombineMode.UnionAll => "UNION ALL", CombineMode.Union => "UNION", CombineMode.Intersect => "INTERSECT", CombineMode.Except => "EXCEPT", _ => throw new InvalidOperationException() };
        return string.Join($"\n{word}\n", parts.Select(p =>
        {
            var columns = p.Shown.Select(s => $"x.{SqlBuilder.Quote(p.Names[s.Index])}").ToList();
            if (settings.ShowSource) columns.Insert(0, $"N'{p.Name.Replace("'", "''")}'");
            // השמות ניתנים מבחוץ, כי בשאילתה שנכתבה ביד לא לכל עמודה יש שם
            return $"SELECT {string.Join(", ", columns.Select((c, i) => $"{c} AS [c{i}]"))}\nFROM (\n{p.Sql}\n) AS x ({string.Join(", ", p.Names.Select(SqlBuilder.Quote))})";
        }));
    }

    /// <summary>איחוד של תוצאות שכבר התקבלו: ממסדים שונים, מפרוצדורות, או משאילתות שאי אפשר לשלב ב-SQL.</summary>
    public static ReportResult InMemory(CombineSettings settings, IReadOnlyList<(string Name, ReportResult Result)> parts)
    {
        if (parts.FirstOrDefault(p => p.Result.Truncated) is { Name: not null } big) throw new ReportException($"השאילתה \"{big.Name}\" החזירה יותר מדי שורות לאיחוד. יש להוסיף לה סינון.");
        var data = parts.Select(p =>
        {
            var shown = Enumerable.Range(0, p.Result.Columns.Count).Where(i => !p.Result.Columns[i].Format.Hidden).ToList();
            return (p.Name, Columns: (IReadOnlyList<OutputColumn>)shown.Select(i => p.Result.Columns[i]).ToList(), Rows: p.Result.Rows.Select(r => (object?[])(settings.ShowSource ? [p.Name, .. shown.Select(i => r[i])] : shown.Select(i => r[i]).ToArray())).ToList());
        }).ToList();
        var columns = Columns(settings, data.Select(d => (d.Name, d.Columns)).ToList());
        var seen = new HashSet<string>();
        var rows = settings.Mode switch
        {
            CombineMode.UnionAll => data.SelectMany(d => d.Rows),
            CombineMode.Union => data.SelectMany(d => d.Rows).Where(r => seen.Add(Key(r))),
            _ => Compared(settings.Mode == CombineMode.Intersect),
        };
        return new ReportResult(columns, rows.ToList(), false);

        IEnumerable<object?[]> Compared(bool present)
        {
            var others = data.Skip(1).Select(d => d.Rows.Select(Key).ToHashSet()).ToList();
            return data[0].Rows.Where(r => { var k = Key(r); return others.All(o => o.Contains(k) == present) && seen.Add(k); });
        }
    }

    // כמו ברירת המחדל של SQL Server: בלי הבדל בין אותיות גדולות לקטנות, בלי רווחים בסוף, ו-NULL שווה ל-NULL
    private static string Key(object?[] row)
    {
        var b = new StringBuilder(); var inv = CultureInfo.InvariantCulture;
        foreach (var v in row)
        {
            var (type, text) = v switch
            {
                null => ('0', ""), string s => ('s', s.TrimEnd().ToUpperInvariant()), DateTime d => ('d', d.Ticks.ToString(inv)), bool x => ('b', x ? "1" : "0"),
                decimal or long or int or short or byte => ('n', Convert.ToDecimal(v, inv).ToString("0.############################", inv)), _ => ('o', Convert.ToString(v, inv) ?? ""),
            };
            b.Append(type).Append(text.Length).Append(':').Append(text);
        }
        return b.ToString();
    }
}
