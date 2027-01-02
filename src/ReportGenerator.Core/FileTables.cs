using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ReportGenerator.Core;

/// <param name="Parts">הגיליונות, או הרשימות שנמצאו בתוך קובץ XML או JSON.</param>
/// <param name="Header">מספר השורה של הכותרות. 0: אין כותרות. null: הקובץ בנוי מרשומות עם שמות.</param>
public sealed record FileGrid(IReadOnlyList<string> Parts, string? Part, int? Header, IReadOnlyList<string> Names, IReadOnlyList<string?[]> Rows);

/// <summary>קורא קובץ Excel, טקסט, XML או JSON לטבלה של טקסטים. הסוגים נקבעים אחר כך, ב-FileTypes.</summary>
public static partial class FileReader
{
    public const int MaxRows = 100_000, MaxColumns = 250, MaxCells = 3_000_000;
    private const int MaxDepth = 60;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static FileReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static FileGrid Read(byte[] file, string fileName, string? part = null, int? header = null)
    {
        if (file.Length == 0) throw new ReportException("הקובץ ריק.");
        if (file.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0])) throw new ReportException("זה קובץ Excel בפורמט ישן (xls), או קובץ שמוגן בסיסמה. יש לפתוח אותו ב-Excel ולשמור אותו כ-xlsx בלי סיסמה.");
        try
        {
            if (file.AsSpan().StartsWith("PK"u8)) return Excel(file, part, header);
            var kind = Path.GetExtension(fileName).ToLowerInvariant();
            if (kind == ".xml") return Records(XmlTree(file), part, header);
            var text = Decode(file); var start = text.AsSpan().TrimStart();
            if (kind == ".json" || kind is not (".csv" or ".txt" or ".tsv") && start is ['{' or '[', ..]) return Records(JsonTree(text), part, header);
            if (kind is not (".csv" or ".txt" or ".tsv") && start is ['<', ..]) return Records(XmlTree(file), part, header);
            if (text.Contains('\0')) throw new ReportException("סוג הקובץ לא נתמך. אפשר לטעון Excel (xlsx), טקסט (csv, txt, tsv), XML ו-JSON.");
            return Grid([], null, Delimited(text), header);
        }
        catch (XmlException e) { throw new ReportException($"קובץ ה-XML לא תקין. שורה {e.LineNumber}: {e.Message}"); }
        catch (JsonException e) { throw new ReportException($"קובץ ה-JSON לא תקין. שורה {e.LineNumber + 1}."); }
        catch (InvalidDataException) { throw new ReportException("הקובץ פגום ואי אפשר לקרוא אותו."); }
    }

    // ---- טקסט ----
    /// <summary>הטקסט של קובץ, לפי הקידוד שלו.</summary>
    public static string Decode(byte[] file)
    {
        if (file is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] or [0xEF, 0xBB, 0xBF, ..]) { using var r = new StreamReader(new MemoryStream(file), true); return r.ReadToEnd(); }
        try { return new UTF8Encoding(false, true).GetString(file); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1255).GetString(file); } // קובץ שנשמר ב-Windows בעברית
    }

    private static List<string?[]> Delimited(string text)
    {
        if (text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && text.Length > 4) { var end = text.IndexOf('\n'); return Split(end < 0 ? "" : text[(end + 1)..], text[4], int.MaxValue); }
        // המפריד הוא זה שמחלק את תחילת הקובץ לשורות עם אותו מספר עמודות
        var best = "\t,;|".Select(c => { var rows = Split(text, c, 20); var width = rows.Count == 0 ? 0 : rows.GroupBy(r => r.Length).OrderByDescending(g => g.Count()).First().Key; return (Char: c, Score: width < 2 ? 0 : rows.Count(r => r.Length == width) * 1000 + width); }).MaxBy(x => x.Score);
        return Split(text, best.Score == 0 ? '\t' : best.Char, int.MaxValue);
    }

    private static List<string?[]> Split(string text, char separator, int limit)
    {
        var rows = new List<string?[]>(); var row = new List<string?>(); var b = new StringBuilder(); var cells = 0;
        void Cell() { row.Add(b.ToString()); b.Clear(); if (++cells > MaxCells) throw TooBig(); }
        void Row() { Cell(); rows.Add([.. row]); row.Clear(); if (rows.Count > MaxRows + 100) throw TooBig(); }
        for (var i = 0; i < text.Length && rows.Count < limit; i++)
        {
            var c = text[i];
            if (c == '"' && b.Length == 0)
            {
                var close = i + 1; var value = new StringBuilder();
                for (; close < text.Length; close++) { if (text[close] != '"') value.Append(text[close]); else if (close + 1 < text.Length && text[close + 1] == '"') { value.Append('"'); close++; } else break; }
                // מירכאות שלא נסגרו, או שאחריהן בא עוד טקסט, הן חלק מהערך
                if (close < text.Length && (close + 1 == text.Length || text[close + 1] == separator || text[close + 1] is '\r' or '\n')) { b.Append(value); i = close; continue; }
            }
            if (c == separator) Cell();
            else if (c == '\n') Row();
            else if (c == '\r') { if (i + 1 >= text.Length || text[i + 1] != '\n') Row(); }
            else b.Append(c);
        }
        if (rows.Count < limit && (b.Length > 0 || row.Count > 0)) Row();
        return rows;
    }

    private static ReportException TooBig() => new($"הקובץ גדול מדי. אפשר לטעון עד {MaxRows:N0} שורות, {MaxColumns} עמודות ו-{MaxCells:N0} תאים.");

    private static FileGrid Grid(IReadOnlyList<string> parts, string? part, List<string?[]> rows, int? header)
    {
        // כותרת של דוח מעל הטבלה תופסת בדרך כלל תא אחד, ולכן שורת הכותרות היא הראשונה עם יותר מתא אחד
        int Filled(string?[] r) => r.Count(v => !string.IsNullOrWhiteSpace(v));
        var wide = rows.Take(50).Any(r => Filled(r) > 1);
        var at = header is { } h ? Math.Clamp(h, 0, rows.Count) : rows.FindIndex(r => Filled(r) > (wide ? 1 : 0)) + 1;
        var titles = at == 0 ? [] : rows[at - 1]; var body = rows.Skip(at).Where(r => Filled(r) > 0).ToList();
        var width = Math.Max(titles.Length, body.Count == 0 ? 0 : body.Max(r => r.Length));
        while (width > 0 && (width > titles.Length || string.IsNullOrWhiteSpace(titles[width - 1])) && body.All(r => r.Length < width || string.IsNullOrWhiteSpace(r[width - 1]))) width--; // עמודות ריקות בסוף
        return Finish(parts, part, at, Enumerable.Range(0, width).Select(i => i < titles.Length ? titles[i] : null), body.Select(r => { var x = new string?[width]; Array.Copy(r, x, Math.Min(width, r.Length)); return x; }));
    }

    private static FileGrid Finish(IReadOnlyList<string> parts, string? part, int? header, IEnumerable<string?> names, IEnumerable<string?[]> rows)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var titles = names.Select((n, i) =>
        {
            var name = CleanName(n); if (name.Length == 0) name = $"עמודה {i + 1}";
            var unique = name; for (var k = 2; !used.Add(unique); k++) unique = $"{name} ({k})";
            return unique;
        }).ToList();
        if (titles.Count == 0) throw new ReportException("לא נמצאו נתונים בקובץ.");
        var list = rows.Select(r => r.Select(v => string.IsNullOrWhiteSpace(v) ? null : v.Trim()).ToArray()).ToList();
        if (titles.Count > MaxColumns || list.Count > MaxRows || (long)titles.Count * list.Count > MaxCells) throw TooBig();
        return new FileGrid(parts, part, header, titles, list);
    }

    /// <summary>שם של טבלה או עמודה: בלי סוגריים מרובעים ותווי בקרה, כי השם מופיע גם בנוסחאות.</summary>
    public static string CleanName(string? name) { var s = Spaces().Replace(Unsafe().Replace(name ?? "", " "), " ").Trim(); return s.Length > 100 ? s[..100].Trim() : s; }
    [GeneratedRegex(@"[\[\]\p{C}]")] private static partial Regex Unsafe();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    // ---- XML ו-JSON: שניהם הופכים לאותו עץ של רשומות, רשימות וערכים ----
    private static XmlReaderSettings Safe => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 400_000_000 };

    private static object? XmlTree(byte[] file)
    {
        using var reader = XmlReader.Create(new MemoryStream(file), Safe);
        static object? Value(XElement e, int depth)
        {
            if (depth > MaxDepth) throw new ReportException("המבנה של הקובץ עמוק מדי.");
            var attributes = e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.NamespaceName != "http://www.w3.org/2001/XMLSchema-instance").ToList();
            if (!e.HasElements && attributes.Count == 0) return e.Value;
            var r = new OrderedDictionary<string, object?>();
            foreach (var a in attributes) r[a.Name.LocalName] = a.Value;
            var lists = new Dictionary<string, List<object?>>();
            foreach (var c in e.Elements())
            {
                var (name, value) = (c.Name.LocalName, Value(c, depth + 1));
                if (lists.TryGetValue(name, out var list)) list.Add(value);
                else if (r.TryGetValue(name, out var first)) r[name] = lists[name] = [first, value];
                else r[name] = value;
            }
            if (!e.HasElements && e.Value.Trim().Length > 0) r["ערך"] = e.Value;
            return r;
        }
        return Value(XDocument.Load(reader).Root!, 0);
    }

    private static object? JsonTree(string text)
    {
        var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = MaxDepth };
        static object? Value(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => Object(e), JsonValueKind.Array => e.EnumerateArray().Select(Value).ToList(),
            JsonValueKind.String => e.GetString(), JsonValueKind.True => "true", JsonValueKind.False => "false",
            JsonValueKind.Number => Plain(e.GetRawText()), _ => null,
        };
        static OrderedDictionary<string, object?> Object(JsonElement e) { var r = new OrderedDictionary<string, object?>(); foreach (var p in e.EnumerateObject()) r[p.Name] = Value(p.Value); return r; }
        try { using var d = JsonDocument.Parse(text, options); return Value(d.RootElement); }
        catch (JsonException) when (text.TrimStart().StartsWith('{'))
        {
            // קובץ שבו כל שורה היא רשומה (JSON Lines). אם גם זה לא, השגיאה המקורית היא הנכונה.
            var rows = new List<object?>();
            try { foreach (var line in text.Split('\n')) if (!string.IsNullOrWhiteSpace(line)) { using var d = JsonDocument.Parse(line, options); rows.Add(Value(d.RootElement)); } }
            catch (JsonException) { rows.Clear(); }
            if (rows.Count < 2) throw;
            return rows;
        }
    }

    private sealed record Item(object? Value, string Path, Item? Parent);
    private const string Whole = "כל הקובץ";

    private static FileGrid Records(object? root, string? part, int? header)
    {
        var all = new OrderedDictionary<string, List<Item>>(); var lists = new HashSet<string>();
        // רשומה שמופיעה פעם אחת אצל הורה אחד וכמה פעמים אצל אחר היא רשימה, ולכן השדות נקראים רק אחרי שכל הרשימות ידועות
        void Add(string path, Item item) { if (!all.TryGetValue(path, out var l)) all[path] = l = []; l.Add(item); Walk(item.Value, path, item); }
        void Walk(object? node, string path, Item? record)
        {
            if (node is not OrderedDictionary<string, object?> r) return;
            foreach (var (name, value) in r)
            {
                var next = path is "" or Whole ? name : $"{path}.{name}";
                if (value is List<object?> list && list.Any(v => v is OrderedDictionary<string, object?>))
                {
                    lists.Add(next); // לשורות פנימיות מצרפים את השדות של הרשומה שמכילה אותן
                    foreach (var v in list) Add(next, new(v, next, record));
                }
                else if (value is OrderedDictionary<string, object?>) Add(next, new(value, next, record));
            }
        }
        if (root is List<object?> top)
        {
            if (top.Count > 0 && top.All(v => v is List<object?>)) return Grid([], null, top.Select(v => ((List<object?>)v!).Select(x => x as string).ToArray()).ToList(), header);
            lists.Add(Whole); foreach (var v in top) Add(Whole, new(v, Whole, null));
        }
        else Walk(root, "", null);
        var parts = all.Keys.Where(lists.Contains).ToList();
        // רשומה אחת בלבד לא נראית כמו רשימה, ולכן חלק שהתבקש בשמו נמצא גם כך
        var chosen = part is not null && all.ContainsKey(part) ? part : parts.OrderBy(p => p.Count(c => c == '.')).ThenByDescending(p => all[p].Count).FirstOrDefault();
        if (part is not null && chosen != part) throw new ReportException($"הרשימה {part} לא נמצאה בקובץ.");
        var items = chosen is null ? [new Item(root, "", null)] : all[chosen];
        var columns = new OrderedDictionary<string, int>(); var rows = new List<List<KeyValuePair<int, string?>>>();
        foreach (var item in items)
        {
            var row = new List<KeyValuePair<int, string?>>();
            foreach (var (name, value) in Parents(item.Parent).Concat(item.Value is OrderedDictionary<string, object?> ? Flat(item.Value, "", item.Path) : [new("ערך", item.Value as string)]))
            {
                if (!columns.TryGetValue(name, out var i)) { columns[name] = i = columns.Count; if (i >= MaxColumns) throw TooBig(); }
                row.Add(new(i, value));
            }
            rows.Add(row); if (rows.Count > MaxRows) throw TooBig();
        }
        return Finish(parts.Contains(chosen ?? "") || chosen is null ? parts : [chosen, .. parts], chosen, null, columns.Keys, rows.Select(r => { var x = new string?[columns.Count]; foreach (var (i, v) in r) x[i] = v; return x; }));

        // רק רשומות של רשימות: עטיפה שמופיעה פעם אחת כבר נכללת בשדות של מי שמכיל אותה
        IEnumerable<KeyValuePair<string, string?>> Parents(Item? p) => p is null ? [] : lists.Contains(p.Path) ? Parents(p.Parent).Concat(Flat(p.Value, p.Path == Whole ? "" : p.Path[(p.Path.LastIndexOf('.') + 1)..] + ".", p.Path)) : Parents(p.Parent);
        IEnumerable<KeyValuePair<string, string?>> Flat(object? node, string prefix, string path)
        {
            foreach (var (name, value) in node as OrderedDictionary<string, object?> ?? [])
            {
                var next = path is "" or Whole ? name : $"{path}.{name}";
                if (value is OrderedDictionary<string, object?>) { if (!lists.Contains(next)) foreach (var x in Flat(value, prefix + name + ".", next)) yield return x; }
                else if (value is List<object?> list) { if (list.All(v => v is null or string)) yield return new(prefix + name, string.Join(", ", list.OfType<string>())); }
                else yield return new(prefix + name, value as string);
            }
        }
    }

    /// <summary>מספר בלי חזקות ובלי השארית של שבר בינארי: 0.30000000000000004 הוא 0.3.</summary>
    private static string Plain(string number)
    {
        if (!number.AsSpan().ContainsAny("eE") && number.Length <= 16) return number;
        if (number.All(char.IsAsciiDigit)) return number;
        return double.TryParse(number, NumberStyles.Float, Inv, out var d) && Math.Abs(d) < 1e27 ? ((decimal)d).ToString("0.############################", Inv) : number;
    }

    // ---- Excel ----
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private static FileGrid Excel(byte[] file, string? part, int? header)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        XElement? Xml(string path) { if (zip.GetEntry(path) is not { } e) return null; using var s = XmlReader.Create(e.Open(), Safe); return XDocument.Load(s).Root; }
        static IEnumerable<XElement> All(XElement? e, string name) => e?.Descendants().Where(x => x.Name.LocalName == name) ?? [];
        var book = Xml("xl/workbook.xml") ?? throw new ReportException("זה לא קובץ Excel. אפשר לטעון Excel (xlsx), טקסט (csv, txt, tsv), XML ו-JSON.");
        var targets = All(Xml("xl/_rels/workbook.xml.rels"), "Relationship").ToDictionary(r => (string)r.Attribute("Id")!, r => (string)r.Attribute("Target")!);
        var sheets = All(book, "sheet").Where(s => (string?)s.Attribute("state") is null or "visible").Select(s => (Name: (string)s.Attribute("name")!, Target: targets.GetValueOrDefault((string?)s.Attribute(Rel + "id") ?? s.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value ?? "") ?? "")).ToList();
        if (sheets.Count == 0) throw new ReportException("אין בקובץ גיליונות.");
        if (part is not null && sheets.All(s => s.Name != part)) throw new ReportException($"הגיליון {part} לא נמצא בקובץ.");
        var sheet = part is null ? sheets[0] : sheets.First(s => s.Name == part);
        var strings = All(Xml("xl/sharedStrings.xml"), "si").Select(TextOf).ToList();
        var styles = Xml("xl/styles.xml"); var formats = All(styles, "numFmt").DistinctBy(f => (int)f.Attribute("numFmtId")!).ToDictionary(f => (int)f.Attribute("numFmtId")!, f => (string?)f.Attribute("formatCode") ?? "");
        var kinds = All(styles, "cellXfs").Elements().Select(x => KindOf((int?)x.Attribute("numFmtId") ?? 0, formats)).ToList();
        var from1904 = All(book, "workbookPr").Any(p => (string?)p.Attribute("date1904") is "1" or "true");

        var entry = zip.GetEntry(sheet.Target.StartsWith('/') ? sheet.Target[1..] : "xl/" + sheet.Target) ?? throw new ReportException($"אי אפשר לקרוא את הגיליון {sheet.Name}.");
        var rows = new List<string?[]>(); var cells = 0;
        using var reader = XmlReader.Create(entry.Open(), Safe);
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "row") { reader.Read(); continue; }
            var row = (XElement)XNode.ReadFrom(reader); var number = (int?)row.Attribute("r") ?? rows.Count + 1;
            var list = new List<string?>();
            foreach (var c in row.Elements().Where(c => c.Name.LocalName == "c"))
            {
                var at = (string?)c.Attribute("r") is { } reference ? ColumnOf(reference) : list.Count;
                var value = Cell(c); if (value is null) continue;
                if (at > 16_384) throw TooBig();
                while (list.Count <= at) list.Add(null);
                list[at] = value; if (++cells > MaxCells) throw TooBig();
            }
            if (list.Count == 0) continue;
            if (number > MaxRows + 100) throw TooBig();
            while (rows.Count < number - 1) rows.Add([]); // כך מספר שורת הכותרות זהה למספר שלה ב-Excel
            rows.Add([.. list]);
        }
        return Grid(sheets.Select(s => s.Name).ToList(), sheet.Name, rows, header);

        string? Cell(XElement c)
        {
            var type = (string?)c.Attribute("t"); var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
            if (type == "inlineStr") return TextOf(c);
            if (string.IsNullOrEmpty(v) || type == "e") return null; // שגיאת חישוב כמו #N/A היא תא ריק
            if (type == "s") return int.TryParse(v, out var i) && i < strings.Count ? strings[i] : null;
            if (type == "b") return v == "1" ? "true" : "false";
            if (type is "str" or "d") return v;
            var style = (int?)c.Attribute("s") is { } s && s < kinds.Count ? kinds[s] : CellKind.Number;
            if (style == CellKind.Number || !double.TryParse(v, NumberStyles.Float, Inv, out var d) || d < 0 || d >= 2_958_466) return Plain(v);
            var minutes = (long)Math.Round(d * 1440);
            if (style == CellKind.Duration) return $"{minutes / 60}:{minutes % 60:00}";
            if (d < 1) return $"{minutes / 60:00}:{minutes % 60:00}";
            var date = new DateTime(1899, 12, 30).AddDays(from1904 ? 1462 : d < 60 ? 1 : 0).AddSeconds(Math.Round(d * 86400));
            return date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", Inv);
        }
        static string TextOf(XElement e) => string.Concat(e.Descendants().Where(t => t.Name.LocalName == "t" && t.Parent!.Name.LocalName != "rPh").Select(t => t.Value));
        static int ColumnOf(string reference) { var n = 0; foreach (var ch in reference) { if (!char.IsAsciiLetterUpper(ch) || n > 100_000) break; n = n * 26 + ch - 'A' + 1; } return Math.Max(0, n - 1); }
    }

    private enum CellKind { Number, Date, Duration }
    private static CellKind KindOf(int id, Dictionary<int, string> formats)
    {
        if (id == 46) return CellKind.Duration;
        if (id is >= 14 and <= 22 or >= 27 and <= 36 or 45 or 47 or >= 50 and <= 58) return CellKind.Date;
        if (!formats.TryGetValue(id, out var code)) return CellKind.Number;
        if (Elapsed().IsMatch(code)) return CellKind.Duration;
        return DateLetters().IsMatch(Literals().Replace(code.Split(';')[0], "")) ? CellKind.Date : CellKind.Number;
    }
    [GeneratedRegex(@"\[h+\]", RegexOptions.IgnoreCase)] private static partial Regex Elapsed();
    [GeneratedRegex("\"[^\"]*\"|\\\\.|_.|\\*.|\\[[^\\]]*\\]|General", RegexOptions.IgnoreCase)] private static partial Regex Literals();
    [GeneratedRegex("[dmyhs]", RegexOptions.IgnoreCase)] private static partial Regex DateLetters();
}

/// <param name="Declared">הסוג המלא, כמו שהוא נכתב בשאילתה.</param>
public sealed record FileColumn(string Name, FieldKind Kind, string SqlType, string Declared);

/// <summary>השורות של קובץ שנטען. Version הוא טביעת אצבע של התוכן, והוא חלק משם הפרמטר, כך שתוצאה שמורה לא תשמש אחרי החלפת הקובץ.</summary>
public sealed record FileRows(string Version, IReadOnlyList<FileColumn> Columns, Func<string> Json)
{
    public const string Schema = "קובץ", Prefix = "@file_";
    public string Parameter => Prefix + Version;
    /// <summary>הקובץ כמקור של שאילתה. דבר לא נכתב למסד: השורות נשלחות כפרמטר.</summary>
    public string Source => $"(SELECT * FROM OPENJSON({Parameter}) WITH ({string.Join(", ", Columns.Select((c, i) => $"{SqlBuilder.Quote(c.Name)} {c.Declared} '$[{i}]'"))}) AS f0)";
}

/// <summary>מזהה את הסוג של כל עמודה, וממיר את הערכים.</summary>
public static partial class FileTypes
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // מספר שמתחיל ב-0, כמו מספר זהות או טלפון, נשאר טקסט
    [GeneratedRegex(@"^-?(0|[1-9]\d{0,17})$")] private static partial Regex Whole();
    [GeneratedRegex(@"^-?(0|[1-9]\d{0,17}|[1-9]\d{0,2}(,\d{3}){1,5})?(\.\d+)?$")] private static partial Regex Number();
    private static readonly string[] Days = new[] { "d/M/yyyy", "d.M.yyyy", "d-M-yyyy", "d/M/yy", "d.M.yy" }.SelectMany(d => new[] { d, d + " H:mm", d + " H:mm:ss" }).ToArray();
    private static readonly string[] Iso = ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-ddK"];

    private static DateTime? Date(string v) => DateTime.TryParseExact(v, Days, Inv, DateTimeStyles.None, out var d) ? d : DateTimeOffset.TryParseExact(v, Iso, Inv, DateTimeStyles.AssumeUniversal, out var o) ? o.DateTime : null;
    private static bool Fits(string v, FieldKind kind) => kind switch
    {
        FieldKind.Integer => Whole().IsMatch(v),
        FieldKind.Decimal => v is not ("" or "-") && Number().IsMatch(v),
        FieldKind.Date => Date(v) is not null,
        FieldKind.Boolean => v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase),
        _ => true,
    };

    public static FieldKind Guess(IEnumerable<string?> values)
    {
        List<FieldKind> left = [FieldKind.Boolean, FieldKind.Integer, FieldKind.Decimal, FieldKind.Date]; var any = false;
        foreach (var v in values)
        {
            if (v is null) continue;
            any = true; left.RemoveAll(k => !Fits(v, k));
            if (left.Count == 0) break;
        }
        return any && left.Count > 0 ? left[0] : FieldKind.Text;
    }

    /// <param name="kinds">הסוג של כל עמודה. null: העמודה לא נטענת.</param>
    /// <returns>העמודות, השורות כ-JSON, וכמה ערכים לא התאימו לסוג ולכן נטענו ריקים.</returns>
    public static (IReadOnlyList<FileColumn> Columns, string Json, int Bad) Convert(FileGrid grid, IReadOnlyList<FieldKind?> kinds)
    {
        if (kinds.Count != grid.Names.Count) throw new ReportException("העמודות של הקובץ השתנו. יש לבחור אותו שוב.");
        var kept = kinds.Index().Where(k => k.Item is not null).Select(k => (k.Index, Kind: k.Item!.Value, Values: new object?[grid.Rows.Count])).ToList();
        if (kept.Count == 0) throw new ReportException("יש לבחור לפחות עמודה אחת.");
        var bad = 0; var columns = new List<FileColumn>();
        foreach (var (i, kind, values) in kept)
        {
            var (scale, length, times) = (0, 0, false);
            for (var r = 0; r < grid.Rows.Count; r++)
            {
                if (grid.Rows[r][i] is not { } v) continue;
                if (!Fits(v, kind)) { bad++; continue; }
                switch (kind)
                {
                    case FieldKind.Integer: values[r] = long.Parse(v, Inv); break;
                    case FieldKind.Decimal: var n = Math.Round(decimal.Parse(v, NumberStyles.Number, Inv), 8); values[r] = n; scale = Math.Max(scale, n.Scale); break;
                    case FieldKind.Date: var d = Date(v)!.Value; values[r] = d; times |= d.TimeOfDay != TimeSpan.Zero; break;
                    case FieldKind.Boolean: values[r] = v.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                    default: values[r] = v; length = Math.Max(length, v.Length); break;
                }
            }
            var (type, declared) = kind switch
            {
                FieldKind.Integer => ("bigint", "bigint"), FieldKind.Decimal => ("decimal", $"decimal(28, {scale})"), FieldKind.Boolean => ("bit", "bit"),
                FieldKind.Date => times ? ("datetime2", "datetime2(0)") : ("date", "date"), _ => ("nvarchar", length <= 400 ? "nvarchar(400)" : length <= 4000 ? "nvarchar(4000)" : "nvarchar(max)"),
            };
            columns.Add(new(grid.Names[i], kind is FieldKind.Integer or FieldKind.Decimal or FieldKind.Boolean or FieldKind.Date ? kind : FieldKind.Text, type, declared));
        }
        var m = new MemoryStream();
        using (var w = new Utf8JsonWriter(m, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartArray();
            for (var r = 0; r < grid.Rows.Count; r++)
            {
                w.WriteStartArray();
                foreach (var (_, _, values) in kept)
                    switch (values[r])
                    {
                        case null: w.WriteNullValue(); break;
                        case long n: w.WriteNumberValue(n); break;
                        case decimal n: w.WriteNumberValue(n); break;
                        case bool b: w.WriteBooleanValue(b); break;
                        case DateTime d: w.WriteStringValue(d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", Inv)); break;
                        case string s: w.WriteStringValue(s); break;
                    }
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }
        return (columns, Encoding.UTF8.GetString(m.ToArray()), bad);
    }

    /// <summary>שאילתה שנכתבה ביד פונה לקובץ כמו לטבלה: [קובץ].[שם]. כאן הוא מוחלף במקור האמיתי, ומתקבלים הקבצים שצריך לשלוח איתה.</summary>
    public static (string Sql, IReadOnlyList<FileRows> Files) Expand(DatabaseSchema schema, string sql)
    {
        var files = new List<FileRows>();
        var text = Reference().Replace(sql, m =>
        {
            var name = m.Groups[1].Value; if (name.StartsWith('[')) name = name[1..^1].Replace("]]", "]");
            if (schema.Tables.FirstOrDefault(t => t.File is not null && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { File: { } file } table) return m.Value;
            if (!files.Contains(file)) files.Add(file);
            // טבלה בלי כינוי נקראת בשמה, אבל לתת-שאילתה חייבים לתת אחד
            return file.Source + (Alone().IsMatch(sql, m.Index + m.Length) ? $" AS {SqlBuilder.Quote(table.Name)}" : "");
        });
        return (text, files);
    }
    [GeneratedRegex(@"(?<![\p{L}\p{N}_@#$\].])(?:\[קובץ\]|קובץ)\s*\.\s*(\[(?:[^\]]|\]\])+\]|[\p{L}\p{N}_]+)(?![\p{L}\p{N}_]|\s*\.)")] private static partial Regex Reference();
    [GeneratedRegex(@"\G\s*($|[),;]|--|/\*|(ON|WHERE|GROUP|ORDER|JOIN|INNER|LEFT|RIGHT|FULL|CROSS|OUTER|UNION|EXCEPT|INTERSECT|HAVING|OPTION|FOR)\b)", RegexOptions.IgnoreCase)] private static partial Regex Alone();
}
