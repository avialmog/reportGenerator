using System.Globalization;

namespace ReportGenerator.Core.Letters;

/// <summary>הנתונים של מכתב אחד: השורות ששייכות אליו.</summary>
public sealed record Letter(int Number, IReadOnlyList<object?[]> Rows);

/// <summary>
/// מפרש את השדות שבתבנית. {{לקוח}} הוא ערך מהשורה הראשונה, {{שורה:כמות}} חוזר לכל שורה בטבלה, {{שורה 2:כמות}} הוא מהשורה השנייה,
/// {{סכום:כמות}} (וגם ממוצע, ספירה, מינימום, מקסימום) הוא סיכום של כל השורות, ו-{{היום}} ו-{{מספר מכתב}} הם ערכים קבועים.
/// </summary>
public sealed class LetterData
{
    public const string RowPrefix = "שורה";
    private static readonly string[] Prefixes = [RowPrefix, "row", "סכום", "sum", "ממוצע", "average", "ספירה", "count", "מינימום", "min", "מקסימום", "max"];
    public static readonly IReadOnlyList<string> Constants = ["היום", "מספר מכתב"];

    private readonly ReportResult _result;
    private readonly IReadOnlyDictionary<string, string> _mapping;
    private readonly DateTime _today;
    private readonly Dictionary<string, int> _columns = [];

    public LetterData(ReportResult result, IReadOnlyDictionary<string, string>? mapping, DateTime today)
    {
        (_result, _today) = (result, today);
        _mapping = (mapping ?? new Dictionary<string, string>()).DistinctBy(m => Normal(m.Key)).ToDictionary(m => Normal(m.Key), m => m.Value);
        foreach (var (i, c) in result.Columns.Index()) _columns.TryAdd(Normal(c.Header), i);
    }

    /// <summary>רווח וקו תחתון נחשבים זהים, כי בשדות מיזוג של Word אי אפשר לכתוב רווח.</summary>
    public static string Normal(string name) => string.Join(' ', name.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant().Replace(" :", ":").Replace(": ", ":");

    public static (string? Prefix, string Name) Split(string field)
    {
        var at = field.IndexOf(':'); if (at <= 0) return (null, field.Trim());
        var prefix = field[..at].Trim(); var word = prefix.Split(' ')[0].ToLowerInvariant();
        return Prefixes.Contains(word) ? (prefix.ToLowerInvariant(), field[(at + 1)..].Trim()) : (null, field.Trim());
    }

    /// <summary>שדה שחוזר בכל שורה של טבלה.</summary>
    public static bool IsRow(string field) => Split(field).Prefix is RowPrefix or "row";

    /// <summary>מחלק את השורות למכתבים: לפי ערך של שדה, מכתב לכל שורה (-1), או מכתב אחד לכולן (null).</summary>
    public static IReadOnlyList<Letter> Letters(ReportResult result, int? by)
    {
        if (by is null) return result.Rows.Count == 0 ? [] : [new Letter(1, result.Rows)];
        if (by < 0) return result.Rows.Select((r, i) => new Letter(i + 1, [r])).ToList();
        if (by >= result.Columns.Count) throw new ReportException("השדה שלפיו מחלקים למכתבים לא נמצא בדוח.");
        return result.Rows.GroupBy(r => r[by.Value] is string s ? s.TrimEnd().ToLowerInvariant() : r[by.Value] ?? DBNull.Value).Select((g, i) => new Letter(i + 1, g.ToList())).ToList();
    }

    private string? Target(string field)
    {
        if (!_mapping.TryGetValue(Normal(field), out var target)) return field;
        if (string.IsNullOrWhiteSpace(target)) return null;
        var (prefix, _) = Split(field); return prefix is not null && Split(target).Prefix is null ? $"{prefix}:{target}" : target;
    }

    public bool Knows(string field)
    {
        if (Target(field) is not { } target) return true;
        var (_, name) = Split(target); return _columns.ContainsKey(Normal(name)) || Constants.Contains(Normal(target));
    }

    public object? Raw(string field, Letter letter, int row, out OutputColumn? column)
    {
        column = null;
        if (Target(field) is not { } target) return null;
        var (prefix, name) = Split(target);
        if (!_columns.TryGetValue(Normal(name), out var c))
            return Normal(target) switch { "היום" => _today.Date, "מספר מכתב" => (long)letter.Number, _ => throw new ReportException($"השדה {field} שבתבנית לא נמצא בדוח.") };
        column = _result.Columns[c];
        if (prefix is null) return letter.Rows.Count > 0 ? letter.Rows[0][c] : null;
        var words = prefix.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words[0] is RowPrefix or "row")
        {
            var at = words.Length > 1 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n - 1 : row;
            return at >= 0 && at < letter.Rows.Count ? letter.Rows[at][c] : null;
        }
        var values = letter.Rows.Select(r => r[c]).OfType<object>().ToList();
        decimal Number(object v) => v is string or DateTime or bool ? throw new ReportException($"אי אפשר לחשב {words[0]} של {name}, כי השדה אינו מספרי.") : Convert.ToDecimal(v);
        return words[0] switch
        {
            "ספירה" or "count" => (long)values.Count,
            "סכום" or "sum" => values.Sum(Number),
            "ממוצע" or "average" => values.Count == 0 ? null : values.Average(Number),
            "מינימום" or "min" => values.Order(Comparer<object>.Default).FirstOrDefault(),
            _ => values.OrderDescending(Comparer<object>.Default).FirstOrDefault(),
        };
    }

    public string Text(string field, Letter letter, int row = 0) => ValueFormatter.Format(Raw(field, letter, row, out var c), c ?? new OutputColumn("", FieldKind.Other, new FieldFormat()));

    /// <summary>השדות שבתבנית ולא נמצא להם מקור.</summary>
    public IReadOnlyList<string> Missing(IEnumerable<string> fields) => fields.Where(f => !Knows(f)).ToList();
}
