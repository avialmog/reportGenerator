using System.Text.Json.Serialization;

namespace ReportGenerator.Core;

/// <summary>איך התוצאה מוצגת. Bars: טבלה שבה אורך הצבע בתא מראה את גודל המספר. Fields: סיכום של כל עמודה במקום השורות.</summary>
public enum ViewKind { Table, Bars, Cards, Pivot, Fields }

/// <summary>התצוגה שנשמרת עם הדוח. Row, Column, Value ו-Bars הם מיקומים ברשימת השדות.</summary>
/// <param name="Column">בטבלת ציר: עמודה לכל ערך של השדה הזה. null: רק עמודה אחת של סיכום.</param>
/// <param name="Value">בטבלת ציר: השדה שמסכמים. null: סופרים שורות.</param>
/// <param name="Heat">בטבלת ציר: צבע חזק יותר לערך גדול יותר.</param>
/// <param name="Bars">באילו עמודות להציג צבע. null: בכל העמודות המספריות שאינן מפתח.</param>
public sealed record ViewSettings(ViewKind Kind = ViewKind.Table, int? Row = null, int? Column = null, int? Value = null, Summary Function = Summary.Sum, bool Heat = true, IReadOnlyList<int>? Bars = null);

public sealed record PivotRow(string Name, IReadOnlyList<double?> Values, IReadOnlyList<string> Texts, string Total);
/// <param name="Corner">הכותרת שמעל שמות השורות.</param>
public sealed record PivotView(string Title, string Corner, IReadOnlyList<string> Columns, IReadOnlyList<PivotRow> Rows, IReadOnlyList<string> Totals, string Total)
{
    /// <summary>אותה טבלה עם המספרים עצמם, לגיליון ב-Excel</summary>
    [JsonIgnore] public ReportLayout Layout { get; init; } = new([], [], false);
}
public sealed record ValueCount(string Text, int Count);
/// <param name="Steps">כמה ערכים יש בכל אחד מהחלקים השווים שבין Min ל-Max.</param>
public sealed record FieldView(int Field, string Header, FieldKind Kind, int Filled, int Empty, int Distinct, string? Min, string? Max, string? Sum, string? Average, IReadOnlyList<ValueCount> Top, IReadOnlyList<int>? Steps);
public sealed record ResultLook(PivotView? Pivot = null, IReadOnlyList<FieldView>? Fields = null, IReadOnlyList<string>? Notes = null);

public static class ViewBuilder
{
    public const int MaxColumns = 60, MaxRows = 2000, Steps = 12, TopValues = 5;
    private const string Empty = "(ריק)";

    /// <summary>null כשהתצוגה היא השורות עצמן. הגדרה חסרה מוחזרת כהערה ולא כשגיאה, כדי שהדוח עדיין ירוץ.</summary>
    public static ResultLook? Build(ReportResult result, ReportDefinition report) => report.View switch
    {
        { Kind: ViewKind.Pivot } v => Pivot(result, v),
        { Kind: ViewKind.Fields } => new(Fields: Fields(result)),
        _ => null,
    };

    private static ResultLook Pivot(ReportResult result, ViewSettings v)
    {
        bool Bad(int? i) => i is { } n && (n < 0 || n >= result.Columns.Count);
        if (v.Row is not { } by || Bad(v.Row) || Bad(v.Column) || Bad(v.Value)) return new(Notes: ["יש לבחור את השדות של טבלת הציר."]);
        var function = v.Value is null || v.Function == Summary.Value ? Summary.Count : v.Function; var value = v.Value ?? by;
        if (function is Summary.Sum or Summary.Average && result.Columns[value].Kind is not (FieldKind.Integer or FieldKind.Decimal) && result.Rows.Any(r => r[value] is not null and not (int or long or decimal or double)))
            return new(Notes: [$"{LayoutBuilder.Name(function)} אפשרי רק לשדה מספרי, ו-{result.Columns[value].Header} אינו כזה."]);

        var notes = new List<string>(); var source = result.Columns[value];
        var format = function == Summary.Count ? new OutputColumn(source.Header, FieldKind.Integer, new FieldFormat(Thousands: true))
            : function == Summary.Average && source.Kind == FieldKind.Integer ? source with { Kind = FieldKind.Decimal, Format = source.Format with { NumberDate = null } } : source;
        // בספירה בלי שדה נספרות השורות, גם כשהערך ריק
        object? Value(List<object?[]>? rows) => rows is null ? null : function == Summary.Count ? v.Value is null ? (long)rows.Count : (long)rows.Count(r => r[value] is not null) : rows.All(r => r[value] is null) ? null : LayoutBuilder.Summarize(rows, value, function, 0, rows.Count);
        string Text(object? x) => x is null ? "" : ValueFormatter.Format(format.Format.Decimals is null && x is decimal m ? Math.Round(m, 2) : x, format);

        var rows = Groups(result.Rows, by, result.Columns[by]); var columns = v.Column is { } c ? Groups(result.Rows, c, result.Columns[c]) : [];
        if (rows.Count > MaxRows) { notes.Add($"מוצגות {MaxRows:N0} שורות מתוך {rows.Count:N0}. הסיכומים כוללים את כולן."); rows = rows.Take(MaxRows).ToList(); }
        if (columns.Count > MaxColumns) { notes.Add($"מוצגות {MaxColumns} עמודות מתוך {columns.Count:N0}. הסיכומים כוללים את כולן. כדאי לבחור לעמודות שדה עם פחות ערכים."); columns = columns.Take(MaxColumns).ToList(); }
        var place = columns.Select((x, i) => (x.Name, i)).ToDictionary(x => x.Name, x => x.i);
        var table = rows.Select(r =>
        {
            var cells = new List<object?[]>?[columns.Count];
            if (v.Column is { } split) foreach (var row in r.Rows) if (place.TryGetValue(Key(row[split], result.Columns[split]), out var i)) (cells[i] ??= []).Add(row);
            return (r.Name, Cells: cells.Select(Value).ToArray(), Total: Value(r.Rows));
        }).ToList();
        var totals = columns.Select(x => Value(x.Rows)).ToArray(); var all = Value(result.Rows.ToList());

        var what = function == Summary.Count ? v.Value is null ? "מספר שורות" : $"מספר {source.Header}" : $"{LayoutBuilder.Name(function)} {source.Header}";
        const string Sum = "סה״כ"; var whole = function is Summary.Sum or Summary.Count ? Sum : "הכול";
        OutputColumn[] heads = [new(result.Columns[by].Header, FieldKind.Text, new()), .. columns.Select(x => format with { Header = x.Name }), format with { Header = columns.Count == 0 ? what : whole }];
        var layout = new ReportLayout(heads, [.. table.Select(r => new ReportRow(RowKind.Detail, 0, [r.Name, .. r.Cells, r.Total])), new ReportRow(RowKind.Total, 0, [null, .. totals, all], whole)], result.Truncated);
        var corner = result.Columns[by].Header; var title = $"{what} לפי {corner}" + (v.Column is { } k ? $" ו{(result.Columns[k].Header is ['ו', ..] ? "-" : "")}{result.Columns[k].Header}" : "");
        static double? Number(object? x) => x is null or string or DateTime or bool ? null : Convert.ToDouble(x) is var d && double.IsFinite(d) ? d : null;
        return new(new PivotView(title, corner, heads[1..^1].Select(h => h.Header).ToList(), table.Select(r => new PivotRow(r.Name, r.Cells.Select(Number).ToList(), r.Cells.Select(Text).ToList(), Text(r.Total))).ToList(), totals.Select(Text).ToList(), Text(all)) { Layout = layout }, Notes: notes);
    }

    /// <summary>מספר אחד מכל הדוח, למשל סך השכר. מחזיר את הערך ומה הוא.</summary>
    public static (string Text, string Label) Number(ReportResult result, int field, Summary function)
    {
        var c = result.Columns[field];
        if (function is Summary.Sum or Summary.Average && c.Kind is not (FieldKind.Integer or FieldKind.Decimal) && result.Rows.Any(r => r[field] is not null and not (int or long or decimal or double))) throw new ReportException($"{LayoutBuilder.Name(function)} אפשרי רק לשדה מספרי, ו-{c.Header} אינו כזה.");
        var v = LayoutBuilder.Summarize(result.Rows, field, function == Summary.Value ? Summary.Count : function, 0, result.Rows.Count);
        var format = function is Summary.Count or Summary.Value ? new OutputColumn(c.Header, FieldKind.Integer, new FieldFormat(Thousands: true)) : c.Format.NumberDate is null or NumberDate.None ? c with { Format = c.Format with { Thousands = c.Format.Thousands ?? true } } : c;
        return (v is null ? "" : ValueFormatter.Format(format.Format.Decimals is null && v is decimal m ? Math.Round(m, 2) : v, format), $"{LayoutBuilder.Name(function == Summary.Value ? Summary.Count : function)} {c.Header}");
    }

    private static string Key(object? v, OutputColumn c) => v is null or "" ? Empty : ValueFormatter.Format(v, c);
    /// <summary>הערכים השונים מסודרים לפי הערך עצמו ולא לפי הטקסט, וריק בסוף</summary>
    private static List<(string Name, object? Raw, List<object?[]> Rows)> Groups(IReadOnlyList<object?[]> rows, int field, OutputColumn c)
    {
        var groups = new List<(string Name, object? Raw, List<object?[]> Rows)>(); var at = new Dictionary<string, int>();
        foreach (var row in rows)
        {
            var key = Key(row[field], c);
            if (!at.TryGetValue(key, out var i)) { at[key] = i = groups.Count; groups.Add((key, row[field], [])); }
            groups[i].Rows.Add(row);
        }
        return groups.OrderBy(g => g.Raw is null or "" ? 1 : 0).ThenBy(g => g.Raw, Comparer<object?>.Create(LayoutBuilder.Compare)).ToList();
    }

    private static List<FieldView> Fields(ReportResult result)
    {
        var views = new List<FieldView>();
        foreach (var (i, c) in result.Columns.Index().Where(x => !x.Item.Format.Hidden))
        {
            var groups = Groups(result.Rows, i, c); var blank = groups.Where(g => g.Raw is null or "").Sum(g => g.Rows.Count); var known = groups.Where(g => g.Raw is not (null or "")).ToList();
            var numeric = c.Kind is FieldKind.Integer or FieldKind.Decimal && c.Format.NumberDate is null or NumberDate.None && known.All(g => g.Raw is byte or short or int or long or decimal or double or float);
            string? Of(Summary s) => LayoutBuilder.Summarize(result.Rows, i, s, 0, result.Rows.Count) is { } v ? ValueFormatter.Format(s == Summary.Average && v is decimal m ? Math.Round(m, 2) : v, s == Summary.Average && c.Kind == FieldKind.Integer ? c with { Kind = FieldKind.Decimal } : c) : null;
            views.Add(new(i, c.Header, c.Kind, result.Rows.Count - blank, blank, known.Count, known.Count == 0 ? null : known[0].Name, known.Count == 0 ? null : known[^1].Name, numeric ? Of(Summary.Sum) : null, numeric ? Of(Summary.Average) : null,
                known.OrderByDescending(g => g.Rows.Count).Take(TopValues).Select(g => new ValueCount(g.Name, g.Rows.Count)).ToList(), numeric && known.Count > TopValues ? Spread(known.Select(g => (Convert.ToDouble(g.Raw), g.Rows.Count)).ToList()) : null));
        }
        return views;
    }

    private static List<int>? Spread(List<(double Value, int Count)> values)
    {
        var (from, to) = (values.Min(v => v.Value), values.Max(v => v.Value)); if (!double.IsFinite(to - from) || to <= from) return null;
        var steps = new int[Steps]; foreach (var (v, n) in values) steps[Math.Min(Steps - 1, (int)((v - from) / (to - from) * Steps))] += n;
        return [.. steps];
    }
}
