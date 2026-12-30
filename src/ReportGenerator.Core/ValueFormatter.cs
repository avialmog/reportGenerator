using System.Globalization;

namespace ReportGenerator.Core;

/// <summary>הופך ערך לטקסט לתצוגה, לפי מאפייני השדה.</summary>
public static class ValueFormatter
{
    public static bool IsDecimal(FieldKind kind, object value) => value is double or float || (value is decimal d && (kind == FieldKind.Decimal || d % 1 != 0));

    public static string Format(object? v, OutputColumn c)
    {
        var inv = CultureInfo.InvariantCulture;
        if (c.Format.NumberDate is { } nd && Periods.Read(v, nd) is { } period) return period.ToString(c.Format.DateFormat ?? Periods.Pattern(nd), inv);
        switch (v)
        {
            case null: return "";
            case string s: return s;
            case bool b: return b ? "כן" : "לא";
            case DateTime d: return d.ToString(c.Format.DateFormat ?? (d.TimeOfDay == TimeSpan.Zero ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm"), inv);
            case DateTimeOffset o: return o.ToString("dd/MM/yyyy HH:mm zzz", inv);
            case byte or short or int or long or decimal or double or float:
                var isDecimal = IsDecimal(c.Kind, v);
                var pattern = (c.Format.Thousands ?? isDecimal) ? "N" : "F";
                return ((IFormattable)v).ToString(pattern + (c.Format.Decimals ?? (isDecimal ? 2 : 0)), inv);
            default: return Convert.ToString(v, inv) ?? "";
        }
    }
}
