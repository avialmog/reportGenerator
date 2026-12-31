using System.Globalization;
using System.Text.Json;

namespace ReportGenerator.Core;

/// <summary>MonthlyAverage: הסכום חלקי מספר החודשים שיש בהם נתונים.</summary>
public enum CalcFunction { Sum, Count, CountDistinct, Average, Min, Max, MonthlyAverage }

/// <summary>עמודה שנכנסת לחישוב. Minus: מחסרים אותה במקום לחבר.</summary>
public sealed record CalcTerm(string Column, bool Minus = false);

/// <summary>Column בטבלה המסוכמת שווה לשדה Field של הטבלה Table בשורת הדוח.</summary>
public sealed record CalcKey(string Column, string Table, string Field);

/// <summary>
/// גבול של תקופה. Year ו-Month הם ערכים קבועים. כשאחד מהם ריק הוא נלקח מחודש הבסיס, ו-YearOffset ו-MonthOffset מזיזים אותו.
/// למשל (null, 1) הוא ינואר של שנת הבסיס, ו-MonthOffset 1- הוא החודש הקודם.
/// </summary>
public sealed record PeriodBound(int? Year = null, int? Month = null, int YearOffset = 0, int MonthOffset = 0);

/// <summary>
/// התקופה שמסכמים. Column הוא שדה התאריך (תאריך, 202612 או 20261230), או שדה השנה כש-MonthColumn הוא שדה החודש.
/// חודש הבסיס הוא שדה בשורת הדוח, פרמטר, או החודש הנוכחי כששניהם ריקים. BaseValue הוא הערך של הפרמטר בזמן ההרצה.
/// </summary>
public sealed record CalcPeriod(string Column, PeriodBound From, PeriodBound To, string? MonthColumn = null,
    string? BaseTable = null, string? BaseColumn = null, string? BaseMonthColumn = null, string? BaseParameter = null, string? BaseValue = null);

public enum SpreadExtra { None, Sum, Difference, OnlySum, OnlyDifference }

/// <summary>פריסה לכמה עמודות: לפי הערכים של Column, או לפי חודשי התקופה כשהוא ריק. כל עמודה היא שדה בדוח, וה-Pick שלו אומר איזה חלק הוא מציג. Name הוא השם המשותף לכל העמודות.</summary>
public sealed record CalcSpread(string? Column = null, IReadOnlyList<string>? Values = null, SpreadExtra Extra = SpreadExtra.None, string? Name = null);

/// <summary>החלקים של הפריסה שהשדה מציג: ערכים, או מספרי חודשים מתחילת התקופה (מ-0). Minus: החלקים שמחסרים מהם, בעמודת הפרש.</summary>
public sealed record CalcPick(IReadOnlyList<string> Plus, IReadOnlyList<string>? Minus = null);

/// <summary>
/// שדה שמסכם טבלה אחרת לכל שורה בדוח, בלי להכפיל את השורות. למשל: סך התשלומים של הלקוח מתחילת השנה.
/// Values ריק מתאים לספירת שורות בלבד.
/// </summary>
public sealed record CalcTable(string Table, CalcFunction Function, IReadOnlyList<CalcTerm>? Values = null, IReadOnlyList<CalcKey>? Keys = null,
    IReadOnlyList<ReportFilter>? Conditions = null, CalcPeriod? Period = null, CalcSpread? Spread = null, CalcPick? Pick = null)
{
    /// <summary>הטבלאות של שורת הדוח שהשדה צריך. הטבלה המסוכמת עצמה לא מצורפת לדוח.</summary>
    public IEnumerable<string> OuterTables() => (Keys ?? []).Select(k => k.Table).Concat(Period?.BaseColumn is not null && Period.BaseTable is { } t ? [t] : []).Distinct();

    internal bool Uses(string parameter) => Period?.BaseParameter?.Equals(parameter, StringComparison.OrdinalIgnoreCase) == true || (Conditions ?? []).Any(c => c.Parameter?.Equals(parameter, StringComparison.OrdinalIgnoreCase) == true);
}

/// <summary>
/// כותב OUTER APPLY לכל טבלה מסוכמת. שדות עם אותה טבלה, אותם מפתחות, תנאים ותקופה חולקים שאילתה אחת, וכך פריסה ל-12 חודשים קוראת את הטבלה פעם אחת.
/// </summary>
internal sealed class CalcCompiler(DatabaseSchema schema, Func<string, string, string> outer, Dictionary<string, object> parameters, IReadOnlyList<ReportParameter>? editable, DateTime today)
{
    private const int Epoch = 1900 * 12, MaxPicks = 200;
    private sealed record Apply(string Alias, string From, List<string> Columns);
    private readonly Dictionary<string, Apply> _applies = [];
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>מספר חודש רץ: שנה * 12 + חודש - 1. קבוע, או ביטוי SQL.</summary>
    private readonly record struct Index(string? Sql, int Value)
    {
        public Index Plus(int n) => Sql is null ? new(null, Value + n) : n == 0 ? this : new($"({Sql} {(n < 0 ? "-" : "+")} {Math.Abs(n)})", 0);
        public string Year => Sql is null ? $"{Value / 12}" : $"{Sql} / 12";
        public string Month => Sql is null ? $"{Value % 12 + 1}" : $"{Sql} % 12 + 1";
        public string Digits(string day) => Sql is null ? $"{Value / 12:0000}{Value % 12 + 1:00}{day}" : day.Length == 0 ? $"({Sql} / 12 * 100 + {Sql} % 12 + 1)" : $"(({Sql} / 12 * 100 + {Sql} % 12 + 1) * 100 + {int.Parse(day)})";
        public string Date => Sql is null ? $"'{Value / 12:0000}{Value % 12 + 1:00}01'" : $"DATEADD(month, {Sql} - {Epoch}, '19000101')";
    }

    /// <summary>השורות של OUTER APPLY, אחת לכל טבלה מסוכמת.</summary>
    public IReadOnlyList<string> Lines => _applies.Values.Select(a => $"OUTER APPLY (SELECT {string.Join(", ", a.Columns)} {a.From}) AS {a.Alias}").ToList();

    public (string Expression, FieldKind Kind) Add(ReportField field)
    {
        var c = field.Calc!; var table = schema.GetTable(c.Table);
        ReportException Bad(string text) => new($"השדה \"{(string.IsNullOrWhiteSpace(field.Header) ? field.Column : field.Header)}\": {text}");
        Column Inner(string name) => schema.GetColumn(table.Id, name);
        static string Ref(string name) => $"s.{SqlBuilder.Quote(name)}";
        static bool Number(FieldKind k) => k is FieldKind.Integer or FieldKind.Decimal;

        // ---- הערך ----
        var terms = c.Values ?? []; var kinds = terms.Select(t => Inner(t.Column).Kind).ToList(); string? value; FieldKind kind;
        if (terms.Count == 0) { if (c.Function != CalcFunction.Count) throw Bad("יש לבחור שדה לחישוב."); value = null; kind = FieldKind.Integer; }
        else if (terms is [{ Minus: false } only]) { value = Ref(only.Column); kind = kinds[0]; }
        else
        {
            if (!kinds.All(Number)) throw Bad("אפשר לחבר ולחסר רק שדות מספריים.");
            value = "(" + string.Concat(terms.Select((t, i) => $"{(t.Minus ? i == 0 ? "-" : " - " : i == 0 ? "" : " + ")}ISNULL({Ref(t.Column)}, 0)")) + ")";
            kind = kinds.Contains(FieldKind.Decimal) ? FieldKind.Decimal : FieldKind.Integer;
        }
        if (c.Function is CalcFunction.Sum or CalcFunction.Average or CalcFunction.MonthlyAverage && !Number(kind)) throw Bad("סכום וממוצע אפשריים רק לשדה מספרי.");
        if (c.Function is CalcFunction.Min or CalcFunction.Max && kind is FieldKind.Boolean or FieldKind.Other) throw Bad("מינימום ומקסימום לא מתאימים לשדה הזה.");

        // ---- התקופה ----
        // SQL Server לא מאפשר לסכם ביטוי שיש בו גם עמודה פנימית וגם עמודה של שורת הדוח, ולכן חודש הבסיס נכנס קודם לטבלה המסוכמת כעמודה
        var at0 = c.Period is null ? default : Base(c.Period, Bad); var start = at0.Sql is null ? at0 : new Index("s.[#base]", 0);
        var (from, to) = c.Period is { } p ? (Bound(p.From, start, Bad), Bound(p.To, start, Bad)) : default;
        if (c.Period is not null && from.Sql is null && to.Sql is null && from.Value > to.Value) throw Bad("תחילת התקופה מאוחרת מהסוף שלה.");
        if (c.Function == CalcFunction.MonthlyAverage && c.Period is null) throw Bad("לממוצע חודשי צריך לבחור תקופה.");

        // ---- המשותף לכל העמודות של אותה פריסה ----
        var key = JsonSerializer.Serialize(c with { Pick = null, Values = null, Function = default, Spread = c.Spread is null ? null : c.Spread with { Extra = default, Name = null } });
        if (!_applies.TryGetValue(key, out var apply))
        {
            var where = new List<string>();
            foreach (var k in c.Keys ?? [])
            {
                var (mine, other) = (Inner(k.Column).Kind, schema.GetColumn(k.Table, k.Field).Kind);
                if (mine != other && !(Number(mine) && Number(other))) throw Bad($"אי אפשר לקשר את {k.Column} אל {k.Field}, כי הם לא מאותו סוג.");
                where.Add($"{Ref(k.Column)} = {outer(k.Table, k.Field)}");
            }
            foreach (var f in c.Conditions ?? []) where.Add(Condition(f with { Table = table.Id }));
            if (c.Spread is { Column: { } by }) where.Add(Values(by, c.Spread.Values is { Count: > 0 } all ? all : throw Bad("יש לכתוב את הערכים שלפיהם נפרסות העמודות.")));
            if (c.Period is { } period) where.Add(Between(period, from, to));
            apply = new Apply("a" + _applies.Count, (at0.Sql is null ? $"FROM {SqlBuilder.TableName(schema, table.Id, editable is null ? parameters : null)} AS s" : $"FROM (SELECT r.*, {at0.Sql} AS [#base] FROM {SqlBuilder.TableName(schema, table.Id, editable is null ? parameters : null)} AS r) AS s") + (where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where)), []);
            _applies[key] = apply;
        }

        // ---- החלק שהשדה הזה מציג ----
        string? Part(IReadOnlyList<string> pick)
        {
            if (pick.Count is 0 or > MaxPicks) throw Bad("הפריסה לא תקינה.");
            if (c.Spread?.Column is { } by) return Values(by, pick);
            var months = pick.Select(x => int.TryParse(x, NumberStyles.None, Inv, out var n) && n < 1200 ? n : throw Bad("הפריסה לא תקינה.")).ToList();
            var tests = months.Select(n => Between(c.Period ?? throw Bad("לפריסה לחודשים צריך לבחור תקופה."), from.Plus(n), from.Plus(n))).ToList();
            return tests.Count == 1 ? tests[0] : "(" + string.Join(" OR ", tests) + ")";
        }
        string Only(string text, string? test) => test is null ? text : $"CASE WHEN {test} THEN {text} END";
        string Result(string? test) => c.Function switch
        {
            CalcFunction.Count => value is null && test is null ? "COUNT_BIG(*)" : $"COUNT_BIG({Only(value ?? "1", test)})",
            CalcFunction.CountDistinct => $"COUNT_BIG(DISTINCT {Only(value!, test)})",
            CalcFunction.Sum => $"SUM({Only(kind == FieldKind.Integer ? $"CAST({value} AS bigint)" : value!, test)})",
            CalcFunction.Average => $"AVG({Only(kind == FieldKind.Integer ? $"CAST({value} AS decimal(19, 4))" : value!, test)})",
            CalcFunction.MonthlyAverage => $"SUM({Only(value!, test)}) * 1.0 / NULLIF(COUNT(DISTINCT {Only(Month(c.Period!), test)}), 0)",
            CalcFunction.Min => $"MIN({Only(value!, test)})",
            _ => $"MAX({Only(value!, test)})",
        };
        var result = c.Function switch { CalcFunction.Count or CalcFunction.CountDistinct => FieldKind.Integer, CalcFunction.Average or CalcFunction.MonthlyAverage => FieldKind.Decimal, _ => kind };
        string sql;
        if (c.Pick is null) sql = Result(null);
        else if (c.Pick.Minus is not { } minus) sql = Result(Part(c.Pick.Plus));
        else if (!Number(result)) throw Bad("הפרש אפשרי רק בחישוב מספרי.");
        else sql = $"ISNULL({Result(Part(c.Pick.Plus))}, 0) - ISNULL({Result(Part(minus))}, 0)";

        var at = apply.Columns.FindIndex(x => x.StartsWith(sql + " AS [v", StringComparison.Ordinal));
        if (at < 0) { at = apply.Columns.Count; apply.Columns.Add($"{sql} AS [v{at}]"); }
        return ($"{apply.Alias}.[v{at}]", result);

        string Condition(ReportFilter f) => editable is null ? SqlBuilder.Condition(f, Inner(f.Column), Ref(f.Column), parameters)
            : SqlBuilder.EditableCondition(f, Inner(f.Column), Ref(f.Column), editable.FirstOrDefault(x => x.Name.Equals(f.Parameter, StringComparison.OrdinalIgnoreCase)));
        string Values(string column, IReadOnlyList<string> list) => Condition(new ReportFilter(table.Id, column, FilterOperator.Equal, list[0], Values: list.Count > 1 ? list : null));

        string Whole(string name) => Inner(name).Kind == FieldKind.Integer ? Ref(name) : $"TRY_CAST({Ref(name)} AS int)";
        // מספר החודש של שורה בטבלה המסוכמת, לספירה של חודשים שונים
        string Month(CalcPeriod period) => Running(table.Id, period.Column, period.MonthColumn, Ref, Bad);

        string Between(CalcPeriod period, Index low, Index high)
        {
            var one = low == high; var column = Inner(period.Column);
            if (period.MonthColumn is { } month)
            {
                if (column.Kind == FieldKind.Date || Inner(month).Kind == FieldKind.Date) throw Bad("שדה השנה ושדה החודש צריכים להיות מספרים.");
                var (y, m) = (Whole(period.Column), Whole(month));
                return one ? $"({y} = {low.Year} AND {m} = {low.Month})" : $"({y} BETWEEN {low.Year} AND {high.Year} AND {y} * 12 + {m} - 1 BETWEEN {low.Sql ?? $"{low.Value}"} AND {high.Sql ?? $"{high.Value}"})";
            }
            if (column.Kind == FieldKind.Date) return $"({Ref(period.Column)} >= {low.Date} AND {Ref(period.Column)} < {high.Plus(1).Date})";
            if (column.Kind is not (FieldKind.Integer or FieldKind.Decimal or FieldKind.Text)) throw Bad($"השדה {period.Column} לא מתאים לתקופה.");
            var whole = Whole(period.Column);
            return column.NumberDate == NumberDate.YearMonthDay ? $"({whole} BETWEEN {low.Digits("01")} AND {high.Digits("31")})" : one ? $"{whole} = {low.Digits("")}" : $"({whole} BETWEEN {low.Digits("")} AND {high.Digits("")})";
        }
    }

    private Index Base(CalcPeriod p, Func<string, ReportException> bad)
    {
        if (p.BaseColumn is { } column) return new(Running(p.BaseTable ?? throw bad("חסר שדה לחודש הבסיס."), column, p.BaseMonthColumn, name => outer(p.BaseTable, name), bad), 0);
        if (p.BaseParameter is { } name && editable is not null)
        {
            var known = editable.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw bad($"הפרמטר {name} לא מוגדר בדוח.");
            return known.Kind is FieldKind.Date or FieldKind.Month && !known.Multiple ? new($"(YEAR(@{known.Name}) * 12 + MONTH(@{known.Name}) - 1)", 0) : throw bad($"הפרמטר {name} צריך להיות תאריך או חודש.");
        }
        if (editable is not null) return new("(YEAR(GETDATE()) * 12 + MONTH(GETDATE()) - 1)", 0);
        var at = p.BaseParameter is null ? today : p.BaseValue is { } text ? (DateTime)ValueParser.Parse(text, text.Length <= 7 ? FieldKind.Month : FieldKind.Date, "", p.BaseParameter) : throw bad($"צריך ערך לפרמטר {p.BaseParameter}, כי הוא קובע את התקופה.");
        return new(null, at.Year * 12 + at.Month - 1);
    }

    private static Index Bound(PeriodBound b, Index at, Func<string, ReportException> bad)
    {
        if (b.Month is < 1 or > 12 || b.Year is < 1753 or > 9998 || Math.Abs(b.YearOffset) > 200 || Math.Abs(b.MonthOffset) > 2400) throw bad("התקופה לא תקינה.");
        Index result = (b.Year, b.Month) switch
        {
            ({ } y, { } m) => new(null, y * 12 + m - 1),
            ({ } y, null) => (at.Sql is null ? new Index(null, y * 12 + at.Value % 12) : new($"({y * 12} + {at.Sql} % 12)", 0)).Plus(b.MonthOffset),
            (null, { } m) => at.Sql is null ? new(null, (at.Value / 12 + b.YearOffset) * 12 + m - 1) : new Index($"({at.Sql} / 12 * 12)", 0).Plus(b.YearOffset * 12 + m - 1),
            _ => at.Plus(b.YearOffset * 12 + b.MonthOffset),
        };
        return result.Sql is null && result.Value is < 1753 * 12 or >= 9999 * 12 ? throw bad("התקופה לא תקינה.") : result;
    }

    /// <summary>ביטוי SQL למספר החודש הרץ של שדה.</summary>
    private string Running(string table, string column, string? month, Func<string, string> reference, Func<string, ReportException> bad)
    {
        string Whole(string name) => schema.GetColumn(table, name).Kind switch { FieldKind.Integer => reference(name), FieldKind.Decimal or FieldKind.Text => $"TRY_CAST({reference(name)} AS int)", _ => throw bad($"השדה {name} לא מתאים לתקופה.") };
        if (month is not null) return $"({Whole(column)} * 12 + {Whole(month)} - 1)";
        var c = schema.GetColumn(table, column);
        if (c.Kind == FieldKind.Date) return $"(YEAR({reference(column)}) * 12 + MONTH({reference(column)}) - 1)";
        var n = Whole(column);
        return c.NumberDate == NumberDate.YearMonthDay ? $"({n} / 10000 * 12 + {n} / 100 % 100 - 1)" : $"({n} / 100 * 12 + {n} % 100 - 1)";
    }
}

public static class CalcTables
{
    /// <summary>בדיקה של ההגדרה מול המבנה, והשאילתה שתיבנה ממנה. שדות של שורת הדוח מופיעים בשם הטבלה שלהם.</summary>
    public static (FieldKind Kind, string Sql) Check(DatabaseSchema schema, CalcTable calc, IReadOnlyList<ReportParameter>? parameters)
    {
        var compiler = new CalcCompiler(schema, (t, c) => { schema.GetColumn(t, c); return $"{t}.{SqlBuilder.Quote(c)}"; }, new() { ["@limit"] = 0 }, parameters ?? [], DateTime.Today);
        var (_, kind) = compiler.Add(new ReportField("", "שדה חדש", Calc: calc));
        return (kind, compiler.Lines[0]);
    }
}
