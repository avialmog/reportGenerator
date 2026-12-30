using System.Globalization;

namespace ReportGenerator.Core;

public enum FunctionArgument { None, Number, Value }

/// <summary>Result ריק: סוג הנתונים לא משתנה.</summary>
public sealed record SqlFunction(string Name, string Label, IReadOnlyList<FieldKind> Accepts, FieldKind? Result, FunctionArgument Argument, string? ArgumentLabel);

/// <summary>פונקציות שאפשר להפעיל על שדה. רק פונקציות מהרשימה הזו נכנסות לשאילתה.</summary>
public static class SqlFunctions
{
    private static readonly FieldKind[] Text = [FieldKind.Text], Numbers = [FieldKind.Integer, FieldKind.Decimal], Fraction = [FieldKind.Decimal], Dates = [FieldKind.Date];
    private static readonly Dictionary<string, (SqlFunction Info, Func<string, string, string> Write)> Known = [];

    static SqlFunctions()
    {
        void Add(string name, string label, FieldKind[] accepts, FieldKind? result, Func<string, string, string> write, FunctionArgument argument = FunctionArgument.None, string? argumentLabel = null) =>
            Known.Add(name, (new SqlFunction(name, label, accepts, result, argument, argumentLabel), write));

        Add("upper", "אותיות גדולות (UPPER)", Text, null, (x, _) => $"UPPER({x})");
        Add("lower", "אותיות קטנות (LOWER)", Text, null, (x, _) => $"LOWER({x})");
        Add("trim", "הסרת רווחים מהקצוות (TRIM)", Text, null, (x, _) => $"LTRIM(RTRIM({x}))");
        Add("left", "תווים מההתחלה (LEFT)", Text, null, (x, a) => $"LEFT({x}, {a})", FunctionArgument.Number, "מספר התווים");
        Add("right", "תווים מהסוף (RIGHT)", Text, null, (x, a) => $"RIGHT({x}, {a})", FunctionArgument.Number, "מספר התווים");
        Add("length", "אורך הטקסט (LEN)", Text, FieldKind.Integer, (x, _) => $"LEN({x})");
        Add("round", "עיגול (ROUND)", Fraction, null, (x, a) => $"ROUND({x}, {a})", FunctionArgument.Number, "ספרות אחרי הנקודה");
        Add("floor", "עיגול למטה (FLOOR)", Fraction, FieldKind.Integer, (x, _) => $"CAST(FLOOR({x}) AS bigint)");
        Add("ceiling", "עיגול למעלה (CEILING)", Fraction, FieldKind.Integer, (x, _) => $"CAST(CEILING({x}) AS bigint)");
        Add("abs", "ערך מוחלט (ABS)", Numbers, null, (x, _) => $"ABS({x})");
        Add("year", "שנה (YEAR)", Dates, FieldKind.Integer, (x, _) => $"YEAR({x})");
        Add("quarter", "רבעון (QUARTER)", Dates, FieldKind.Integer, (x, _) => $"DATEPART(quarter, {x})");
        Add("month", "חודש (MONTH)", Dates, FieldKind.Integer, (x, _) => $"MONTH({x})");
        Add("day", "יום בחודש (DAY)", Dates, FieldKind.Integer, (x, _) => $"DAY({x})");
        // 7 בינואר 1753 היה יום ראשון. החישוב לא תלוי בהגדרת השפה של השרת.
        Add("weekday", "יום בשבוע", Dates, FieldKind.Text, (x, _) => $"CHOOSE(DATEDIFF(day, '17530107', {x}) % 7 + 1, N'ראשון', N'שני', N'שלישי', N'רביעי', N'חמישי', N'שישי', N'שבת')");
        Add("date", "תאריך בלי שעה (CAST)", Dates, null, (x, _) => $"CAST({x} AS date)");
        Add("monthStart", "תחילת החודש", Dates, null, (x, _) => $"DATEFROMPARTS(YEAR({x}), MONTH({x}), 1)");
        Add("monthEnd", "סוף החודש (EOMONTH)", Dates, null, (x, _) => $"EOMONTH({x})");
        Add("age", "ימים שעברו עד היום (DATEDIFF)", Dates, FieldKind.Integer, (x, _) => $"DATEDIFF(day, {x}, GETDATE())");
        Add("ifEmpty", "ערך חלופי לשדה ריק (COALESCE)", [FieldKind.Text, FieldKind.Integer, FieldKind.Decimal], null, (x, a) => a[0] == 'N' ? $"COALESCE(NULLIF({x}, N''), {a})" : $"COALESCE({x}, {a})", FunctionArgument.Value, "הערך שיוצג");
        All = Known.Values.Select(k => k.Info).ToList();
    }

    public static IReadOnlyList<SqlFunction> All { get; }

    public static (string Expression, FieldKind Kind) Apply(string expression, FieldKind kind, ReportField field)
    {
        var functions = field.Functions ?? [];
        if (functions.Count > 10) throw new ReportException($"יש יותר מדי פונקציות על השדה {field.Column}.");
        foreach (var f in functions)
        {
            if (!Known.TryGetValue(f.Name, out var known)) throw new ReportException($"הפונקציה {f.Name} לא מוכרת.");
            var (info, write) = known;
            if (!info.Accepts.Contains(kind)) throw new ReportException($"הפונקציה {info.Label} לא מתאימה לסוג הנתונים של {field.Column}.");
            expression = write(expression, Argument(info, f.Argument, kind, field.Column));
            kind = info.Result ?? kind;
        }
        return (expression, kind);
    }

    /// <summary>הערך נכתב בתוך השאילתה ולא כפרמטר, כי אותו ביטוי צריך להופיע גם ב-GROUP BY. מספר נבדק, וטקסט נכתב כמחרוזת סגורה.</summary>
    private static string Argument(SqlFunction f, string? value, FieldKind kind, string column)
    {
        switch (f.Argument)
        {
            case FunctionArgument.None: return "";
            case FunctionArgument.Number:
                return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 4000 ? n.ToString(CultureInfo.InvariantCulture)
                    : throw new ReportException($"{f.ArgumentLabel} בשדה {column} צריך להיות מספר שלם, 0 או יותר.");
            default:
                if (string.IsNullOrEmpty(value)) throw new ReportException($"חסר ערך חלופי לשדה {column}.");
                if (kind != FieldKind.Text) return ((IFormattable)ValueParser.Parse(value, kind, "", column)).ToString(null, CultureInfo.InvariantCulture);
                if (value.Length > 200 || value.Any(char.IsControl)) throw new ReportException($"הערך החלופי של {column} ארוך מדי או מכיל ירידת שורה.");
                return "N'" + value.Replace("'", "''") + "'";
        }
    }
}
