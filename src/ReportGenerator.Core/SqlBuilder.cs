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

        var expressions = new List<string>();
        var columns = new List<OutputColumn>();
        foreach (var f in report.Fields)
        {
            var c = schema.GetColumn(f.Table, f.Column);
            var (expression, kind) = Aggregated(f, c, Ref(f.Table, f.Column));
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
            var groups = report.Fields.Where(f => f.Aggregate == Aggregate.None).Select(f => Ref(f.Table, f.Column)).Distinct().ToList();
            if (groups.Count > 0) sql.Append("\nGROUP BY ").AppendJoin(", ", groups);
        }

        // הקבוצות קודמות למיון: שורות של אותה קבוצה חייבות להגיע ברצף
        var sorts = (report.Groups ?? []).Select(g => new ReportSort(g.Field, g.Descending)).Concat(report.Sorts ?? []).DistinctBy(s => s.Field).ToList();
        if (sorts.Any(s => s.Field < 0 || s.Field >= report.Fields.Count)) throw new ReportException("המיון או הקיבוץ מתייחסים לשדה שלא נמצא בדוח.");
        if (sorts.Count > 0) sql.Append("\nORDER BY ").AppendJoin(", ", sorts.Select(s => $"[c{s.Field}]{(s.Descending ? " DESC" : "")}"));

        return new ReportQuery(sql.ToString(), parameters, columns);
    }

    public static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

    private static string TableName(DatabaseSchema schema, string id)
    {
        var t = schema.GetTable(id);
        return $"{Quote(t.Schema)}.{Quote(t.Name)}";
    }

    private static (string, FieldKind) Aggregated(ReportField f, Column c, string reference)
    {
        var number = c.Kind is FieldKind.Integer or FieldKind.Decimal;
        switch (f.Aggregate)
        {
            case Aggregate.None: return (reference, c.Kind);
            case Aggregate.Count: return ($"COUNT_BIG({reference})", FieldKind.Integer);
            case Aggregate.Sum when number: // סכום של int עלול לחרוג מהטווח שלו
                return (c.Kind == FieldKind.Integer ? $"SUM(CAST({reference} AS bigint))" : $"SUM({reference})", c.Kind);
            case Aggregate.Average when number: // ממוצע של int נחתך למספר שלם
                return (c.Kind == FieldKind.Integer ? $"AVG(CAST({reference} AS decimal(19, 4)))" : $"AVG({reference})", FieldKind.Decimal);
            case Aggregate.Min or Aggregate.Max when c.Kind is not (FieldKind.Boolean or FieldKind.Other):
                return ($"{(f.Aggregate == Aggregate.Min ? "MIN" : "MAX")}({reference})", c.Kind);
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
        var op = f.Operator switch
        {
            FilterOperator.Equal => "=", FilterOperator.NotEqual => "<>", FilterOperator.Greater => ">",
            FilterOperator.GreaterOrEqual => ">=", FilterOperator.Less => "<", FilterOperator.LessOrEqual => "<=",
            _ => throw new ReportException("סוג הסינון לא מוכר."),
        };
        return $"{reference} {op} {name}";
    }
}
