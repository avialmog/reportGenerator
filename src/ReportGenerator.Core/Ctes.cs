using System.Text;
using System.Text.RegularExpressions;

namespace ReportGenerator.Core;

/// <summary>שאילתה עם שם (WITH), שהדוח משתמש בה כמו בטבלה. Columns נשמרות מהבדיקה האחרונה, כדי שלא נצטרך לשאול את המסד בכל פעולה.</summary>
public sealed record Cte(string Name, string Sql, IReadOnlyList<CteColumn>? Columns = null);
public sealed record CteColumn(string Name, string SqlType);

public static partial class Ctes
{
    /// <summary>ה"סכמה" של השאילתות האלה ברשימת הטבלאות: CTE.שם</summary>
    public const string Schema = "CTE";
    public const int Max = 20;
    /// <summary>ברירת המחדל של SQL Server היא 100, וזה לא מספיק למשל לרשימה של כל הימים בשנה.</summary>
    private const string Recursion = "\nOPTION (MAXRECURSION 32767)";

    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{M}\p{N}_ ]{0,99}$")] private static partial Regex ValidName();

    /// <summary>מוסיף למבנה את השאילתות של הדוח כטבלאות. שומר על הרשאות הרוחב.</summary>
    public static DatabaseSchema WithCtes(this DatabaseSchema schema, IReadOnlyList<Cte>? ctes)
    {
        if (ctes is not { Count: > 0 }) return schema;
        if (ctes.Count > Max) throw new ReportException($"אפשר להגדיר עד {Max} שאילתות CTE בדוח.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var tables = new List<Table>();
        foreach (var c in ctes)
        {
            if (c?.Name is null || !ValidName().IsMatch(c.Name) || c.Name.EndsWith(' ')) throw new ReportException($"השם של ה-CTE לא תקין: {c?.Name}. מותרים אותיות, ספרות, רווח וקו תחתון, והשם מתחיל באות.");
            if (!names.Add(c.Name)) throw new ReportException($"יש שתי שאילתות CTE בשם {c.Name}.");
            if (schema.Tables.Any(t => t.Id.Equals($"{Schema}.{c.Name}", StringComparison.OrdinalIgnoreCase))) throw new ReportException($"במסד יש כבר טבלה בשם {Schema}.{c.Name}. יש לבחור ל-CTE שם אחר.");
            var columns = (c.Columns ?? []).Where(x => x?.Name is { Length: > 0 } && x.SqlType is not null).DistinctBy(x => x.Name)
                .Select(x => (x, Kind: SqlTypes.KindOf(x.SqlType))).Where(x => x.Kind is not null).Select(x => new Column(x.x.Name, x.x.SqlType.ToLowerInvariant(), x.Kind!.Value, false)).ToList();
            tables.Add(new Table(Schema, c.Name, true, columns) { Cte = c.Sql ?? "" });
        }
        return schema.With(tables);
    }

    /// <summary>השאילתות שהטקסט פונה אליהן, וגם אלה שהן עצמן פונות אליהן, לפי סדר ההגדרה.</summary>
    internal static IReadOnlyList<Table> Used(DatabaseSchema schema, string sql)
    {
        var all = schema.Tables.Where(t => t.Cte is not null).ToList(); var used = new List<Table>(); var texts = new List<string> { sql };
        for (var i = all.Count - 1; i >= 0; i--) if (texts.Any(t => Mentions(t, all[i].Name))) { used.Insert(0, all[i]); texts.Add(all[i].Cte!); }
        return used;
    }

    /// <summary>שם אחרי נקודה הוא שדה, או טבלה עם סכמה, ולכן הוא לא פונה ל-CTE.</summary>
    private static bool Mentions(string sql, string name)
    {
        var before = "";
        foreach (var (token, _) in SqlGuard.Tokens(sql))
        {
            var plain = token.StartsWith("\0[") ? token[2..^1].Replace("]]", "]") : token.StartsWith("\0\"") ? token[2..^1].Replace("\"\"", "\"") : token;
            if (before != "." && plain.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            before = token;
        }
        return false;
    }

    /// <summary>
    /// מוסיף לפני השאילתה את ה-WITH שלה. כל שאילתה עוברת כאן את הבדיקה של SqlGuard, כך שהסוגריים שעוטפים אותה לא נפרצים.
    /// </summary>
    /// <param name="parameters">לכאן נכנסות השורות של קבצים שנטענו. null: השאילתה מיועדת לעריכה.</param>
    internal static ReportQuery Attach(DatabaseSchema schema, ReportQuery query, Dictionary<string, object>? parameters)
    {
        var used = Used(schema, query.Sql); if (used.Count == 0) return query;
        var sent = new Dictionary<string, object>(query.Parameters); var texts = new List<string>();
        var b = new StringBuilder("WITH ");
        foreach (var (i, t) in used.Index())
        {
            var text = Check(t.Name, t.Cte!); texts.Add(text);
            if (parameters is not null) { (text, var files) = FileTypes.Expand(schema, text); foreach (var f in files) sent[f.Parameter] = f.Json(); }
            b.Append(i > 0 ? ",\n" : "").Append($"{SqlBuilder.Quote(t.Name)} AS (\n{text}\n)");
        }
        b.Append('\n').Append(query.Sql); if (used.Any(t => Mentions(t.Cte!, t.Name))) b.Append(Recursion);
        return query with { Sql = b.ToString(), Parameters = sent, Ctes = texts };
    }

    private static string Check(string name, string sql)
    {
        try
        {
            SqlGuard.Check(sql); sql = sql.Trim(); if (sql.EndsWith(';')) sql = sql[..^1].TrimEnd();
            var tokens = SqlGuard.Tokens(sql).ToList();
            if (tokens.FirstOrDefault(t => t.Token == ";") is { Token: not null } extra) throw new ReportException($"שורה {extra.Line}: יש להסיר את ה-; מהשאילתה.");
            if (tokens.First(t => t.Token != "(").Token.Equals("WITH", StringComparison.OrdinalIgnoreCase)) throw new ReportException("כאן כותבים רק את ה-SELECT, בלי WITH. לכל חלק של ה-WITH מוסיפים CTE נפרד, ושאילתה מאוחרת יכולה לפנות לקודמות בשמן.");
            return sql;
        }
        catch (ReportException e) { throw new ReportException($"CTE {name}: {e.Message}"); }
    }

    /// <summary>השאילתה שמראה אילו עמודות ה-CTE מחזיר.</summary>
    public static ReportQuery Probe(DatabaseSchema schema, string name) =>
        Attach(schema, new ReportQuery($"SELECT * FROM {SqlBuilder.Quote(schema.GetTable($"{Schema}.{name}").Name)}", new Dictionary<string, object>(), []), []);
}
