using System.Globalization;
using System.Text;

namespace ReportGenerator.Core;

public sealed record CompiledFormula(string Sql, FieldKind Kind, bool IsAggregate, bool HasFields);
public sealed record FormulaHelp(string Name, string Example, string Description);

/// <summary>
/// נוסחה של שדה מחושב, למשל [dbo.OrderLines.Quantity] * 2 או SUM([dbo.OrderLines.LineTotal]) / COUNT([dbo.Orders.OrderId]).
/// הנוסחה מפוענחת כאן, וה-SQL נכתב מחדש מהחלקים שהובנו. טקסט של המשתמש אף פעם לא מועתק לשאילתה כמו שהוא.
/// </summary>
public sealed class Formula
{
    private const int MaxLength = 2000, MaxDepth = 60;

    public static IReadOnlyList<FormulaHelp> Functions { get; } =
    [
        new("IF", "IF([שדה] > 100, 'גבוה', 'נמוך')", "תנאי: אם מתקיים הערך הראשון, אחרת השני. אפשר לשלב AND,‏ OR ו-NOT"),
        new("SUM", "SUM([שדה])", "סכום"), new("COUNT", "COUNT([שדה])", "ספירה"), new("AVG", "AVG([שדה])", "ממוצע"), new("MIN", "MIN([שדה])", "הערך הקטן ביותר"), new("MAX", "MAX([שדה])", "הערך הגדול ביותר"),
        new("ROUND", "ROUND([שדה], 2)", "עיגול לפי מספר ספרות אחרי הנקודה"), new("ABS", "ABS([שדה])", "ערך מוחלט"), new("ISNULL", "ISNULL([שדה], 0)", "ערך חלופי כשהשדה ריק"),
        new("CONCAT", "CONCAT([שדה], ' ', [שדה])", "חיבור טקסטים. אפשר גם עם הסימן &"), new("LEFT", "LEFT([שדה], 3)", "תווים מההתחלה"), new("RIGHT", "RIGHT([שדה], 3)", "תווים מהסוף"), new("LEN", "LEN([שדה])", "אורך הטקסט"),
        new("UPPER", "UPPER([שדה])", "אותיות גדולות"), new("LOWER", "LOWER([שדה])", "אותיות קטנות"),
        new("YEAR", "YEAR([תאריך])", "שנה"), new("MONTH", "MONTH([תאריך])", "חודש"), new("DAY", "DAY([תאריך])", "יום בחודש"), new("TODAY", "TODAY()", "התאריך של היום"), new("DAYS", "DAYS([תאריך התחלה], [תאריך סיום])", "מספר הימים בין שני תאריכים"),
    ];

    private readonly record struct Node(string Sql, FieldKind Kind, bool Condition = false, bool Aggregate = false, bool Plain = false, bool Literal = false);
    private enum T { Number, Text, Field, Word, Symbol, End }
    private readonly record struct Token(T Type, string Value, int At);

    private readonly List<Token> _tokens;
    private readonly DatabaseSchema _schema;
    private readonly Func<string, string, string> _reference;
    private int _at, _depth;

    private Formula(DatabaseSchema schema, string text, Func<string, string, string> reference) => (_schema, _tokens, _reference) = (schema, Tokenize(text), reference);

    /// <summary>הטבלאות שהנוסחה משתמשת בהן.</summary>
    public static IReadOnlyList<string> Tables(DatabaseSchema schema, string text) =>
        Tokenize(text).Where(t => t.Type == T.Field).Select(t => schema.FindField(t.Value).Table).Distinct().ToList();

    /// <param name="reference">מחזיר את השדה כמו שהוא נכתב בשאילתה, לפי טבלה ושם שדה.</param>
    public static CompiledFormula Compile(DatabaseSchema schema, string text, Func<string, string, string> reference)
    {
        var f = new Formula(schema, text, reference);
        var node = f.Or();
        if (f.Next.Type != T.End) throw f.Error($"לא צפוי כאן \"{f.Next.Value}\"");
        if (node.Aggregate && node.Plain) throw new ReportException("בנוסחה יש גם סיכום וגם שדה רגיל. צריך לסכם את כל השדות, למשל SUM([א]) / SUM([ב]).");
        if (node.Condition) node = node with { Sql = $"CASE WHEN {node.Sql} THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END", Kind = FieldKind.Boolean };
        return new CompiledFormula(node.Sql, node.Kind, node.Aggregate, node.Plain || node.Aggregate);
    }

    private Token Next => _tokens[_at];
    private ReportException Error(string what) => new($"שגיאה בנוסחה, תו {Next.At + 1}: {what}.");
    private bool Symbol(params string[] any) => Next.Type == T.Symbol && any.Contains(Next.Value);
    private bool Word(string w) => Next.Type == T.Word && Next.Value.Equals(w, StringComparison.OrdinalIgnoreCase);
    private void Expect(string symbol) { if (!Symbol(symbol)) throw Error($"חסר {symbol}"); _at++; }
    private static Node Join(string sql, FieldKind kind, bool condition, params Node[] parts) => new(sql, kind, condition, parts.Any(p => p.Aggregate), parts.Any(p => p.Plain));

    private Node Or() { var a = And(); while (Word("OR")) { _at++; var b = And(); a = Join($"({Bool(a)} OR {Bool(b)})", FieldKind.Boolean, true, a, b); } return a; }
    private Node And() { var a = Not(); while (Word("AND")) { _at++; var b = Not(); a = Join($"({Bool(a)} AND {Bool(b)})", FieldKind.Boolean, true, a, b); } return a; }
    private Node Not()
    {
        if (!Word("NOT")) return Compare();
        _at++; Enter(); var a = Not(); _depth--;
        return Join($"(NOT {Bool(a)})", FieldKind.Boolean, true, a);
    }

    private Node Compare()
    {
        var a = Concat();
        if (!Symbol("=", "<>", "<", "<=", ">", ">=")) return a;
        var op = _tokens[_at++].Value; var b = Concat();
        (a, b) = (DateLiteral(a, b), DateLiteral(b, a));
        if (Family(a.Kind) != Family(b.Kind)) throw Error($"אי אפשר להשוות בין {Name(a.Kind)} ל{Name(b.Kind)}");
        return Join($"{Value(a)} {op} {Value(b)}", FieldKind.Boolean, true, a, b);
    }

    private Node Concat() { var a = Add(); while (Symbol("&")) { _at++; var b = Add(); a = Join($"CONCAT({Value(a)}, {Value(b)})", FieldKind.Text, false, a, b); } return a; }

    private Node Add()
    {
        var a = Multiply();
        while (Symbol("+", "-"))
        {
            var op = _tokens[_at++].Value; var b = Multiply();
            if (op == "+" && a.Kind == FieldKind.Text && b.Kind == FieldKind.Text) a = Join($"CONCAT({a.Sql}, {b.Sql})", FieldKind.Text, false, a, b);
            else if (a.Kind == FieldKind.Date && b.Kind == FieldKind.Integer) a = Join($"DATEADD(day, {(op == "-" ? "-" : "")}({b.Sql}), {a.Sql})", FieldKind.Date, false, a, b);
            else if (op == "-" && a.Kind == FieldKind.Date && b.Kind == FieldKind.Date) a = Join($"DATEDIFF(day, {b.Sql}, {a.Sql})", FieldKind.Integer, false, a, b);
            else a = Join($"({Number(a)} {op} {Number(b)})", Wider(a, b), false, a, b);
        }
        return a;
    }

    private Node Multiply()
    {
        var a = Unary();
        while (Symbol("*", "/"))
        {
            var op = _tokens[_at++].Value; var b = Unary();
            // חילוק באפס מחזיר ריק במקום להפיל את הדוח, וחילוק של שלמים לא נחתך
            a = op == "*" ? Join($"({Number(a)} * {Number(b)})", Wider(a, b), false, a, b) : Join($"({Number(a)} * 1.0 / NULLIF({Number(b)}, 0))", FieldKind.Decimal, false, a, b);
        }
        return a;
    }

    private Node Unary()
    {
        if (!Symbol("-")) return Primary();
        _at++; Enter(); var a = Unary(); _depth--;
        return Join($"(-{Number(a)})", a.Kind, false, a);
    }

    private Node Primary()
    {
        var t = Next;
        switch (t.Type)
        {
            case T.Number: _at++; return new(t.Value, t.Value.Contains('.') ? FieldKind.Decimal : FieldKind.Integer, Literal: true);
            case T.Text: _at++; return new("N'" + t.Value.Replace("'", "''") + "'", FieldKind.Text, Literal: true);
            case T.Field:
                _at++;
                var (table, column) = _schema.FindField(t.Value);
                return new(_reference(table, column.Name), column.Kind, Plain: true);
            case T.Symbol when t.Value == "(":
                _at++; Enter(); var inner = Or(); _depth--; Expect(")");
                return inner with { Sql = $"({inner.Sql})", Literal = false };
            case T.Word: return Function();
            case T.End: throw Error("הנוסחה נגמרה באמצע");
            default: throw Error($"לא צפוי כאן \"{t.Value}\"");
        }
    }

    private Node Function()
    {
        var name = Next.Value.ToUpperInvariant();
        if (Functions.All(f => f.Name != name)) throw Error($"הפונקציה {Next.Value} לא מוכרת. טקסט כותבים בין גרשים, ושדה בסוגריים מרובעים");
        _at++; Expect("("); Enter();
        var a = new List<Node>();
        if (!Symbol(")")) { a.Add(Or()); while (Symbol(",")) { _at++; a.Add(Or()); } }
        Expect(")"); _depth--;

        var parts = a.ToArray();
        void Count(int n) { if (a.Count != n) throw Error($"הפונקציה {name} צריכה {n} ערכים, ונכתבו {a.Count}"); }
        void Kinds(int i, params FieldKind[] kinds) { if (a[i].Condition || !kinds.Contains(a[i].Kind)) throw Error($"הערך ה-{i + 1} של {name} צריך להיות {Name(kinds[0])}"); }
        void Whole(int i) { if (!a[i].Literal || a[i].Kind != FieldKind.Integer || !int.TryParse(a[i].Sql, out var n) || n > 4000) throw Error($"הערך ה-{i + 1} של {name} צריך להיות מספר שלם קבוע"); }
        switch (name)
        {
            case "SUM" or "AVG" or "MIN" or "MAX" or "COUNT":
                Count(1);
                if (a[0].Aggregate) throw Error("אי אפשר לכתוב סיכום בתוך סיכום");
                if (!a[0].Plain) throw Error($"{name} צריכה לפחות שדה אחד");
                if (name is "SUM" or "AVG") Kinds(0, FieldKind.Integer, FieldKind.Decimal);
                if (name is "MIN" or "MAX") Kinds(0, FieldKind.Decimal, FieldKind.Integer, FieldKind.Date, FieldKind.Text);
                var (sql, kind) = name switch
                {
                    "COUNT" => ($"COUNT_BIG({Value(a[0])})", FieldKind.Integer),
                    "SUM" => ($"SUM({Number(a[0])})", a[0].Kind),
                    "AVG" => ($"AVG({(a[0].Kind == FieldKind.Integer ? $"CAST({a[0].Sql} AS decimal(19, 4))" : a[0].Sql)})", FieldKind.Decimal),
                    _ => ($"{name}({a[0].Sql})", a[0].Kind),
                };
                return new(sql, kind, Aggregate: true);
            case "IF":
                Count(3);
                if (Family(a[1].Kind) != Family(a[2].Kind)) throw Error("שתי התוצאות של IF צריכות להיות מאותו סוג");
                return Join($"CASE WHEN {Bool(a[0])} THEN {Value(a[1])} ELSE {Value(a[2])} END", Wider(a[1], a[2]), false, parts);
            case "ISNULL":
                Count(2);
                if (a[0].Condition || a[1].Condition || Family(a[0].Kind) != Family(a[1].Kind)) throw Error("שני הערכים של ISNULL צריכים להיות מאותו סוג");
                return Join($"COALESCE({a[0].Sql}, {a[1].Sql})", Wider(a[0], a[1]), false, parts);
            case "ROUND": Count(2); Kinds(0, FieldKind.Decimal, FieldKind.Integer); Whole(1); return Join($"ROUND({a[0].Sql}, {a[1].Sql})", a[0].Kind, false, parts);
            case "ABS": Count(1); return Join($"ABS({Number(a[0])})", a[0].Kind, false, parts);
            case "CONCAT": if (a.Count is < 2 or > 20) throw Error("CONCAT צריכה בין 2 ל-20 ערכים"); return Join($"CONCAT({string.Join(", ", a.Select(Value))})", FieldKind.Text, false, parts);
            case "LEFT" or "RIGHT": Count(2); Kinds(0, FieldKind.Text); Whole(1); return Join($"{name}({a[0].Sql}, {a[1].Sql})", FieldKind.Text, false, parts);
            case "LEN": Count(1); Kinds(0, FieldKind.Text); return Join($"LEN({a[0].Sql})", FieldKind.Integer, false, parts);
            case "UPPER" or "LOWER": Count(1); Kinds(0, FieldKind.Text); return Join($"{name}({a[0].Sql})", FieldKind.Text, false, parts);
            case "YEAR" or "MONTH" or "DAY": Count(1); Kinds(0, FieldKind.Date); return Join($"{name}({a[0].Sql})", FieldKind.Integer, false, parts);
            case "TODAY": Count(0); return new("CAST(GETDATE() AS date)", FieldKind.Date);
            case "DAYS": Count(2); Kinds(0, FieldKind.Date); Kinds(1, FieldKind.Date); return Join($"DATEDIFF(day, {a[0].Sql}, {a[1].Sql})", FieldKind.Integer, false, parts);
            default: throw Error($"הפונקציה {name} לא מוכרת");
        }
    }

    private void Enter() { if (++_depth > MaxDepth) throw new ReportException("הנוסחה מורכבת מדי."); }

    /// <summary>שדה כן/לא יכול לשמש כתנאי בעצמו.</summary>
    private string Bool(Node n) => n.Condition ? n.Sql : n.Kind == FieldKind.Boolean ? $"{n.Sql} = 1" : throw Error("כאן צריך תנאי, למשל [שדה] > 0");
    private string Value(Node n) => !n.Condition ? n.Sql : throw Error("כאן צריך ערך ולא תנאי");
    private string Number(Node n)
    {
        if (n.Condition || n.Kind is not (FieldKind.Integer or FieldKind.Decimal)) throw Error($"כאן צריך מספר, ולא {(n.Condition ? "תנאי" : Name(n.Kind))}");
        return n.Kind == FieldKind.Integer && !n.Literal ? $"CAST({n.Sql} AS bigint)" : n.Sql; // int עלול לחרוג מהטווח
    }

    /// <summary>טקסט כמו '2026-12-30' ליד שדה תאריך נקרא כתאריך.</summary>
    private static Node DateLiteral(Node n, Node other) =>
        n.Literal && n.Kind == FieldKind.Text && other.Kind == FieldKind.Date ? new($"'{(DateTime)ValueParser.Parse(n.Sql[2..^1], FieldKind.Date, "", "הנוסחה"):yyyyMMdd}'", FieldKind.Date, Literal: true) : n;

    private static FieldKind Wider(Node a, Node b) => a.Kind == FieldKind.Decimal || b.Kind == FieldKind.Decimal ? FieldKind.Decimal : a.Kind;
    private static FieldKind Family(FieldKind k) => k == FieldKind.Integer ? FieldKind.Decimal : k;
    private static string Name(FieldKind k) => k switch { FieldKind.Text => "טקסט", FieldKind.Integer or FieldKind.Decimal => "מספר", FieldKind.Date => "תאריך", FieldKind.Boolean => "כן/לא", _ => "ערך אחר" };

    private static List<Token> Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ReportException("הנוסחה ריקה.");
        if (text.Length > MaxLength) throw new ReportException($"הנוסחה ארוכה מדי. המגבלה היא {MaxLength} תווים.");
        var tokens = new List<Token>();
        for (var i = 0; i < text.Length;)
        {
            var (c, start) = (text[i], i);
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c is '[' or '\'' or '"')
            {
                var close = c == '[' ? ']' : c; var b = new StringBuilder();
                for (i++; ; i++)
                {
                    if (i >= text.Length) throw new ReportException($"שגיאה בנוסחה, תו {start + 1}: חסר {close}.");
                    if (text[i] != close) { if (char.IsControl(text[i])) throw new ReportException("ירידת שורה לא מותרת בתוך טקסט או שם של שדה."); b.Append(text[i]); continue; }
                    if (i + 1 < text.Length && text[i + 1] == close) { b.Append(close); i++; continue; }
                    i++; break;
                }
                tokens.Add(new(c == '[' ? T.Field : T.Text, b.ToString(), start));
            }
            else if (char.IsAsciiDigit(c))
            {
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.')) i++;
                var n = text[start..i];
                if (n.Length > 20 || !decimal.TryParse(n, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) throw new ReportException($"שגיאה בנוסחה, תו {start + 1}: {n} אינו מספר תקין.");
                tokens.Add(new(T.Number, value.ToString(CultureInfo.InvariantCulture), start));
            }
            else if (char.IsLetter(c)) { while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++; tokens.Add(new(T.Word, text[start..i], start)); }
            else
            {
                var two = i + 1 < text.Length ? text.Substring(i, 2) : "";
                var symbol = two is "<>" or "<=" or ">=" or "!=" ? two : c.ToString();
                if (!"+-*/&=<>(),".Contains(symbol[0]) && symbol != "!=") throw new ReportException($"שגיאה בנוסחה, תו {start + 1}: הסימן {c} לא מותר.");
                i += symbol.Length;
                tokens.Add(new(T.Symbol, symbol == "!=" ? "<>" : symbol, start));
            }
        }
        tokens.Add(new(T.End, "", text.Length));
        return tokens;
    }
}
