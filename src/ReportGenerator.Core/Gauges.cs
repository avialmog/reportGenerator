using System.Text.Json.Serialization;

namespace ReportGenerator.Core;

/// <summary>
/// מד: ערך אחד מהדוח על סקלה עם אזורי צבע. Field, By ו-MaxField הם מיקומים ברשימת השדות.
/// </summary>
/// <param name="By">מד נפרד לכל ערך של השדה הזה. null: מד אחד לכל הדוח.</param>
/// <param name="Max">סוף הסקלה. בלעדיו ובלי MaxField נבחר מספר עגול מעל הערך הגדול ביותר.</param>
/// <param name="MaxField">סוף הסקלה נלקח משדה, למשל יעד. הוא מסוכם כמו הערך.</param>
/// <param name="Low">עד האחוז הזה מהסקלה הוא האזור הראשון, ומ-High האחרון. כשאחד מהם חסר אין אזורי צבע.</param>
/// <param name="LowIsGood">ערך נמוך הוא הטוב, למשל ימי מחלה.</param>
/// <param name="SeriesBy">בגרף: סדרה נפרדת לכל ערך של השדה הזה.</param>
/// <param name="Second">בגרף: שדה נוסף שמוצג לצד הערך, למשל יעד ליד ביצוע.</param>
/// <param name="ByValue">בגרף: מהגדול לקטן, ולא לפי הסדר בדוח.</param>
public sealed record GaugeSettings(int Field, Summary Function = Summary.Sum, string? Title = null, int? By = null, decimal Min = 0, decimal? Max = null, int? MaxField = null,
    int? Low = 50, int? High = 80, bool LowIsGood = false,
    ChartKind Kind = ChartKind.Gauge, int? SeriesBy = null, int? Second = null, bool ByValue = false);

/// <summary>Gauge הוא ברירת המחדל, כי דוחות שנשמרו לפני שהיו גרפים מכילים רק מדים.</summary>
public enum ChartKind { Gauge, Column, Bar, Line, Pie, StackedColumn, PercentColumn, StackedBar, Area, Doughnut, Combo, Scatter, Radar }
public static class ChartKinds
{
    public static bool IsPie(this ChartKind k) => k is ChartKind.Pie or ChartKind.Doughnut;
    public static bool IsStacked(this ChartKind k) => k is ChartKind.StackedColumn or ChartKind.PercentColumn or ChartKind.StackedBar;
    /// <summary>הציר הוא רצף, ולכן תאריכים ומספרים מסודרים לפי הערך</summary>
    public static bool IsContinuous(this ChartKind k) => k is ChartKind.Line or ChartKind.Area;
}
public sealed record ChartSeries(string Name, IReadOnlyList<double?> Values, IReadOnlyList<string> Texts)
{
    /// <summary>תבנית המספר ב-Excel</summary>
    [JsonIgnore] public string? Format { get; init; }
}
/// <param name="Notes">מה לא מוצג, ולמה.</param>
public sealed record Chart(ChartKind Kind, string Title, IReadOnlyList<string> Categories, IReadOnlyList<ChartSeries> Series, IReadOnlyList<string> Notes);

public enum GaugeLevel { None, Bad, Middle, Good }
public sealed record GaugeZone(double From, double To, GaugeLevel Level);

/// <param name="Position">המקום על הסקלה, מ-0 עד 1. null: אין ערך, או שאין סקלה.</param>
/// <param name="Percent">האחוז האמיתי, גם מעל 100.</param>
public sealed record Gauge(string Title, string? Group, string Text, string MinText, string MaxText, double? Position, double? Percent, GaugeLevel Level, IReadOnlyList<GaugeZone> Zones)
{
    // המספרים עצמם, לקובץ Excel
    [JsonIgnore] public decimal? Value { get; init; }
    [JsonIgnore] public decimal Min { get; init; }
    [JsonIgnore] public decimal? Max { get; init; }
    [JsonIgnore] public string? Format { get; init; }
}

/// <param name="More">כמה ערכים של By לא מוצגים.</param>
public sealed record GaugeSet(IReadOnlyList<Gauge> Gauges, int More, bool Partial, Chart? Chart = null);

public static partial class GaugeBuilder
{
    public const int MaxGauges = 12, MaxGroups = 48;

    public static IReadOnlyList<GaugeSet> Build(ReportResult result, ReportDefinition report)
    {
        var all = report.Gauges ?? [];
        if (all.Count > MaxGauges) throw new ReportException($"אפשר להגדיר עד {MaxGauges} גרפים בדוח.");
        return all.Select(g => g.Kind == ChartKind.Gauge ? Build(result, g) : new GaugeSet([], 0, result.Truncated, Chart(result, g))).ToList();
    }

    private static GaugeSet Build(ReportResult result, GaugeSettings g)
    {
        OutputColumn Column(int i) => i >= 0 && i < result.Columns.Count ? result.Columns[i] : throw new ReportException("מד מתייחס לשדה שלא נמצא בדוח.");
        var column = Column(g.Field); var name = string.IsNullOrWhiteSpace(g.Title) ? g.Function == Summary.Count ? $"{LayoutBuilder.Name(g.Function)} {column.Header}" : column.Header : g.Title;
        if (g.Function == Summary.Value) throw new ReportException($"במד {name} יש לבחור סכום, ממוצע, ספירה, מינימום או מקסימום.");
        if (g.Low is { } l && g.High is { } h && (l < 0 || h > 100 || l > h)) throw new ReportException($"במד {name} גבולות הצבעים צריכים להיות בין 0 ל-100, והראשון לא גדול מהשני.");
        Numeric(result, g.Field, g.Function, name);
        // ספירה מול יעד: סופרים את השורות, אבל את היעד עצמו מסכמים
        var limitBy = g.Function == Summary.Count ? Summary.Sum : g.Function;
        if (g.MaxField is { } m) { Column(m); Numeric(result, m, limitBy, name); }

        var groups = new List<(string? Name, List<object?[]> Rows)>();
        if (g.By is { } by)
        {
            var c = Column(by); var at = new Dictionary<string, int>();
            foreach (var row in result.Rows)
            {
                var key = row[by] is null or "" ? "(ריק)" : ValueFormatter.Format(row[by], c);
                if (!at.TryGetValue(key, out var i)) { at[key] = i = groups.Count; groups.Add((key, [])); }
                groups[i].Rows.Add(row);
            }
        }
        else groups.Add((null, result.Rows.ToList()));
        var more = Math.Max(0, groups.Count - MaxGroups); groups = groups.Take(MaxGroups).ToList();

        decimal? Number(List<object?[]> rows, int field, Summary function) => LayoutBuilder.Summarize(rows, field, function, 0, rows.Count) switch
        {
            null => null,
            double d when !double.IsFinite(d) || Math.Abs(d) > 1e27 => null,
            var v => Convert.ToDecimal(v),
        };
        // סכום של שדה שכולו ריק הוא 0, אבל במד הוא "אין נתונים"
        var values = groups.Select(x => (x.Name, x.Rows, Value: g.Function != Summary.Count && x.Rows.All(r => r[g.Field] is null) ? null : Number(x.Rows, g.Field, g.Function))).ToList();
        var largest = values.Max(v => v.Value) ?? 0; var auto = Round(largest > g.Min ? largest : g.Min + 1);
        var format = g.Function == Summary.Count ? new OutputColumn(column.Header, FieldKind.Integer, new FieldFormat(Thousands: true)) : column;
        string Text(decimal v) => ValueFormatter.Format(format.Format.Decimals is null ? Math.Round(v, 2) : v, format);
        string End(decimal v) => v == Math.Truncate(v) ? ValueFormatter.Format(v, format with { Format = format.Format with { Decimals = 0 } }) : Text(v); // בקצוות הסקלה אין צורך ב-.00

        return new GaugeSet(values.Select(v =>
        {
            var max = g.MaxField is { } f ? Number(v.Rows, f, limitBy) : g.Max ?? auto;
            if (g.MaxField is null && g.Max is { } fixedMax && fixedMax <= g.Min) throw new ReportException($"במד {name} סוף הסקלה צריך להיות גדול מההתחלה.");
            double? percent = v.Value is { } value && max is { } top && top > g.Min ? (double)((value - g.Min) / (top - g.Min)) * 100 : null; // בלי יעד אין סקלה
            return new Gauge(name, v.Name, v.Value is { } shown ? Text(shown) : "אין נתונים", End(g.Min), max is { } end && end > g.Min ? End(end) : "אין יעד", percent is { } p ? Math.Clamp(p / 100, 0, 1) : null, percent is { } x ? Math.Round(x, 1) : null, LevelOf(percent, g), Zones(g))
                { Value = v.Value, Min = g.Min, Max = max is { } last && last > g.Min ? last : null, Format = XlsxExporter.NumberFormat(format, v.Value ?? 0m) };
        }).ToList(), more, result.Truncated);
    }

    private static void Numeric(ReportResult r, int field, Summary function, string name)
    {
        if (function != Summary.Count && r.Columns[field].Kind is not (FieldKind.Integer or FieldKind.Decimal) && r.Rows.Any(x => x[field] is not null and not (int or long or decimal or double)))
            throw new ReportException($"במד {name} השדה {r.Columns[field].Header} צריך להיות מספרי.");
    }

    private static GaugeLevel Turn(GaugeLevel level, GaugeSettings g) => !g.LowIsGood ? level : level switch { GaugeLevel.Bad => GaugeLevel.Good, GaugeLevel.Good => GaugeLevel.Bad, _ => level };
    private static GaugeLevel LevelOf(double? percent, GaugeSettings g) => percent is not { } p || g.Low is not { } low || g.High is not { } high ? GaugeLevel.None : Turn(p < low ? GaugeLevel.Bad : p < high ? GaugeLevel.Middle : GaugeLevel.Good, g);
    private static IReadOnlyList<GaugeZone> Zones(GaugeSettings g) => g.Low is not { } low || g.High is not { } high ? [] :
        new GaugeZone[] { new(0, low / 100.0, Turn(GaugeLevel.Bad, g)), new(low / 100.0, high / 100.0, GaugeLevel.Middle), new(high / 100.0, 1, Turn(GaugeLevel.Good, g)) }.Where(z => z.To > z.From).ToList();

    /// <summary>המספר העגול הקרוב מלמעלה: 1, 2, 2.5 או 5 כפול חזקה של 10.</summary>
    private static decimal Round(decimal v)
    {
        if (v <= 0) return 0;
        var unit = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)v)));
        return new[] { 1m, 2m, 2.5m, 5m, 10m }.Select(s => s * unit).FirstOrDefault(x => x >= v, v);
    }
}
