using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReportGenerator.Core;

public static class ValueParser
{
    public static object Parse(string value, FieldKind kind, string sqlType, string field)
    {
        var v = value.Trim();
        var inv = CultureInfo.InvariantCulture;
        ReportException Bad(string expected) => new($"הערך \"{v}\" לא מתאים ל-{field}. נדרש {expected}.");
        switch (kind)
        {
            case FieldKind.Integer: return long.TryParse(v, NumberStyles.AllowLeadingSign, inv, out var l) ? l : throw Bad("מספר שלם");
            case FieldKind.Decimal: return decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, inv, out var d) ? d : throw Bad("מספר");
            case FieldKind.Date:
                // הטווח של datetime ב-SQL Server מתחיל ב-1753
                return DateTime.TryParseExact(v, ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyyMMdd", "dd/MM/yyyy"], inv, DateTimeStyles.None, out var t)
                    && t.Year is >= 1753 and < 9999 ? t : throw Bad("תאריך");
            case FieldKind.Month:
                return DateTime.TryParseExact(v, ["yyyy-MM", "yyyyMM", "MM/yyyy", "M/yyyy", "yyyy-MM-dd"], inv, DateTimeStyles.None, out var m)
                    && m.Year is >= 1753 and < 9999 ? new DateTime(m.Year, m.Month, 1) : throw Bad("חודש ושנה, למשל 2026-12");
            case FieldKind.Boolean: return v is "true" or "1" ? true : v is "false" or "0" ? false : throw Bad("כן או לא");
            case FieldKind.Other when sqlType == "uniqueidentifier": return Guid.TryParse(v, out var g) ? g : throw Bad("מזהה GUID");
            case FieldKind.Other when sqlType == "time": return TimeSpan.TryParse(v, inv, out var s) ? s : throw Bad("שעה");
            case FieldKind.Other when sqlType == "datetimeoffset": return DateTimeOffset.TryParse(v, inv, DateTimeStyles.AssumeLocal, out var o) ? o : throw Bad("תאריך ושעה");
            default: return value;
        }
    }
}

public sealed record BoundArgument(ProcedureParameter Parameter, object? Value);

public static partial class ParameterResolver
{
    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{N}_]*$")] private static partial Regex NamePattern();

    /// <summary>ערך לכל פרמטר: מה שהוזן בהרצה, ואם לא הוזן דבר, ברירת המחדל. null פירושו ריק.</summary>
    public static Dictionary<string, string?> Resolve(ReportDefinition report, IReadOnlyDictionary<string, string?>? supplied, DateTime? today = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in report.Parameters ?? [])
        {
            if (!NamePattern().IsMatch(p.Name)) throw new ReportException($"שם הפרמטר \"{p.Name}\" לא תקין. מותר אותיות, ספרות וקו תחתון.");
            if (p.Name.ToLowerInvariant() is "format" or "database") throw new ReportException($"השם {p.Name} שמור לשימוש ה-API. יש לבחור שם אחר לפרמטר.");
            // ערך ריק שהוזן במפורש נשאר ריק, כדי שאפשר יהיה לנקות ברירת מחדל
            var value = supplied is not null && supplied.TryGetValue(p.Name, out var given) ? given : p.Default;
            if (p.Multiple)
            {
                var list = List(value); if (list.Count > MaxValues) throw new ReportException($"אפשר לבחור עד {MaxValues:N0} ערכים.");
                var about = string.IsNullOrWhiteSpace(p.Label) ? p.Name : p.Label;
                if (list.Count == 0 && p.Required) throw new ReportException($"יש לבחור לפחות ערך אחד ל-{about}.");
                foreach (var v in list) Check(p, v, about, today ?? DateTime.Today);
                if (!values.TryAdd(p.Name, list.Count == 0 ? null : JsonSerializer.Serialize(list, Plain))) throw new ReportException($"יש שני פרמטרים בשם {p.Name}.");
                continue;
            }
            if (p.Kind is FieldKind.Date or FieldKind.Month && value is not null) value = RelativeDate(value, today ?? DateTime.Today);
            if (string.IsNullOrEmpty(value)) value = null;
            var label = string.IsNullOrWhiteSpace(p.Label) ? p.Name : p.Label;
            if (value is null && p.Required) throw new ReportException($"יש להזין ערך לפרמטר {label}.");
            if (value is not null) Check(p, value, label, today ?? DateTime.Today);
            // ב-SQL אין הבדל בין אותיות גדולות לקטנות בשמות פרמטרים
            if (!values.TryAdd(p.Name, value)) throw new ReportException($"יש שני פרמטרים בשם {p.Name}.");
        }
        foreach (var end in (report.Parameters ?? []).Where(p => p.RangeStart is not null && !p.Multiple))
        {
            var start = report.Parameters!.FirstOrDefault(p => p.Name == end.RangeStart);
            if (start is null || start.Kind != end.Kind || values[start.Name] is not { } from || values[end.Name] is not { } to) continue;
            var (a, b) = (ValueParser.Parse(from, start.Kind, "", start.Name), ValueParser.Parse(to, end.Kind, "", end.Name));
            var wrong = a is string x ? string.Compare(x, (string)b, StringComparison.CurrentCultureIgnoreCase) > 0 : ((IComparable)a).CompareTo(b) > 0;
            if (wrong) throw new ReportException($"בטווח {start.Label ?? start.Name}: ערך ההתחלה גדול מערך הסיום.");
        }
        return values;
    }

    public const int MaxValues = 1000;
    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>הערכים של פרמטר עם בחירה מרובה. ערך שאינו מערך נחשב לערך יחיד.</summary>
    public static IReadOnlyList<string> List(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        if (value.TrimStart()[0] != '[') return [value];
        try
        {
            using var d = JsonDocument.Parse(value);
            return d.RootElement.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ? e.GetRawText() : throw new ReportException("רשימת הערכים לא תקינה.")).Where(v => v.Length > 0).Distinct().ToList();
        }
        catch (JsonException) { return [value]; } // טקסט רגיל שמתחיל בסוגר מרובע
    }

    /// <summary>המאפיינים של הפרמטר נבדקים כאן ולא רק במסך, ולכן הם תקפים גם ב-API.</summary>
    private static void Check(ReportParameter p, string value, string label, DateTime today)
    {
        var parsed = ValueParser.Parse(value, p.Kind, "", label);
        if (p.Kind is FieldKind.Integer or FieldKind.Decimal or FieldKind.Date or FieldKind.Month)
        {
            // רק היום עצמו נבדק, כדי שתאריך אחרון יכלול את כל היום
            IComparable Comparable(object v) => v is DateTime d ? d.Date : Convert.ToDecimal(v);
            IComparable? Limit(string? text) => string.IsNullOrEmpty(text) ? null : Comparable(ValueParser.Parse(p.Kind is FieldKind.Date or FieldKind.Month ? RelativeDate(text, today) : text, p.Kind, "", label));
            string Show(IComparable v) => v is DateTime d ? d.ToString(p.Kind == FieldKind.Month ? "MM/yyyy" : "dd/MM/yyyy", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture)!;
            if (Limit(p.Min) is { } min && Comparable(parsed).CompareTo(min) < 0) throw new ReportException($"{label}: הערך הנמוך ביותר הוא {Show(min)}.");
            if (Limit(p.Max) is { } max && Comparable(parsed).CompareTo(max) > 0) throw new ReportException($"{label}: הערך הגבוה ביותר הוא {Show(max)}.");
        }
        if (p.Kind == FieldKind.Text && p.MaxLength is { } length && value.Length > length) throw new ReportException($"{label}: אפשר להזין עד {length} תווים.");
        if (p.Choice?.Options is { Count: > 0 } options && options.All(o => o.Value != value)) throw new ReportException($"{label}: יש לבחור ערך מהרשימה.");
    }

    /// <summary>תאריך יחסי, כדי שדוח שמור או הפעלה דרך ה-API יתאימו תמיד ליום ההרצה.</summary>
    private static string RelativeDate(string value, DateTime today)
    {
        var month = new DateTime(today.Year, today.Month, 1);
        DateTime? date = value switch
        {
            "today" => today, "yesterday" => today.AddDays(-1), "monthStart" => month, "monthEnd" => month.AddMonths(1).AddDays(-1),
            "lastMonthStart" => month.AddMonths(-1), "lastMonthEnd" => month.AddDays(-1), "yearStart" => new DateTime(today.Year, 1, 1),
            _ => null,
        };
        return date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? value;
    }

    /// <summary>מציב את ערכי הפרמטרים בסינונים, וגם בתנאים ובתקופה של שדות שמסכמים טבלה אחרת. סינון שהפרמטר שלו ריק לא מופעל.</summary>
    public static ReportDefinition ApplyToFilters(ReportDefinition report, IReadOnlyDictionary<string, string?> values)
    {
        List<ReportFilter> Filled(IReadOnlyList<ReportFilter>? filters) => (filters ?? []).Select(Fill).Where(f => f.Parameter is null || f.Value is not null || f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty).ToList();
        ReportFilter Fill(ReportFilter f)
        {
            if (f.Parameter is null || f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty) return f;
            var value = Lookup(values, f.Parameter); var p = report.Parameters!.First(p => p.Name.Equals(f.Parameter, StringComparison.OrdinalIgnoreCase));
            return f with { Value = value, ValueKind = p.Kind is FieldKind.Date or FieldKind.Month ? p.Kind : null, Values = p.Multiple ? List(value) : null };
        }
        return report with
        {
            Filters = Filled(report.Filters),
            Fields = report.Fields.Any(f => f.Calc is not null) ? report.Fields.Select(f => f.Calc is not { } c ? f : f with { Calc = c with
            {
                Conditions = Filled(c.Conditions), Period = c.Period?.BaseParameter is { } name && c.Period.BaseColumn is null ? c.Period with { BaseValue = Lookup(values, name) } : c.Period,
            } }).ToList() : report.Fields,
        };
    }

    public static IReadOnlyList<BoundArgument> BindArguments(Procedure procedure, ProcedureCall call, IReadOnlyDictionary<string, string?> values, IReadOnlyList<ReportParameter>? parameters = null)
    {
        foreach (var a in call.Arguments ?? [])
            if (procedure.Parameters.All(p => p.Name != a.Name)) throw new ReportException($"לפרוצדורה {procedure.Id} אין פרמטר בשם {a.Name}.");

        var bound = new List<BoundArgument>();
        foreach (var p in procedure.Parameters)
        {
            var a = call.Arguments?.FirstOrDefault(x => x.Name == p.Name);
            if (a is null || a.Mode == ArgumentMode.Omit)
            {
                if (p.IsOutput && p.Kind is not null) bound.Add(new BoundArgument(p, null));
                continue;
            }
            if (p.Kind is null) throw new ReportException($"סוג הפרמטר {p.Name} ({p.SqlType}) לא נתמך.");
            var text = a.Mode == ArgumentMode.Null ? null : a.Parameter is null ? a.Value : Lookup(values, a.Parameter);
            if (!string.IsNullOrEmpty(text) && a.Parameter is not null && parameters?.FirstOrDefault(q => q.Name == a.Parameter) is { Multiple: true }) text = string.Join(",", List(text)); // פרוצדורה מקבלת רשימה מופרדת בפסיקים
            else if (!string.IsNullOrEmpty(text) && a.Parameter is not null && parameters?.FirstOrDefault(q => q.Name == a.Parameter) is { } source) text = Periods.ForTarget(text, source.Kind, p.Kind.Value);
            // ערך ריק בטקסט הוא מחרוזת ריקה; בכל סוג אחר, או כשפרמטר הדוח ריק, נשלח NULL
            if (text is null || (text.Length == 0 && p.Kind != FieldKind.Text)) bound.Add(new BoundArgument(p, null));
            else bound.Add(new BoundArgument(p, ValueParser.Parse(text, p.Kind.Value, p.SqlType, p.Name)));
        }
        return bound;
    }

    private static string? Lookup(IReadOnlyDictionary<string, string?> values, string name) =>
        values.TryGetValue(name, out var v) ? v : throw new ReportException($"הפרמטר {name} לא מוגדר בדוח.");
}
