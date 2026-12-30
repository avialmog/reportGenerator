using System.Globalization;

namespace ReportGenerator.Core;

/// <summary>מספר (או טקסט של ספרות) שמייצג תאריך: 202612 הוא דצמבר 2026, ו-20261230 הוא 30 בדצמבר 2026.</summary>
public enum NumberDate { None, YearMonth, YearMonthDay }

public static class Periods
{
    public static DateTime? Read(object? value, NumberDate format)
    {
        if (value is null || format == NumberDate.None) return null;
        var text = value is string s ? s.Trim() : value is decimal or double or float or long or int or short ? Convert.ToDecimal(value).ToString("0", CultureInfo.InvariantCulture) : "";
        return DateTime.TryParseExact(text, format == NumberDate.YearMonth ? "yyyyMM" : "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    public static string Pattern(NumberDate format) => format == NumberDate.YearMonth ? "MM/yyyy" : "dd/MM/yyyy";

    /// <summary>הופך ערך של תאריך או חודש למה שפרוצדורה עם פרמטר מסוג אחר מצפה לו.</summary>
    public static string ForTarget(string value, FieldKind source, FieldKind target)
    {
        if (source is not (FieldKind.Date or FieldKind.Month) || target == source) return value;
        var d = (DateTime)ValueParser.Parse(value, source, "", "");
        return target switch
        {
            FieldKind.Integer or FieldKind.Decimal or FieldKind.Text => d.ToString(source == FieldKind.Month ? "yyyyMM" : "yyyyMMdd", CultureInfo.InvariantCulture),
            FieldKind.Date => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => value,
        };
    }

    /// <summary>
    /// השוואה בין שדה לתקופה (יום או חודש). first ו-last הם הערך הראשון והאחרון ששייכים לתקופה. לדוגמה: "עד 12/2026" כולל את כל החודש.
    /// </summary>
    /// <param name="exclusive">true: last הוא כבר הערך שאחרי התקופה, כמו בתאריך עם שעה.</param>
    public static string Condition(string reference, FilterOperator op, string first, string last, bool exclusive) => op switch
    {
        FilterOperator.Equal when !exclusive && first == last => $"{reference} = {first}",
        FilterOperator.NotEqual when !exclusive && first == last => $"{reference} <> {first}",
        FilterOperator.Equal => $"({reference} >= {first} AND {reference} {(exclusive ? "<" : "<=")} {last})",
        FilterOperator.NotEqual => $"({reference} < {first} OR {reference} {(exclusive ? ">=" : ">")} {last})",
        FilterOperator.GreaterOrEqual => $"{reference} >= {first}",
        FilterOperator.Less => $"{reference} < {first}",
        FilterOperator.LessOrEqual => $"{reference} {(exclusive ? "<" : "<=")} {last}",
        FilterOperator.Greater => $"{reference} {(exclusive ? ">=" : ">")} {last}",
        _ => throw new ReportException("סוג הסינון לא מתאים לתאריך."),
    };
}
