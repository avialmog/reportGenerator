using System.Text;

namespace ReportGenerator.Core;

/// <summary>
/// בודק ששאילתה שנכתבה ביד היא פקודת SELECT אחת. זו שכבת הגנה מפני טעויות, ולא תחליף לחשבון SQL עם הרשאת קריאה בלבד.
/// </summary>
public static class SqlGuard
{
    public const int MaxLength = 50_000;

    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "INTO", "TRUNCATE", "CREATE", "ALTER", "DROP", "EXEC", "EXECUTE", "GRANT", "REVOKE", "DENY",
        "BACKUP", "RESTORE", "SHUTDOWN", "RECONFIGURE", "DBCC", "KILL", "USE", "SET", "DECLARE", "BEGIN", "COMMIT", "ROLLBACK", "SAVE", "TRAN", "TRANSACTION",
        "IF", "WHILE", "GOTO", "RETURN", "WAITFOR", "PRINT", "RAISERROR", "THROW", "CURSOR", "DEALLOCATE", "CHECKPOINT", "BULK", "GO",
        "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "WRITETEXT", "UPDATETEXT", "SETUSER", "REVERT", "RECEIVE", "TRIGGER",
    };

    /// <returns>שמות הפרמטרים שמופיעים בשאילתה, בלי @.</returns>
    public static IReadOnlyList<string> Check(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) throw new ReportException("השאילתה ריקה.");
        if (sql.Length > MaxLength) throw new ReportException($"השאילתה ארוכה מדי. המגבלה היא {MaxLength:N0} תווים.");

        var parameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (first, depth, ended) = (true, 0, false);
        foreach (var (token, line) in Tokens(sql))
        {
            if (ended) throw new ReportException($"שורה {line}: אפשר לכתוב פקודת SELECT אחת בלבד.");
            if (first && token != "(" && !token.Equals("SELECT", StringComparison.OrdinalIgnoreCase) && !token.Equals("WITH", StringComparison.OrdinalIgnoreCase))
                throw new ReportException("השאילתה צריכה להתחיל ב-SELECT או ב-WITH.");
            if (token != "(") first = false;
            if (token == ";") ended = true;
            else if (token == "(") depth++;
            else if (token == ")" && --depth < 0) throw new ReportException($"שורה {line}: סוגר סוגריים בלי פותח.");
            else if (Forbidden.Contains(token)) throw new ReportException($"שורה {line}: המילה {token.ToUpperInvariant()} לא מותרת, כי מהדוח אפשר רק לקרוא נתונים. אם זה שם של שדה, יש לכתוב [{token}].");
            else if (token[0] == '@' && !token.StartsWith("@@")) parameters.Add(token[1..]);
        }
        if (first) throw new ReportException("השאילתה ריקה.");
        if (depth > 0) throw new ReportException("חסר סוגר סוגריים.");
        return parameters.ToList();
    }

    /// <summary>
    /// האם אפשר לשים את השאילתה בתוך שאילתה אחרת. ב-SQL Server אי אפשר כשיש בה WITH בתחילה, או ORDER BY, OPTION או FOR XML ברמה העליונה.
    /// </summary>
    public static bool CanNest(string sql)
    {
        var (first, depth) = (true, 0);
        foreach (var (token, _) in Tokens(sql))
        {
            if (token == ";") return false;
            if (token == "(") { depth++; continue; }
            if (token == ")") { depth--; continue; }
            var word = token.ToUpperInvariant();
            if (first && word == "WITH" || depth == 0 && word is ("ORDER" or "OPTION" or "FOR")) return false;
            first = false;
        }
        return true;
    }

    /// <summary>מפרק למילים וסימנים, ומדלג על הערות. מחרוזות, ושמות בסוגריים מרובעים או במירכאות, מסומנים ב-\0 בתחילתם.</summary>
    internal static IEnumerable<(string Token, int Line)> Tokens(string s) => Scan(s).Select(p => (p.Text, p.Line));

    internal readonly record struct Piece(string Text, int Line, int Start, int End);
    /// <summary>אותם חלקים, עם המקום שלהם בטקסט.</summary>
    internal static IEnumerable<Piece> Scan(string s)
    {
        var line = 1;
        for (var i = 0; i < s.Length;)
        {
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            var start = line;
            if (c == '\n') { line++; i++; }
            else if (c == '-' && next == '-') while (i < s.Length && s[i] != '\n') i++;
            else if (c == '/' && next == '*')
            {
                var nested = 0; // ב-T-SQL הערות יכולות להיות זו בתוך זו
                do
                {
                    if (i >= s.Length) throw new ReportException($"שורה {start}: ההערה לא נסגרה.");
                    if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*') { nested++; i += 2; }
                    else if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/') { nested--; i += 2; }
                    else { if (s[i] == '\n') line++; i++; }
                }
                while (nested > 0);
            }
            else if (c is '\'' or '"' or '[')
            {
                var close = c == '[' ? ']' : c; var opened = i;
                for (i++; ; i++)
                {
                    if (i >= s.Length) throw new ReportException($"שורה {start}: חסר {close} שסוגר את מה שנפתח.");
                    if (s[i] == '\n') line++;
                    if (s[i] != close) continue;
                    if (i + 1 < s.Length && s[i + 1] == close) { i++; continue; } // סימן כפול הוא חלק מהטקסט
                    i++; break;
                }
                yield return new("\0" + s[opened..i], start, opened, i);
            }
            else if (IsWord(c))
            {
                var word = new StringBuilder(); var begun = i;
                while (i < s.Length && IsWord(s[i])) word.Append(s[i++]);
                yield return new(word.ToString(), start, begun, i);
            }
            else { i++; if (!char.IsWhiteSpace(c)) yield return new(c.ToString(), start, i - 1, i); }
        }
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark;
}
