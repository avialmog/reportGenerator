using System.Text.RegularExpressions;
using System.Globalization;
using System.Text;

namespace ReportGenerator.Core;

public sealed record OutputColumn(string Header, FieldKind Kind, FieldFormat Format);
public sealed record ReportQuery(string Sql, IReadOnlyDictionary<string, object> Parameters, IReadOnlyList<OutputColumn> Columns)
{
    /// <summary>הטקסטים של שאילתות ה-CTE שנכנסו לשאילתה. הפרמטרים של הדוח שמופיעים בהם נשלחים בשמם.</summary>
    public IReadOnlyList<string> Ctes { get; init; } = [];
}

/// <summary>
/// בונה SELECT ל-SQL Server. שמות נלקחים רק מהסכמה שנקראה מהמסד ועטופים בסוגריים מרובעים,
/// וערכים של המשתמש עוברים רק כפרמטרים.
/// </summary>
public static class SqlBuilder
{
    public static ReportQuery Build(DatabaseSchema schema, ReportDefinition report, JoinPlan plan, int limit, Dictionary<string, object>? shared = null) => Ctes.Attach(schema, Build(schema, report, plan, limit, shared, null, out _), []);

    /// <param name="editable">הפרמטרים של הדוח, כשהשאילתה מיועדת לעריכה ולכן הערכים נכתבים בתוכה.</param>
    private static ReportQuery Build(DatabaseSchema schema, ReportDefinition report, JoinPlan plan, int limit, Dictionary<string, object>? shared, IReadOnlyList<ReportParameter>? editable, out int applies)
    {
        if (report.Fields.Count == 0) throw new ReportException("יש לבחור לפחות שדה אחד.");
        if (plan.Unlinked.Count > 0)
            throw new ReportException($"אין מפתח שמקשר את {string.Join(", ", plan.Unlinked)} לשאר הטבלאות. יש לבחור שדות קישור או להסיר את השדות.");

        var alias = new Dictionary<string, string> { [plan.Root] = "t0" };
        foreach (var s in plan.Steps) alias[s.Right] = "t" + alias.Count;
        var parameters = shared ?? []; parameters["@limit"] = limit;
        if (plan.Steps.Select(s => s.Right).Append(plan.Root).Concat(report.Fields.Where(f => f.Script is null && f.Calc is not null).Select(f => f.Calc!.Table)).Any(t => schema.GetTable(t).RowFilter is not null)) parameters[RowRule.ValuesParameter] = schema.RowValues ?? "[]";
        string Ref(string table, string column) => $"{alias[table]}.{Quote(column)}";

        var calcs = new CalcCompiler(schema, Ref, parameters, editable, DateTime.Today); var added = new Dictionary<ReportField, (string, FieldKind)>(ReferenceEqualityComparer.Instance);
        (string, FieldKind) Calc(ReportField f) => added.TryGetValue(f, out var known) ? known : added[f] = calcs.Add(f);

        // הביטוי של השדה אחרי הפונקציות שלו. אותו ביטוי בדיוק חייב להופיע גם ב-GROUP BY.
        CompiledFormula? Compiled(ReportField f) => f.Formula is null || f.Calc is not null ? null : Formula.Compile(schema, f.Formula, Ref);
        (string Expression, FieldKind Kind) Value(ReportField f) => f.Calc is not null ? Calc(f) is var (e, k) ? SqlFunctions.Apply(e, k, f) : default : Compiled(f) is { } formula ? SqlFunctions.Apply(formula.Sql, formula.Kind, f) : SqlFunctions.Apply(Ref(f.Table, f.Column), schema.GetColumn(f.Table, f.Column).Kind, f);

        var expressions = new List<string>();
        var columns = new List<OutputColumn>();
        foreach (var f in report.Fields)
        {
            // שדה JavaScript שומר על המקום שלו, והערך מחושב אחרי ההרצה
            if (f.Script is not null) { expressions.Add("NULL"); columns.Add(new OutputColumn(string.IsNullOrWhiteSpace(f.Header) ? f.Column : f.Header.Trim(), FieldKind.Other, f.Format ?? new FieldFormat())); continue; }
            if (f.Aggregate != Aggregate.None && Compiled(f)?.IsAggregate == true) throw new ReportException($"בנוסחה של {f.Column} כבר יש סיכום, ולכן אי אפשר להוסיף לה עוד סיכום.");
            var (expression, kind) = Aggregated(f, Value(f));
            expressions.Add(expression);
            columns.Add(new OutputColumn(string.IsNullOrWhiteSpace(f.Header) ? f.Column : f.Header.Trim(), kind, FormatOf(schema, f)));
        }

        var sql = new StringBuilder("SELECT TOP (@limit)\n    ");
        sql.AppendJoin(",\n    ", expressions.Select((e, i) => $"{e} AS [c{i}]"));
        sql.Append($"\nFROM {TableName(schema, plan.Root, editable is null ? parameters : null)} AS t0");
        foreach (var s in plan.Steps)
        {
            if (s.Type == JoinType.Cross) { sql.Append($"\nCROSS JOIN {TableName(schema, s.Right, editable is null ? parameters : null)} AS {alias[s.Right]}"); continue; }
            sql.Append($"\n{(s.Type == JoinType.Inner ? "INNER" : "LEFT")} JOIN {TableName(schema, s.Right, editable is null ? parameters : null)} AS {alias[s.Right]} ON ");
            sql.AppendJoin(" AND ", s.Columns.Select(p => $"{Ref(s.Left, p.Left)} = {Ref(s.Right, p.Right)}"));
        }

        applies = calcs.Lines.Count; foreach (var line in calcs.Lines) sql.Append('\n').Append(line);

        var where = FilterTree.Build(report, f => Where(schema, f, n => Ref(f.Table, n), (c, r) => Condition(f, c, r, parameters)));
        if (where.Count > 0) sql.Append("\nWHERE ").AppendJoin("\n  AND ", where);

        if (report.Fields.Any(f => f.Script is null && (f.Aggregate != Aggregate.None || Compiled(f)?.IsAggregate == true)))
        {
            var groups = report.Fields.Where(f => f.Script is null && f.Aggregate == Aggregate.None && Compiled(f) is not ({ IsAggregate: true } or { HasFields: false })).Select(f => Value(f).Expression).Distinct().ToList();
            if (groups.Count > 0) sql.Append("\nGROUP BY ").AppendJoin(", ", groups);
        }

        // הקבוצות קודמות למיון: שורות של אותה קבוצה חייבות להגיע ברצף
        var sorts = (report.Groups ?? []).Select(g => new ReportSort(g.Field, g.Descending)).Concat(report.Sorts ?? []).DistinctBy(s => s.Field).ToList();
        if (sorts.Any(s => s.Field < 0 || s.Field >= report.Fields.Count)) throw new ReportException("המיון או הקיבוץ מתייחסים לשדה שלא נמצא בדוח.");
        sorts.RemoveAll(s => report.Fields[s.Field].Script is not null); // ממוין אחרי החישוב
        if (sorts.Count > 0) sql.Append("\nORDER BY ").AppendJoin(", ", sorts.Select(s => $"[c{s.Field}]{(s.Descending ? " DESC" : "")}"));

        return new ReportQuery(sql.ToString(), parameters, columns);
    }

    /// <summary>
    /// אותה שאילתה בצורה שנוח לערוך: כותרות במקום c0, ערכים קבועים כתובים בפנים, ופרמטרים של הדוח בשמם.
    /// פרמטר ריק מגיע כ-NULL ומבטל את התנאי שלו.
    /// </summary>
    public static (string Sql, IReadOnlyList<string> Columns) BuildEditable(DatabaseSchema schema, ReportDefinition report, JoinPlan plan)
    {
        // שדות JavaScript לא חלק מהשאילתה, ולכן המיון והקיבוץ מצביעים מחדש על השדות שנשארו
        var kept = report.Fields.Index().Where(f => f.Item.Script is null).Select(f => f.Index).ToList();
        if (kept.Count < report.Fields.Count) report = report with { Fields = kept.Select(i => report.Fields[i]).ToList(), Totals = null,
            Sorts = (report.Sorts ?? []).Where(s => kept.Contains(s.Field)).Select(s => s with { Field = kept.IndexOf(s.Field) }).ToList(), Groups = (report.Groups ?? []).Where(g => kept.Contains(g.Field)).Select(g => new GroupLevel(kept.IndexOf(g.Field), g.Descending)).ToList() };
        var query = Build(schema, report with { Filters = null }, plan, 0, null, report.Parameters ?? [], out var applies);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = query.Columns.Select(c =>
        {
            var name = c.Header.Length > 120 ? c.Header[..120] : c.Header; // שם ב-SQL Server מוגבל ל-128 תווים
            var unique = name;
            for (var n = 2; !used.Add(unique); n++) unique = $"{name} ({n})";
            return unique;
        }).ToList();

        // הסימנים c0 מופיעים רק במקומות שהבנאי עצמו כתב: אחרי AS בסוף שורה, ובשורת המיון
        var lines = query.Sql.Split('\n').ToList();
        lines[0] = "SELECT";
        for (var i = 0; i < names.Count; i++)
        {
            var suffix = $" AS [c{i}]" + (i < names.Count - 1 ? "," : "");
            lines[i + 1] = lines[i + 1][..^suffix.Length] + $" AS {Quote(names[i])}" + (i < names.Count - 1 ? "," : "");
        }
        var order = lines.FindIndex(l => l.StartsWith("ORDER BY "));
        if (order >= 0) lines[order] = "ORDER BY " + string.Join(", ", lines[order]["ORDER BY ".Length..].Split(", ").Select(p =>
        {
            var end = p.IndexOf(']');
            return Quote(names[int.Parse(p[2..end])]) + p[(end + 1)..];
        }));

        var alias = new Dictionary<string, string> { [plan.Root] = "t0" };
        foreach (var s in plan.Steps) alias[s.Right] = "t" + alias.Count;
        var where = FilterTree.Build(report, f => Where(schema, f, n => $"{alias[f.Table]}.{Quote(n)}", (c, r) => EditableCondition(f, c, r, report.Parameters?.FirstOrDefault(p => p.Name == f.Parameter))));
        if (where.Count > 0) lines.Insert(1 + names.Count + 1 + plan.Steps.Count + applies, "WHERE " + string.Join("\n  AND ", where));
        return (Ctes.Attach(schema, query with { Sql = string.Join("\n", lines) }, null).Sql, names);
    }

    /// <summary>תנאי על שדה אחד, או על שנה וחודש שנמצאים בשני שדות ומושווים יחד כמו המספר 202612.</summary>
    private static string Where(DatabaseSchema schema, ReportFilter f, Func<string, string> reference, Func<Column, string, string> write)
    {
        var c = schema.GetColumn(f.Table, f.Column);
        if (string.IsNullOrWhiteSpace(f.YearColumn)) return write(c, reference(c.Name));
        var y = schema.GetColumn(f.Table, f.YearColumn);
        if (new[] { c, y }.Any(x => x.Kind is not (FieldKind.Integer or FieldKind.Decimal or FieldKind.Text))) throw new ReportException($"סינון לפי שנה וחודש מתאים רק לשדות מספריים, ולא ל-{y.Name} ו-{c.Name}.");
        var (year, month) = (reference(y.Name), reference(c.Name)); var both = $"({year} * 100 + {month})";
        var sql = write(c with { Kind = FieldKind.Integer, SqlType = "int", NumberDate = NumberDate.YearMonth }, both);
        // בשוויון כל שדה מושווה לבד, כדי ש-SQL Server יוכל להשתמש באינדקס
        sql = Regex.Replace(sql, Regex.Escape(both) + @" = (@p\d+|\d+)", m => $"({year} = {m.Groups[1].Value} / 100 AND {month} = {m.Groups[1].Value} % 100)");
        return Regex.Replace(sql, Regex.Escape(both) + @" = \(YEAR\((@\w+)\) \* 100 \+ MONTH\(\1\)\)", m => $"({year} = YEAR({m.Groups[1].Value}) AND {month} = MONTH({m.Groups[1].Value}))");
    }

    internal static string EditableCondition(ReportFilter f, Column c, string reference, ReportParameter? parameter)
    {
        var parameterKind = parameter?.Kind;
        if (f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty) return Condition(f, c, reference, new() { ["@limit"] = 0 });
        if (f.Parameter is null)
        {
            // בונים תנאי רגיל ומציבים את הערכים במקום הפרמטרים, מהאחרון לראשון כדי ש-@p1 לא יתפוס חלק מ-@p10
            var parameters = new Dictionary<string, object> { ["@limit"] = 0 };
            var condition = Condition(f, c, reference, parameters);
            var prefix = reference.Length; // שם השדה עצמו יכול להכיל @p0
            var at = 0; var b = new StringBuilder();
            while (at < condition.Length)
            {
                if (string.CompareOrdinal(condition, at, reference, 0, prefix) == 0) { b.Append(reference); at += prefix; continue; }
                var name = parameters.Keys.OrderByDescending(k => k.Length).FirstOrDefault(k => k != "@limit" && string.CompareOrdinal(condition, at, k, 0, k.Length) == 0);
                if (name is null) b.Append(condition[at++]);
                else { b.Append(Literal(parameters[name])); at += name.Length; }
            }
            return b.ToString();
        }

        var p = "@" + f.Parameter;
        if (parameter?.Multiple == true)
        {
            if (parameterKind is FieldKind.Date or FieldKind.Month || c.Kind == FieldKind.Date || f.Operator is not (FilterOperator.Equal or FilterOperator.NotEqual)) throw new ReportException($"את הסינון לפי {f.Column}, עם כמה תאריכים, אי אפשר להעביר לעריכה ידנית.");
            return $"({p} IS NULL OR {reference} {(f.Operator == FilterOperator.NotEqual ? "NOT " : "")}IN (SELECT value FROM OPENJSON({p})))";
        }
        var month = parameterKind == FieldKind.Month;
        if (c.Kind == FieldKind.Date && month) return $"({p} IS NULL OR {Periods.Condition(reference, f.Operator, p, $"DATEADD(month, 1, {p})", true)})";
        if (parameterKind is FieldKind.Date or FieldKind.Month && c.Kind is FieldKind.Integer or FieldKind.Decimal or FieldKind.Text)
        {
            var monthly = c.NumberDate == NumberDate.YearMonth || (c.NumberDate == NumberDate.None && month);
            string Digits(string day) { var n = monthly ? $"YEAR({p}) * 100 + MONTH({p})" : $"YEAR({p}) * 10000 + MONTH({p}) * 100 + {day}"; return c.Kind == FieldKind.Text ? $"CAST({n} AS varchar(8))" : $"({n})"; }
            return $"({p} IS NULL OR {Periods.Condition(reference, f.Operator, Digits(month ? "1" : $"DAY({p})"), Digits(month ? "31" : $"DAY({p})"), false)})";
        }
        var wholeDay = c.Kind == FieldKind.Date && c.SqlType != "date";
        var nextDay = $"DATEADD(day, 1, {p})";
        var test = f.Operator switch
        {
            FilterOperator.Contains => $"CHARINDEX({p}, {reference}) > 0",
            FilterOperator.StartsWith => $"CHARINDEX({p}, {reference}) = 1",
            FilterOperator.Equal when wholeDay => $"({reference} >= {p} AND {reference} < {nextDay})",
            FilterOperator.NotEqual when wholeDay => $"({reference} < {p} OR {reference} >= {nextDay})",
            FilterOperator.LessOrEqual when wholeDay => $"{reference} < {nextDay}",
            FilterOperator.Greater when wholeDay => $"{reference} >= {nextDay}",
            _ => $"{reference} {Symbol(f.Operator)} {p}",
        };
        return $"({p} IS NULL OR {test})";
    }

    private static string Literal(object v) => v switch
    {
        string s => "N'" + s.Replace("'", "''") + "'",
        bool b => b ? "1" : "0",
        DateTime d => $"'{d:yyyy-MM-ddTHH:mm:ss}'",
        IFormattable f when v is long or decimal => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        IFormattable f => $"'{f.ToString(null, System.Globalization.CultureInfo.InvariantCulture)}'",
        _ => throw new ReportException("סוג הערך לא נתמך."),
    };

    /// <summary>שדה מספרי שמייצג תאריך מוצג כתאריך, אלא אם הופעלה עליו פונקציה שמשנה את משמעותו.</summary>
    private static FieldFormat FormatOf(DatabaseSchema schema, ReportField f)
    {
        var format = f.Format ?? new FieldFormat();
        if (f.Formula is not null || f.Calc is not null || f.Aggregate is Aggregate.Count or Aggregate.Sum or Aggregate.Average || f.Functions is { Count: > 0 }) return format with { NumberDate = null };
        return format.NumberDate is null ? format with { NumberDate = schema.GetColumn(f.Table, f.Column).NumberDate } : format;
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// תנאי שבו הערך הוא תאריך או חודש, והשדה הוא תאריך, מספר (202612, או 20261230) או טקסט של ספרות. מחזיר null אם זה לא המצב.
    /// </summary>
    /// <param name="write">הופך ערך לפרמטר או לטקסט בשאילתה.</param>
    private static string? PeriodCondition(ReportFilter f, Column c, string reference, Func<object, string> write)
    {
        var stored = c.NumberDate;
        if (f.ValueKind is not (FieldKind.Date or FieldKind.Month) and not null) return null;
        var number = c.Kind is FieldKind.Integer or FieldKind.Decimal or FieldKind.Text;
        var kind = f.ValueKind ?? (stored == NumberDate.YearMonth ? FieldKind.Month : FieldKind.Date);
        if (number ? f.ValueKind is null : c.Kind != FieldKind.Date || kind != FieldKind.Month) return null;

        var value = ((DateTime)ValueParser.Parse(f.Value!, kind, "", f.Column)).Date;
        var end = kind == FieldKind.Month ? value.AddMonths(1).AddDays(-1) : value;
        if (!number)
        {
            var from = write(value);
            return f.Operator is FilterOperator.GreaterOrEqual or FilterOperator.Less ? Periods.Condition(reference, f.Operator, from, from, true) : Periods.Condition(reference, f.Operator, from, write(end.AddDays(1)), true);
        }
        if (stored == NumberDate.None) stored = kind == FieldKind.Month ? NumberDate.YearMonth : NumberDate.YearMonthDay;
        object Digits(DateTime d) { var t = d.ToString(stored == NumberDate.YearMonth ? "yyyyMM" : "yyyyMMdd", Inv); return c.Kind == FieldKind.Text ? t : long.Parse(t, Inv); }
        var (low, high) = (Digits(value), Digits(end));
        if (low.Equals(high)) { var one = write(low); return Periods.Condition(reference, f.Operator, one, one, false); }
        return f.Operator switch
        {
            FilterOperator.GreaterOrEqual or FilterOperator.Less => Periods.Condition(reference, f.Operator, write(low), "", false),
            FilterOperator.LessOrEqual or FilterOperator.Greater => Periods.Condition(reference, f.Operator, "", write(high), false),
            _ => Periods.Condition(reference, f.Operator, write(low), write(high), false),
        };
    }

    /// <summary>הדוח כחלק משאילתה גדולה יותר, בלי מגבלת שורות ובלי מיון. הפרמטרים נוספים ל-shared, וכך לכל חלק יש שמות משלו.</summary>
    public static ReportQuery BuildPart(DatabaseSchema schema, ReportDefinition report, JoinPlan plan, Dictionary<string, object> shared)
    {
        var query = Build(schema, report with { Sorts = null, Groups = null }, plan, 0, shared, null, out _);
        return query with { Sql = "SELECT" + query.Sql["SELECT TOP (@limit)".Length..] };
    }

    /// <summary>סופר כמה שורות הדוח יחזיר, בלי להביא אותן.</summary>
    public static ReportQuery BuildCount(DatabaseSchema schema, ReportDefinition report, JoinPlan plan)
    {
        var query = BuildPart(schema, report, plan, []);
        return Ctes.Attach(schema, new ReportQuery($"SELECT COUNT_BIG(*) AS [c0]\nFROM (\n{query.Sql}\n) AS q", query.Parameters.Where(p => p.Key != "@limit").ToDictionary(p => p.Key, p => p.Value),
            [new OutputColumn("count", FieldKind.Integer, new FieldFormat())]), []);
    }

    public static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

    /// <param name="parameters">לכאן נכנסות השורות של קובץ שנטען. null: השאילתה מיועדת לעריכה, והקובץ מופיע בה בשמו.</param>
    internal static string TableName(DatabaseSchema schema, string id, Dictionary<string, object>? parameters)
    {
        var t = schema.GetTable(id);
        if (t.Cte is not null) return Quote(t.Name);
        if (t.File is { } file && parameters is not null) { parameters[file.Parameter] = file.Json(); return file.Source; }
        var name = $"{Quote(t.Schema)}.{Quote(t.Name)}";
        // הסינון נמצא בתוך מקור הטבלה, ולכן שורה אסורה לא משפיעה גם על צירופים ועל סיכומים
        return t.RowFilter is null ? name : $"(SELECT r0.* FROM {name} AS r0 WHERE {t.RowFilter})";
    }

    private static (string, FieldKind) Aggregated(ReportField f, (string Expression, FieldKind Kind) value)
    {
        var (reference, source) = value;
        var number = source is FieldKind.Integer or FieldKind.Decimal;
        switch (f.Aggregate)
        {
            case Aggregate.None: return (reference, source);
            case Aggregate.Count: return ($"COUNT_BIG({reference})", FieldKind.Integer);
            case Aggregate.Sum when number: // סכום של int עלול לחרוג מהטווח שלו
                return (source == FieldKind.Integer ? $"SUM(CAST({reference} AS bigint))" : $"SUM({reference})", source);
            case Aggregate.Average when number: // ממוצע של int נחתך למספר שלם
                return (source == FieldKind.Integer ? $"AVG(CAST({reference} AS decimal(19, 4)))" : $"AVG({reference})", FieldKind.Decimal);
            case Aggregate.Min or Aggregate.Max when source is not (FieldKind.Boolean or FieldKind.Other):
                return ($"{(f.Aggregate == Aggregate.Min ? "MIN" : "MAX")}({reference})", source);
            default: throw new ReportException($"הסיכום שנבחר לא מתאים לשדה {f.Column}.");
        }
    }

    internal static string Condition(ReportFilter f, Column c, string reference, Dictionary<string, object> parameters)
    {
        if (f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty)
        {
            var empty = f.Operator == FilterOperator.IsEmpty;
            return c.Kind == FieldKind.Text
                ? empty ? $"({reference} IS NULL OR {reference} = '')" : $"({reference} IS NOT NULL AND {reference} <> '')"
                : $"{reference} IS {(empty ? "" : "NOT ")}NULL";
        }
        if (string.IsNullOrEmpty(f.Value)) throw new ReportException($"חסר ערך בסינון לפי {f.Column}.");

        if (f.Values is { Count: > 0 } many)
        {
            if (f.Operator is not (FilterOperator.Equal or FilterOperator.NotEqual)) throw new ReportException($"בסינון לפי {f.Column}, פרמטר עם כמה ערכים מתאים רק ל\"שווה\" או ל\"שונה\".");
            var not = f.Operator == FilterOperator.NotEqual;
            // בתאריכים ובחודשים כל ערך הוא תקופה, ולכן התנאי נכתב לכל ערך בנפרד
            if (c.Kind == FieldKind.Date || f.ValueKind is not null) return "(" + string.Join(not ? " AND " : " OR ", many.Select(v => Condition(f with { Value = v, Values = null }, c, reference, parameters))) + ")";
            var names = many.Select(v => { var n = "@p" + (parameters.Count - 1); parameters[n] = ValueParser.Parse(v, c.Kind, c.SqlType, f.Column); return n; }).ToList();
            return $"{reference} {(not ? "NOT " : "")}IN ({string.Join(", ", names)})";
        }

        string Next(object v) { var n = "@p" + parameters.Keys.Count(k => k != "@limit"); parameters[n] = v; return n; }
        if (PeriodCondition(f, c, reference, Next) is { } period) return period;

        var name = "@p" + (parameters.Count - 1);
        if (f.Operator is FilterOperator.Contains or FilterOperator.StartsWith)
        {
            if (c.Kind != FieldKind.Text) throw new ReportException($"סינון לפי חלק מטקסט לא מתאים לשדה {f.Column}.");
            var text = f.Value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
            parameters[name] = (f.Operator == FilterOperator.Contains ? "%" : "") + text + "%";
            return $"{reference} LIKE {name} ESCAPE '\\'";
        }

        var value = ValueParser.Parse(f.Value, c.Kind, c.SqlType, f.Column);
        // בתאריך עם שעה, "שווה ל-5 במאי" פירושו כל אותו היום
        if (value is DateTime { TimeOfDay.Ticks: 0 } day && c.SqlType != "date")
        {
            object Param(DateTime d) => parameters["@p" + (parameters.Count - 1)] = d;
            switch (f.Operator)
            {
                case FilterOperator.Equal or FilterOperator.NotEqual:
                    Param(day); var end = "@p" + (parameters.Count - 1); Param(day.AddDays(1));
                    return f.Operator == FilterOperator.Equal ? $"({reference} >= {name} AND {reference} < {end})" : $"({reference} < {name} OR {reference} >= {end})";
                case FilterOperator.LessOrEqual: Param(day.AddDays(1)); return $"{reference} < {name}";
                case FilterOperator.Greater: Param(day.AddDays(1)); return $"{reference} >= {name}";
            }
        }
        parameters[name] = value;
        return $"{reference} {Symbol(f.Operator)} {name}";
    }

    private static string Symbol(FilterOperator o) => o switch
    {
        FilterOperator.Equal => "=", FilterOperator.NotEqual => "<>", FilterOperator.Greater => ">",
        FilterOperator.GreaterOrEqual => ">=", FilterOperator.Less => "<", FilterOperator.LessOrEqual => "<=",
        _ => throw new ReportException("סוג הסינון לא מוכר."),
    };
}
