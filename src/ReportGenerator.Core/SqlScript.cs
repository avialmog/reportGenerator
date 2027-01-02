using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ReportGenerator.Core;

/// <summary>הדוח הוא סקריפט: כמה פקודות שרצות יחד. ResultSet הוא התוצאה שהדוח מציג, מ-0.</summary>
public sealed record SqlBatch(int ResultSet = 0);

/// <summary>סקריפט של כמה פקודות. מותר מה שמותר בפרוצדורה: קריאה, משתנים וטבלאות זמניות.</summary>
public static partial class SqlScript
{
    public const int MaxLength = 500_000;
    [GeneratedRegex(@"^[ \t]*GO(?:[ \t]+(\d+))?[ \t]*;?[ \t]*(?:--.*)?$", RegexOptions.IgnoreCase)] private static partial Regex Separator();

    /// <summary>
    /// GO מפריד בין חלקים בתוכנות כמו Management Studio, ו-SQL Server עצמו לא מכיר אותו. החלקים רצים כאן יחד, ולכן השורה מוחלפת ב-; בלי לשנות את מספרי השורות.
    /// </summary>
    public static string WithoutGo(string sql)
    {
        if (sql.Length > MaxLength) throw new ReportException($"הסקריפט ארוך מדי. המגבלה היא {MaxLength:N0} תווים.");
        var starts = new HashSet<int>(SqlGuard.Scan(sql).Where(t => t.Text.Equals("GO", StringComparison.OrdinalIgnoreCase)).Select(t => t.Start));
        if (starts.Count == 0) return sql;
        var (b, at) = (new StringBuilder(), 0);
        foreach (var line in sql.Split('\n'))
        {
            var text = line.TrimEnd('\r'); var m = Separator().Match(text);
            // GO בתוך מחרוזת או הערה, או שם של שדה, הוא לא מפריד
            if (m.Success && starts.Contains(at + text.Length - text.TrimStart().Length))
            {
                if (m.Groups[1].Success && m.Groups[1].Value != "1") throw new ReportException($"הרצה חוזרת (GO {m.Groups[1].Value}) לא נתמכת.");
                b.Append(";\n");
            }
            else b.Append(line).Append('\n');
            at += line.Length + 1;
        }
        return b.ToString(0, b.Length - 1);
    }

    /// <summary>בודק שהסקריפט רק קורא נתונים.</summary>
    /// <returns>הטקסט להרצה, הפרמטרים של הדוח שמופיעים בו, והפרוצדורות שהוא מפעיל.</returns>
    public static (string Sql, IReadOnlyList<string> Parameters, IReadOnlyList<(string? Schema, string Name)> Calls) Check(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) throw new ReportException("הסקריפט ריק.");
        sql = WithoutGo(sql);
        var tokens = SqlGuard.Scan(sql).ToList();
        if (tokens.All(t => t.Text == ";")) throw new ReportException("הסקריפט ריק.");
        if (tokens.FirstOrDefault(t => t.Text.Equals("USE", StringComparison.OrdinalIgnoreCase)) is { Text: not null } use) throw new ReportException($"שורה {use.Line}: יש להסיר את USE. את המסד בוחרים בראש המסך.");
        // הבדיקה של הפרוצדורות מחפשת את הגוף אחרי ה-AS הראשון
        var scan = ProcedureGuard.Read("CREATE PROCEDURE x AS\n" + sql);
        if (scan.Reason is { } reason) throw new ReportException("השאילתה לא יכולה לרוץ, כי מהדוח אפשר רק לקרוא נתונים. הסיבה: " + reason + "." + (reason.Contains("טרנזקציה") ? " הסקריפט ממילא רץ כולו בטרנזקציה אחת, ולכן אפשר להסיר את הפקודות האלה." : ""));
        var parameters = Parameters(tokens, out var twice);
        if (twice is not null) throw new ReportException($"המשתנה {twice} מוגדר פעמיים. כל החלקים שבין שורות GO רצים יחד, ולכן צריך להגדיר אותו פעם אחת.");
        return (sql, parameters, scan.Calls);
    }

    private static bool Starts(SqlGuard.Piece t) => ProcedureGuard.Starts.Contains(t.Text) || t.Text == ";";

    /// <summary>השמות שאחרי @ ולא הוגדרו ב-DECLARE, כלומר פרמטרים של הדוח.</summary>
    internal static IReadOnlyList<string> Parameters(IReadOnlyList<SqlGuard.Piece> t, out string? twice)
    {
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var used = new List<string>(); twice = null;
        var (depth, inDeclare, inExec) = (0, false, false);
        for (var i = 0; i < t.Count; i++)
        {
            var text = t[i].Text;
            if (text == "(") depth++; else if (text == ")") depth--;
            else if (Starts(t[i]) && (depth == 0 || !inDeclare)) { inDeclare = text.Equals("DECLARE", StringComparison.OrdinalIgnoreCase); inExec = text.ToUpperInvariant() is "EXEC" or "EXECUTE"; }
            else if (text[0] == '@' && !text.StartsWith("@@"))
            {
                if (inDeclare && depth == 0 && (t[i - 1].Text == "," || t[i - 1].Text.Equals("DECLARE", StringComparison.OrdinalIgnoreCase))) { if (!declared.Add(text)) twice ??= text; }
                // EXEC p @name = 1: זה שם של פרמטר בפרוצדורה, ולא משתנה
                else if (inExec && i + 1 < t.Count && t[i + 1].Text == "=" && t[i - 1].Text.ToUpperInvariant() is not ("EXEC" or "EXECUTE")) { }
                else used.Add(text);
            }
        }
        return used.Where(u => !declared.Contains(u)).Select(u => u[1..]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <param name="Name">הערה של שורה אחת שלפני השאילתה, או null.</param>
public sealed record ScriptQuery(string Sql, string? Name);
/// <param name="Queries">כל SELECT שבקובץ, בלי ההגדרות שלפניו.</param>
/// <param name="Batch">למה אי אפשר להפריד את השאילתות זו מזו. null: אפשר.</param>
public sealed record ScriptFile(string Sql, IReadOnlyList<ScriptQuery> Queries, IReadOnlyList<ReportParameter> Parameters, string? Database, string? Batch);

/// <summary>קורא קובץ ‎.sql: מוצא את השאילתות שבו, ואת המשתנים שהופכים לפרמטרים של הדוח.</summary>
public static class ScriptReader
{
    public static ScriptFile Read(string file)
    {
        var sql = SqlScript.WithoutGo(file.TrimStart('\uFEFF').Replace("\r\n", "\n"));
        var t = SqlGuard.Scan(sql).ToList(); if (t.All(x => x.Text == ";")) throw new ReportException("הקובץ ריק.");
        string Word(int i) => i < t.Count ? t[i].Text.ToUpperInvariant() : "";

        var (queries, parameters, database, why) = (new List<ScriptQuery>(), new List<ReportParameter>(), (string?)null, (string?)null);
        var removed = new List<(int From, int To)>();
        for (var i = 0; i < t.Count;)
        {
            if (t[i].Text == ";") { i++; continue; }
            var (from, word) = (i, Word(i));
            if (word == "USE" && i + 1 < t.Count)
            {
                var name = Unquote(t[i + 1].Text); if (database is not null && !database.Equals(name, StringComparison.OrdinalIgnoreCase)) throw new ReportException("הקובץ עובר בין כמה מסדי נתונים (USE). יש לפצל אותו לקובץ לכל מסד.");
                database = name; removed.Add((t[i].Start, t[i + 1].End)); i += 2; continue;
            }
            if (word == "SET" && i + 1 < t.Count && t[i + 1].Text[0] is not '@')
            {
                // SET NOCOUNT ON וכדומה: לא משפיע על מה שהדוח מציג
                for (i++; i < t.Count && t[i].Text != ";" && !ProcedureGuard.Starts.Contains(t[i].Text); i++) { }
                continue;
            }
            if (word == "DECLARE" && Declared(t, ref i, sql) is { } found) { foreach (var p in found) if (parameters.Any(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))) throw new ReportException($"המשתנה @{p.Name} מוגדר פעמיים."); else parameters.Add(p); removed.Add((t[from].Start, t[i - 1].End)); continue; }
            if (word is "SELECT" or "WITH" or "(" && End(t, i, out var problem) is var end)
            {
                why ??= problem;
                queries.Add(new(sql[t[from].Start..t[end - 1].End], Comment(sql, from == 0 ? 0 : t[from - 1].End, t[from].Start))); i = end; continue;
            }
            why ??= $"יש בו פקודה {word} (שורה {t[i].Line})"; break;
        }
        // רק משתנים ששאילתה כלשהי משתמשת בהם
        if (why is null)
        {
            if (queries.Count == 0) throw new ReportException("לא נמצאה בקובץ שאילתת SELECT.");
            var used = queries.SelectMany(q => SqlGuard.Check(q.Sql)).ToHashSet(StringComparer.OrdinalIgnoreCase); parameters.RemoveAll(p => !used.Contains(p.Name));
            parameters.AddRange(used.Where(u => !parameters.Any(p => p.Name.Equals(u, StringComparison.OrdinalIgnoreCase))).Select(u => new ReportParameter(u)));
            return new(sql, queries, parameters, database, null);
        }
        // סקריפט רץ שלם, וההגדרות נשארות בתוכו. רק USE יורד: המסד נבחר בתוכנה.
        var use = removed.Where(r => sql[r.From..].StartsWith("USE", StringComparison.OrdinalIgnoreCase)).Reverse();
        foreach (var (a, b) in use) sql = sql[..a] + sql[b..];
        sql = sql.Trim().TrimStart(';').TrimStart();
        var (_, names, _) = SqlScript.Check(sql);
        return new(sql, [], names.Select(n => new ReportParameter(n)).ToList(), database, why);
    }

    /// <summary>סוף השאילתה שמתחילה ב-from. SELECT נוסף ברמה העליונה, שלא אחרי UNION, הוא כבר השאילתה הבאה.</summary>
    private static int End(List<SqlGuard.Piece> t, int from, out string? problem)
    {
        var (depth, selected) = (0, false); problem = null; var i = from;
        for (; i < t.Count; i++)
        {
            var w = t[i].Text.ToUpperInvariant();
            if (w == "(") { depth++; continue; }
            if (w == ")") { depth--; continue; }
            if (depth > 0) { if (w == "SELECT") selected |= t[from].Text == "("; continue; }
            if (w == ";") break;
            if (w == "SELECT") { if (selected && t[i - 1].Text.ToUpperInvariant() is not ("UNION" or "ALL" or "INTERSECT" or "EXCEPT")) break; selected = true; if (i + 2 < t.Count && t[i + 1].Text[0] == '@' && t[i + 2].Text == "=") problem ??= $"יש בו SELECT שקובע משתנה (שורה {t[i].Line})"; }
            else if (w == "INTO") problem ??= $"יש בו SELECT INTO (שורה {t[i].Line})";
            else if (i > from && w is "USE" or "DECLARE" or "SET" or "IF" or "WHILE" or "BEGIN" or "INSERT" or "UPDATE" or "DELETE" or "CREATE" or "DROP" or "TRUNCATE" or "EXEC" or "EXECUTE" or "PRINT" or "ALTER" or "RETURN") break;
        }
        return Math.Max(i, from + 1);
    }

    /// <summary>משתנים פשוטים עם ערך קבוע. null: יש כאן משהו אחר, ולכן הסקריפט צריך לרוץ שלם.</summary>
    private static List<ReportParameter>? Declared(List<SqlGuard.Piece> t, ref int at, string sql)
    {
        var (i, list) = (at + 1, new List<ReportParameter>());
        while (true)
        {
            if (i + 1 >= t.Count || t[i].Text[0] != '@') return null;
            var name = t[i++].Text[1..]; if (t[i].Text.Equals("AS", StringComparison.OrdinalIgnoreCase)) i++;
            if (i >= t.Count || SqlTypes.KindOf(Unquote(t[i].Text)) is not { } kind || kind == FieldKind.Other) return null;
            i++; if (i < t.Count && t[i].Text == "(") { while (i < t.Count && t[i].Text != ")") i++; i++; }
            string? value = null;
            if (i < t.Count && t[i].Text == "=")
            {
                i++; if (Literal(t, ref i, sql, out value) is false) return null;
                if (value is not null) try { value = Normal(value, kind); } catch (ReportException) { return null; }
            }
            list.Add(new ReportParameter(name, null, kind, value));
            if (i < t.Count && t[i].Text == ",") { i++; continue; }
            if (i < t.Count && t[i].Text != ";" && !ProcedureGuard.Starts.Contains(t[i].Text)) return null;
            at = i; return list;
        }
    }

    /// <summary>קורא מספר, טקסט או NULL. הערך null כשכתוב NULL.</summary>
    internal static bool Literal(IReadOnlyList<SqlGuard.Piece> t, ref int i, string sql, out string? value)
    {
        value = null; if (i >= t.Count) return false;
        var sign = ""; if (t[i].Text is "-" or "+") { sign = t[i].Text == "-" ? "-" : ""; i++; if (i >= t.Count) return false; }
        var x = t[i];
        if (x.Text.Equals("NULL", StringComparison.OrdinalIgnoreCase) && sign == "") { i++; return true; }
        if (x.Text.Equals("N", StringComparison.OrdinalIgnoreCase) && i + 1 < t.Count && t[i + 1].Text.StartsWith("\0'") && t[i + 1].Start == x.End) { i++; x = t[i]; }
        if (x.Text.StartsWith("\0'") && sign == "") { value = x.Text[2..^1].Replace("''", "'"); i++; return true; }
        if (!char.IsAsciiDigit(x.Text[0]) && x.Text != ".") return false;
        // 12.5 מתפרק לכמה חלקים צמודים
        var end = x.End; i++; while (i < t.Count && t[i].Start == end && (t[i].Text == "." || t[i].Text.All(char.IsAsciiDigit))) end = t[i++].End;
        var number = sign + sql[x.Start..end]; if (!decimal.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)) return false;
        value = number; return true;
    }

    private static string Normal(string value, FieldKind kind) => ValueParser.Parse(value, kind, "", "") switch
    {
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        _ => value,
    };

    internal static string Unquote(string s) => s.StartsWith("\0[") ? s[2..^1].Replace("]]", "]") : s.StartsWith("\0\"") ? s[2..^1].Replace("\"\"", "\"") : s;

    private static string? Comment(string sql, int from, int to)
    {
        var line = sql[from..to].Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("--") || l.StartsWith("/*") && l.EndsWith("*/"));
        var text = line?.Trim('-', '/', '*', '=', ' ', '\t'); return text is { Length: > 0 and <= 100 } ? text : null;
    }
}
