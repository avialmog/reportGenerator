namespace ReportGenerator.Core;

/// <summary>
/// קובע לפי הקוד של פרוצדורה אם היא רק קוראת נתונים. טבלאות זמניות ומשתני טבלה מותרים.
/// מה שאי אפשר לבדוק, למשל SQL דינמי או קוד מוצפן, נחשב למשנה נתונים. ההרצה עצמה נעשית גם בטרנזקציה שתמיד מתבטלת.
/// </summary>
public static class ProcedureGuard
{
    /// <summary>Reason הוא null אם הקוד עצמו רק קורא. Calls הן הפרוצדורות שהוא מפעיל, וצריך לבדוק גם אותן.</summary>
    public sealed record Scan(string? Reason, IReadOnlyList<(string? Schema, string Name)> Calls);

    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "GRANT", "REVOKE", "DENY", "BACKUP", "RESTORE", "SHUTDOWN", "RECONFIGURE", "DBCC", "KILL", "BULK", "OPENROWSET", "OPENQUERY", "OPENDATASOURCE",
        "WRITETEXT", "UPDATETEXT", "SETUSER", "REVERT", "RECEIVE", "CHECKPOINT", "USE",
    };
    internal static readonly HashSet<string> Starts = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "SET", "DECLARE", "IF", "WHILE", "BEGIN", "END", "RETURN", "PRINT", "RAISERROR", "THROW", "EXEC", "EXECUTE", "CREATE", "ALTER", "DROP",
        "TRUNCATE", "OPEN", "FETCH", "CLOSE", "DEALLOCATE", "WITH", "WAITFOR", "GOTO", "BREAK", "CONTINUE", "ELSE",
    };

    /// <param name="definition">מחזיר את הקוד של פרוצדורה לפי סכמה ושם. exists הוא false אם אין כזאת.</param>
    /// <returns>הסיבה שהפרוצדורה חסומה, או null אם מותר להריץ אותה.</returns>
    public static async Task<string?> CheckAsync(string schema, string name, Func<string, string, Task<(bool Exists, string? Text)>> definition)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return await Visit(schema, name);

        async Task<string?> Visit(string schema, string name)
        {
            if (!seen.Add(schema + "." + name)) return null;
            var (exists, text) = await definition(schema, name);
            if (!exists) return $"היא מפעילה את {name}, שלא נמצאה בין הפרוצדורות של המסד";
            if (string.IsNullOrWhiteSpace(text)) return "אי אפשר לקרוא את הקוד שלה: היא מוצפנת, או שלחשבון אין הרשאת VIEW DEFINITION";
            var scan = Read(text);
            if (scan.Reason is not null) return scan.Reason;
            foreach (var (s, n) in scan.Calls)
            {
                // בלי סכמה, SQL Server מחפש קודם בסכמה של הפרוצדורה ואחר כך ב-dbo
                var target = s ?? ((await definition(schema, n)).Exists ? schema : "dbo");
                if (await Visit(target, n) is { } reason) return reason.StartsWith("היא מפעילה") ? reason : $"היא מפעילה את {target}.{n}, ו{reason}";
            }
            return null;
        }
    }

    public static Scan Read(string definition)
    {
        List<(string Text, bool Quoted)> t;
        try { t = SqlGuard.Tokens(definition).Select(x => x.Token[0] == '\0' ? (Unquote(x.Token[1..]), true) : (x.Token, false)).ToList(); }
        catch (ReportException) { return new("אי אפשר לנתח את הקוד שלה", []); }
        var calls = new List<(string?, string)>();
        bool Is(int i, params string[] words) => i >= 0 && i < t.Count && !t[i].Quoted && words.Contains(t[i].Text, StringComparer.OrdinalIgnoreCase);
        string At(int i) => i >= 0 && i < t.Count ? t[i].Text : "";
        // טבלה זמנית של ההרצה הזאת, או משתנה טבלה. טבלה זמנית גלובלית (##) משותפת לאחרים.
        bool Temporary(int i) => At(i) is { Length: > 1 } n && (n[0] == '#' && n[1] != '#' || n[0] == '@') && At(i + 1) != ".";

        var start = t.FindIndex(x => !x.Quoted && x.Text.ToUpperInvariant() is "PROC" or "PROCEDURE") + 1;
        if (start == 0) return new("אי אפשר לנתח את הקוד שלה", []);
        // הגוף מתחיל ב-AS הראשון שלא שייך לפרמטר (‎@x AS int) או ל-EXECUTE AS
        var body = start;
        while (body < t.Count && !(Is(body, "AS") && !At(body - 1).StartsWith('@') && !Is(body - 1, "EXECUTE", "EXEC"))) body++;
        if (body == t.Count || t[body + 1 < t.Count ? body + 1 : body] is var first && !(first is { Quoted: false } && (Starts.Contains(first.Text) || first.Text is ";" or "("))) return new("אי אפשר לנתח את הקוד שלה", []);

        for (var i = body + 1; i < t.Count; i++)
        {
            if (t[i].Quoted) continue;
            var word = t[i].Text.ToUpperInvariant();
            if (Never.Contains(word)) return new($"יש בה פקודה שלא מותרת בדוח ({word})", calls);
            switch (word)
            {
                case "COMMIT" or "ROLLBACK" or "SAVE" or "TRAN":
                case "TRANSACTION" when !(Is(i - 1, "SET") && Is(i + 1, "ISOLATION")):
                    return new("היא מנהלת טרנזקציה בעצמה", calls);
                case "INTO" when !Temporary(i + 1): return Writes("INTO", i + 1);
                // THEN לפני הפקודה קיים רק בתוך MERGE, והטבלה שלו כבר נבדקה
                case "INSERT" or "UPDATE" or "DELETE" when Is(i - 1, "THEN"): break;
                case "INSERT":
                    if (!Temporary(Target(i + 1, "INTO"))) return Writes(word, Target(i + 1, "INTO"));
                    break;
                case "MERGE" when !Is(i + 1, "JOIN", "UNION"):
                    if (!Temporary(Target(i + 1, "INTO"))) return Writes(word, Target(i + 1, "INTO"));
                    break;
                case "UPDATE" when !Is(i - 1, "FOR"):
                case "DELETE":
                    var target = Target(i + 1, "FROM");
                    if (!Temporary(target) && !AliasOfTemporary(target)) return Writes(word, target);
                    break;
                case "TRUNCATE":
                    if (!Temporary(i + 2)) return Writes(word, i + 2);
                    break;
                case "ALTER":
                    if (!Is(i + 1, "TABLE") || !Temporary(i + 2)) return Writes(word, i + 2);
                    break;
                case "CREATE":
                    var made = i + 1;
                    if (Is(made, "TABLE")) made++;
                    else { while (Is(made, "UNIQUE", "CLUSTERED", "NONCLUSTERED", "COLUMNSTORE")) made++; made = Is(made, "INDEX") && Is(made + 2, "ON") ? made + 3 : -1; }
                    if (!Temporary(made)) return Writes(word, made < 0 ? i + 1 : made);
                    break;
                case "DROP" when !Is(i + 1, "COLUMN", "CONSTRAINT"): // אלה חלק מ-ALTER TABLE, שנבדק לפי הטבלה
                    var dropped = Is(i + 2, "IF") ? i + 4 : i + 2;
                    if (!Is(i + 1, "TABLE")) return Writes(word, dropped);
                    for (; ; dropped += 2) { if (!Temporary(dropped)) return Writes(word, dropped); if (At(dropped + 1) != ",") break; }
                    break;
                case "ENABLE" or "DISABLE" when Is(i + 1, "TRIGGER"): return Writes(word, i + 1);
                case "NEXT" when Is(i + 1, "VALUE"): return new("היא מקדמת מונה (NEXT VALUE FOR)", calls);
                case "SEND" when Is(i + 1, "ON"):
                case "DIALOG" or "CONVERSATION": return new("היא שולחת הודעות", calls);
                case "EXEC" or "EXECUTE":
                    var at = i + 1;
                    if (At(at).StartsWith('@') && At(at + 1) == "=") at += 2; // EXEC @result = name
                    if (At(at) == "(" || At(at).StartsWith('@') || At(at).Equals("sp_executesql", StringComparison.OrdinalIgnoreCase) || At(at + 2).Equals("sp_executesql", StringComparison.OrdinalIgnoreCase)) return new("היא מריצה SQL דינמי, שאי אפשר לבדוק מראש", calls);
                    if (Is(at, "AS")) return new("היא מחליפה את המשתמש שמריץ אותה (EXECUTE AS)", calls);
                    var parts = new List<string> { At(at) }; while (At(at + 1) == ".") { parts.Add(At(at + 2)); at += 2; }
                    if (parts.Count > 2 || parts.Any(p => p is "" or ".")) return new($"היא מפעילה פרוצדורה במסד או בשרת אחר ({string.Join(".", parts)})", calls);
                    calls.Add((parts.Count == 2 ? parts[0] : null, parts[^1]));
                    break;
            }
        }
        return new(null, calls);

        Scan Writes(string word, int target) => new($"היא משנה נתונים או מבנה: {word} {string.Concat(Enumerable.Range(target, 5).TakeWhile((j, n) => At(j) != "" && (n % 2 == 0 || At(j) == ".")).Select(At))}".TrimEnd(), calls);

        // מדלג על TOP (n) PERCENT ועל מילת הקישור שלפני שם הטבלה
        int Target(int i, string link)
        {
            if (Is(i, "TOP")) { i++; if (At(i) == "(") { var depth = 0; do { if (At(i) == "(") depth++; else if (At(i) == ")") depth--; i++; } while (depth > 0 && i < t.Count); } else i++; if (Is(i, "PERCENT")) i++; }
            return Is(i, link) ? i + 1 : i;
        }

        // UPDATE x ... FROM #temp AS x: הטבלה שמשתנה היא זו שהכינוי שלה הופיע ב-FROM של אותה פקודה
        bool AliasOfTemporary(int target)
        {
            if (At(target + 1) == ".") return false;
            var (depth, from, set) = (0, false, false);
            for (var i = target + 1; i < t.Count; i++)
            {
                if (At(i) == "(" && !t[i].Quoted) depth++;
                else if (At(i) == ")" && !t[i].Quoted) { if (--depth < 0) return false; }
                if (depth > 0) continue;
                if (Is(i, ";", "WHERE")) return false;
                if (Is(i, "SET") && !set && !from) { set = true; continue; }
                if (!t[i].Quoted && Starts.Contains(At(i)) && !(Is(i, "WITH") && At(i + 1) == "(")) return false;
                if (Is(i, "FROM")) from = true;
                else if (from && i > target + 1 && At(i).Equals(At(target), StringComparison.OrdinalIgnoreCase) && At(i - 1) != "." && At(i + 1) != ".") return Temporary(Is(i - 1, "AS") ? i - 2 : i - 1);
            }
            return false;
        }
    }

    private static string Unquote(string s) => s[0] == '\'' ? "''" : s[1..^1].Replace(s[^1] + s[^1].ToString(), s[^1].ToString());
}
