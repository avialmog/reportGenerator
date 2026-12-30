using System.Globalization;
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
                return DateTime.TryParseExact(v, ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], inv, DateTimeStyles.None, out var t)
                    && t.Year is >= 1753 and < 9999 ? t : throw Bad("תאריך");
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
    public static Dictionary<string, string?> Resolve(ReportDefinition report, IReadOnlyDictionary<string, string?>? supplied)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in report.Parameters ?? [])
        {
            if (!NamePattern().IsMatch(p.Name)) throw new ReportException($"שם הפרמטר \"{p.Name}\" לא תקין. מותר אותיות, ספרות וקו תחתון.");
            if (p.Name.ToLowerInvariant() is "format" or "database") throw new ReportException($"השם {p.Name} שמור לשימוש ה-API. יש לבחור שם אחר לפרמטר.");
            // ערך ריק שהוזן במפורש נשאר ריק, כדי שאפשר יהיה לנקות ברירת מחדל
            var value = supplied is not null && supplied.TryGetValue(p.Name, out var given) ? given : p.Default;
            if (string.IsNullOrEmpty(value)) value = null;
            var label = string.IsNullOrWhiteSpace(p.Label) ? p.Name : p.Label;
            if (value is null && p.Required) throw new ReportException($"יש להזין ערך לפרמטר {label}.");
            if (value is not null) ValueParser.Parse(value, p.Kind, "", label);
            // ב-SQL אין הבדל בין אותיות גדולות לקטנות בשמות פרמטרים
            if (!values.TryAdd(p.Name, value)) throw new ReportException($"יש שני פרמטרים בשם {p.Name}.");
        }
        return values;
    }

    /// <summary>מציב את ערכי הפרמטרים בסינונים. סינון שהפרמטר שלו ריק לא מופעל.</summary>
    public static ReportDefinition ApplyToFilters(ReportDefinition report, IReadOnlyDictionary<string, string?> values) => report with
    {
        Filters = (report.Filters ?? [])
            .Select(f => f.Parameter is null || f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty ? f : f with { Value = Lookup(values, f.Parameter) })
            .Where(f => f.Parameter is null || f.Value is not null || f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty)
            .ToList(),
    };

    public static IReadOnlyList<BoundArgument> BindArguments(Procedure procedure, ProcedureCall call, IReadOnlyDictionary<string, string?> values)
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
            // ערך ריק בטקסט הוא מחרוזת ריקה; בכל סוג אחר, או כשפרמטר הדוח ריק, נשלח NULL
            if (text is null || (text.Length == 0 && p.Kind != FieldKind.Text)) bound.Add(new BoundArgument(p, null));
            else bound.Add(new BoundArgument(p, ValueParser.Parse(text, p.Kind.Value, p.SqlType, p.Name)));
        }
        return bound;
    }

    private static string? Lookup(IReadOnlyDictionary<string, string?> values, string name) =>
        values.TryGetValue(name, out var v) ? v : throw new ReportException($"הפרמטר {name} לא מוגדר בדוח.");
}
