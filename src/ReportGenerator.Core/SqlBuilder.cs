using System.Text;

namespace ReportGenerator.Core;

public sealed record OutputColumn(string Header, FieldKind Kind, FieldFormat Format);
public sealed record ReportQuery(string Sql, IReadOnlyDictionary<string, object> Parameters, IReadOnlyList<OutputColumn> Columns);

/// <summary>
/// בונה SELECT ל-SQL Server. שמות נלקחים רק מהסכמה שנקראה מהמסד ועטופים בסוגריים מרובעים,
/// וערכים של המשתמש עוברים רק כפרמטרים.
/// </summary>
public static class SqlBuilder
{
    public static ReportQuery Build(DatabaseSchema schema, ReportDefinition report, JoinPlan plan, int limit)
    {
        if (report.Fields.Count == 0) throw new ReportException("יש לבחור לפחות שדה אחד.");
        if (plan.Unlinked.Count > 0)
            throw new ReportException($"אין מפתח שמקשר את {string.Join(", ", plan.Unlinked)} לשאר הטבלאות. יש לבחור שדות קישור או להסיר את השדות.");

        var alias = new Dictionary<string, string> { [plan.Root] = "t0" };
        foreach (var s in plan.Steps) alias[s.Right] = "t" + alias.Count;
        var parameters = new Dictionary<string, object> { ["@limit"] = limit };
        string Ref(string table, string column) => $"{alias[table]}.{Quote(column)}";

        // הביטוי של השדה אחרי הפונקציות שלו. אותו ביטוי בדיוק חייב להופיע גם ב-GROUP BY.
        (string Expression, FieldKind Kind) Value(ReportField f) => SqlFunctions.Apply(Ref(f.Table, f.Column), schema.GetColumn(f.Table, f.Column).Kind, f);

        var expressions = new List<string>();
        var columns = new List<OutputColumn>();
        foreach (var f in report.Fields)
        {
            var (expression, kind) = Aggregated(f, Value(f));
            expressions.Add(expression);
            columns.Add(new OutputColumn(string.IsNullOrWhiteSpace(f.Header) ? f.Column : f.Header.Trim(), kind, f.Format ?? new FieldFormat()));
        }

        var sql = new StringBuilder("SELECT TOP (@limit)\n    ");
        sql.AppendJoin(",\n    ", expressions.Select((e, i) => $"{e} AS [c{i}]"));
        sql.Append($"\nFROM {TableName(schema, plan.Root)} AS t0");
        foreach (var s in plan.Steps)
        {
            sql.Append($"\n{(s.Type == JoinType.Inner ? "INNER" : "LEFT")} JOIN {TableName(schema, s.Right)} AS {alias[s.Right]} ON ");
            sql.AppendJoin(" AND ", s.Columns.Select(p => $"{Ref(s.Left, p.Left)} = {Ref(s.Right, p.Right)}"));
        }

        var where = (report.Filters ?? []).Select(f => Condition(f, schema.GetColumn(f.Table, f.Column), Ref(f.Table, f.Column), parameters)).ToList();
        if (where.Count > 0) sql.Append("\nWHERE ").AppendJoin("\n  AND ", where);

        if (report.Fields.Any(f => f.Aggregate != Aggregate.None))
        {
            var groups = report.Fields.Where(f => f.Aggregate == Aggregate.None).Select(f => Value(f).Expression).Distinct().ToList();
            if (groups.Count > 0) sql.Append("\nGROUP BY ").AppendJoin(", ", groups);
        }

        // הקבוצות קודמות למיון: שורות של אותה קבוצה חייבות להגיע ברצף
        var sorts = (report.Groups ?? []).Select(g => new ReportSort(g.Field, g.Descending)).Concat(report.Sorts ?? []).DistinctBy(s => s.Field).ToList();
        if (sorts.Any(s => s.Field < 0 || s.Field >= report.Fields.Count)) throw new ReportException("המיון או הקיבוץ מתייחסים לשדה שלא נמצא בדוח.");
        if (sorts.Count > 0) sql.Append("\nORDER BY ").AppendJoin(", ", sorts.Select(s => $"[c{s.Field}]{(s.Descending ? " DESC" : "")}"));

        return new ReportQuery(sql.ToString(), parameters, columns);
    }

    /// <summary>
    /// אותה שאילתה בצורה שנוח לערוך: כותרות במקום c0, ערכים קבועים כתובים בפנים, ופרמטרים של הדוח בשמם.
    /// פרמטר ריק מגיע כ-NULL ומבטל את התנאי שלו.
    /// </summary>
    public static (string Sql, IReadOnlyList<string> Columns) BuildEditable(DatabaseSchema schema, ReportDefinition report, JoinPlan plan)
    {
        var query = Build(schema, report with { Filters = null }, plan, 0);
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
        var where = (report.Filters ?? []).Select(f => EditableCondition(f, schema.GetColumn(f.Table, f.Column), $"{alias[f.Table]}.{Quote(f.Column)}")).ToList();
        if (where.Count > 0) lines.Insert(1 + names.Count + 1 + plan.Steps.Count, "WHERE " + string.Join("\n  AND ", where));
        return (string.Join("\n", lines), names);
    }

    private static string EditableCondition(ReportFilter f, Column c, string reference)
    {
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
                var name = parameters.Keys.FirstOrDefault(k => k != "@limit" && string.CompareOrdinal(condition, at, k, 0, k.Length) == 0);
                if (name is null) b.Append(condition[at++]);
                else { b.Append(Literal(parameters[name])); at += name.Length; }
            }
            return b.ToString();
        }

        var p = "@" + f.Parameter;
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

    public static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

    private static string TableName(DatabaseSchema schema, string id)
    {
        var t = schema.GetTable(id);
        return $"{Quote(t.Schema)}.{Quote(t.Name)}";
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

    private static string Condition(ReportFilter f, Column c, string reference, Dictionary<string, object> parameters)
    {
        if (f.Operator is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty)
        {
            var empty = f.Operator == FilterOperator.IsEmpty;
            return c.Kind == FieldKind.Text
                ? empty ? $"({reference} IS NULL OR {reference} = '')" : $"({reference} IS NOT NULL AND {reference} <> '')"
                : $"{reference} IS {(empty ? "" : "NOT ")}NULL";
        }
        if (string.IsNullOrEmpty(f.Value)) throw new ReportException($"חסר ערך בסינון לפי {f.Column}.");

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
