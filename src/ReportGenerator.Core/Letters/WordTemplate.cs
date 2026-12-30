using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ReportGenerator.Core.Letters;

/// <summary>
/// תבנית Word (docx). שדה הוא {{שם}} בטקסט, או שדה מיזוג רגיל של Word (MERGEFIELD). שורת טבלה שיש בה {{שורה:שם}} חוזרת לכל שורת נתונים.
/// </summary>
public sealed partial class WordTemplate
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        Rels = "http://schemas.openxmlformats.org/package/2006/relationships", Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    [GeneratedRegex(@"\{\{([^{}]{1,200})\}\}")] private static partial Regex Marker();
    [GeneratedRegex(@"^\s*MERGEFIELD\s+(?:""([^""]+)""|(\S+))", RegexOptions.IgnoreCase)] private static partial Regex MergeField();

    private readonly Dictionary<string, byte[]> _parts = [];
    private readonly XDocument _document;
    private readonly Dictionary<string, XDocument> _margins = []; // כותרות עליונות ותחתונות

    public WordTemplate(byte[] data)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data)); long total = 0;
            foreach (var e in zip.Entries.Where(e => e.Name.Length > 0))
            {
                if ((total += e.Length) > 200_000_000 || zip.Entries.Count > 5000) throw new ReportException("קובץ ה-Word גדול מדי.");
                using var s = e.Open(); var m = new MemoryStream(); s.CopyTo(m); _parts[e.FullName] = m.ToArray();
            }
            if (!_parts.ContainsKey("word/document.xml")) throw new ReportException("הקובץ אינו מסמך Word בתבנית docx.");
            _document = Read(_parts["word/document.xml"]);
            foreach (var name in _parts.Keys.Where(k => k.StartsWith("word/header") || k.StartsWith("word/footer")).ToList()) _margins[name] = Read(_parts[name]);
            // תמונה מקושרת מהרשת הייתה גורמת לשרת לפנות לכתובת שכתובה בקובץ
            foreach (var (name, bytes) in _parts.Where(p => p.Key.EndsWith(".rels")))
                if (Read(bytes).Descendants(Rels + "Relationship").Any(r => (string?)r.Attribute("TargetMode") == "External" && ((string?)r.Attribute("Type"))?.EndsWith("/hyperlink") != true))
                    throw new ReportException("במסמך יש תמונה או תבנית שמקושרת מקובץ אחר. יש להטמיע אותה במסמך ולהעלות שוב.");
        }
        catch (Exception e) when (e is InvalidDataException or XmlException) { throw new ReportException("הקובץ אינו מסמך Word תקין. קובץ doc ישן יש לשמור קודם כ-docx."); }
        foreach (var d in Texts) Normalize(d);
    }

    private IEnumerable<XDocument> Texts => _margins.Values.Prepend(_document);

    public IReadOnlyList<string> Fields() => Texts.SelectMany(d => d.Descendants(W + "p")).SelectMany(p => Marker().Matches(TextOf(p)).Select(m => m.Groups[1].Value.Trim())).Distinct().ToList();

    private static XDocument Read(byte[] xml)
    {
        using var r = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r, LoadOptions.PreserveWhitespace);
    }

    /// <summary>הופך שדות מיזוג של Word לסימון {{שם}}, כדי שיש דרך אחת למלא.</summary>
    private static void Normalize(XDocument d)
    {
        XElement Run(string name, XElement? format) => new(W + "r", format is null ? null : new XElement(format), new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), "{{" + name + "}}"));
        foreach (var f in d.Descendants(W + "fldSimple").ToList())
            if (Name((string?)f.Attribute(W + "instr")) is { } name) f.ReplaceWith(Run(name, f.Descendants(W + "rPr").FirstOrDefault()));
        foreach (var p in d.Descendants(W + "p").ToList())
        {
            var field = new List<XElement>(); var depth = 0;
            foreach (var r in p.Descendants(W + "r").Where(r => r.Ancestors(W + "p").First() == p).ToList())
            {
                var kinds = r.Elements(W + "fldChar").Select(c => (string?)c.Attribute(W + "fldCharType")).ToList();
                if (kinds.Contains("begin")) { if (depth++ == 0) field.Clear(); }
                if (depth > 0) field.Add(r);
                if (!kinds.Contains("end") || depth == 0 || --depth > 0) continue;
                if (Name(string.Concat(field.Descendants(W + "instrText").Select(t => t.Value))) is not { } name) continue;
                var shown = field.LastOrDefault(x => x.Elements(W + "t").Any()) ?? field[0];
                field[0].AddBeforeSelf(Run(name, shown.Element(W + "rPr"))); foreach (var x in field) x.Remove();
            }
        }
        static string? Name(string? instruction) => MergeField().Match(instruction ?? "") is { Success: true } m ? m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value : null;
    }

    private static List<XElement> TextParts(XElement p) => p.Descendants(W + "t").Where(t => t.Ancestors(W + "p").First() == p).ToList();
    private static string TextOf(XElement p) => string.Concat(TextParts(p).Select(t => t.Value));
    private static IEnumerable<string> FieldsIn(XElement e) => e.Descendants(W + "p").SelectMany(p => Marker().Matches(TextOf(p)).Select(m => m.Groups[1].Value.Trim()));

    private static void Fill(XElement root, LetterData data, Letter letter)
    {
        // הטבלה הפנימית קודם. שורה שיש בתוכה טבלה חוזרת אינה חוזרת בעצמה.
        foreach (var tr in root.Descendants(W + "tr").Reverse().ToList())
        {
            if (!FieldsIn(tr).Any(LetterData.IsRow)) continue;
            for (var i = 0; i < letter.Rows.Count; i++) { var copy = new XElement(tr); Replace(copy, data, letter, i); tr.AddBeforeSelf(copy); }
            var table = tr.Parent; tr.Remove();
            if (table is not null && !table.Elements(W + "tr").Any()) table.Remove();
        }
        Replace(root, data, letter, 0);
    }

    /// <summary>ב-Word סימון אחד יכול להתחלק לכמה חלקי טקסט, ולכן ההחלפה עובדת על הפסקה כולה.</summary>
    private static void Replace(XElement root, LetterData data, Letter letter, int row)
    {
        foreach (var p in root.DescendantsAndSelf(W + "p").ToList())
        {
            var parts = TextParts(p); var text = string.Concat(parts.Select(t => t.Value));
            foreach (var m in Marker().Matches(text).Reverse())
            {
                var value = data.Text(m.Groups[1].Value.Trim(), letter, row); var at = 0; var placed = false;
                foreach (var t in parts)
                {
                    var (start, end) = (at, at + t.Value.Length); at = end;
                    var (from, to) = (Math.Max(start, m.Index), Math.Min(end, m.Index + m.Length)); if (from >= to) continue;
                    t.Value = t.Value[..(from - start)] + (placed ? "" : value) + t.Value[(to - start)..]; placed = true;
                    t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                }
            }
            foreach (var t in parts.Where(t => t.Value.AsSpan().ContainsAny('\n', '\t') || t.Value.Any(c => !XmlConvert.IsXmlChar(c))).ToList())
            {
                var pieces = new List<XElement>(); var b = new StringBuilder();
                void Flush() { if (b.Length > 0) pieces.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), b.ToString())); b.Clear(); }
                for (var i = 0; i < t.Value.Length; i++)
                {
                    var c = t.Value[i];
                    if (c == '\n') { Flush(); pieces.Add(new XElement(W + "br")); } else if (c == '\t') { Flush(); pieces.Add(new XElement(W + "tab")); }
                    else if (char.IsHighSurrogate(c) && i + 1 < t.Value.Length && char.IsLowSurrogate(t.Value[i + 1])) b.Append(c).Append(t.Value[++i]); else if (XmlConvert.IsXmlChar(c)) b.Append(c);
                }
                Flush(); t.ReplaceWith(pieces);
            }
        }
    }

    public byte[] Create(LetterData data, Letter letter) => Combine(data, [letter]);

    /// <summary>כל המכתבים במסמך אחד. כל מכתב הוא מקטע נפרד: הוא מתחיל בעמוד חדש, והמספור בו מתחיל מ-1.</summary>
    public byte[] Combine(LetterData data, IReadOnlyList<Letter> letters)
    {
        var parts = new Dictionary<string, byte[]>(_parts); var body = _document.Root!.Element(W + "body")!; var result = new XDocument(_document); var target = result.Root!.Element(W + "body")!; target.RemoveNodes();
        var margins = _margins.Where(m => m.Value.Descendants(W + "p").Any(p => Marker().IsMatch(TextOf(p)))).ToList();
        var rels = Read(parts["word/_rels/document.xml.rels"]); var types = Read(parts["[Content_Types].xml"]); var drawing = 1;
        foreach (var (n, letter) in letters.Index())
        {
            var copy = new XElement(body); Fill(copy, data, letter);
            // כותרת עליונה או תחתונה שיש בה שדות צריכה עותק לכל מכתב
            foreach (var (name, source) in margins)
            {
                var filled = new XDocument(source); Fill(filled.Root!, data, letter); var target2 = n == 0 ? name : name.Replace(".xml", $"_{n + 1}.xml"); parts[target2] = Bytes(filled); if (n == 0) continue;
                var own = name.Replace("word/", "word/_rels/") + ".rels"; if (parts.TryGetValue(own, out var links)) parts[target2.Replace("word/", "word/_rels/") + ".rels"] = links;
                var type = types.Root!.Elements(Types + "Override").First(o => (string?)o.Attribute("PartName") == "/" + name); types.Root.Add(new XElement(type.Name, new XAttribute("PartName", "/" + target2), type.Attribute("ContentType")!));
                foreach (var rel in rels.Root!.Elements(Rels + "Relationship").Where(r => ((string?)r.Attribute("Target"))?.TrimStart('/').Replace("word/", "") == name["word/".Length..]).ToList())
                {
                    var id = $"{(string?)rel.Attribute("Id")}L{n + 1}"; var link = new XElement(rel); link.SetAttributeValue("Id", id); link.SetAttributeValue("Target", target2["word/".Length..]); rels.Root.Add(link);
                    foreach (var a in copy.Descendants(W + "sectPr").Elements().Attributes(R + "id").Where(a => a.Value == (string?)rel.Attribute("Id"))) a.Value = id;
                }
            }
            // מזהים חייבים להיות ייחודיים במסמך, וסימניות כפולות מיותרות
            foreach (var d in copy.Descendants().Where(e => e.Name.LocalName == "docPr")) d.SetAttributeValue("id", drawing++);
            if (n > 0) copy.Descendants().Where(e => e.Name == W + "bookmarkStart" || e.Name == W + "bookmarkEnd").Remove();

            var section = copy.Element(W + "sectPr") ?? new XElement(W + "sectPr"); section.Remove();
            if (letters.Count > 1)
            {
                var numbering = section.Element(W + "pgNumType"); if (numbering is null) Insert(section, numbering = new XElement(W + "pgNumType")); numbering.SetAttributeValue(W + "start", 1);
                section.Elements(W + "type").Remove();
            }
            target.Add(copy.Nodes());
            if (n == letters.Count - 1) { target.Add(section); continue; }
            var last = target.Elements().LastOrDefault();
            if (last?.Name != W + "p" || last.Element(W + "pPr")?.Element(W + "sectPr") is not null) target.Add(last = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "before", 0), new XAttribute(W + "after", 0), new XAttribute(W + "line", 20), new XAttribute(W + "lineRule", "exact")))));
            var format = last.Element(W + "pPr"); if (format is null) last.AddFirst(format = new XElement(W + "pPr"));
            if (format.Element(W + "pPrChange") is { } change) change.AddBeforeSelf(section); else format.Add(section);
        }
        parts["word/document.xml"] = Bytes(result); parts["word/_rels/document.xml.rels"] = Bytes(rels); parts["[Content_Types].xml"] = Bytes(types);
        return Zip(parts);

        // הסדר של ההגדרות במקטע קבוע בתקן
        static void Insert(XElement section, XElement item)
        {
            string[] before = ["headerReference", "footerReference", "footnotePr", "endnotePr", "type", "pgSz", "pgMar", "paperSrc", "pgBorders", "lnNumType"];
            if (section.Elements().LastOrDefault(e => before.Contains(e.Name.LocalName)) is { } after) after.AddAfterSelf(item); else section.AddFirst(item);
        }
    }

    private static byte[] Bytes(XDocument d) { var m = new MemoryStream(); using (var w = XmlWriter.Create(m, new XmlWriterSettings { Encoding = new UTF8Encoding(false) })) d.Save(w); return m.ToArray(); }

    internal static byte[] Zip(IReadOnlyDictionary<string, byte[]> parts)
    {
        var m = new MemoryStream();
        using (var zip = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var (name, bytes) in parts.OrderByDescending(p => p.Key == "[Content_Types].xml")) { using var s = zip.CreateEntry(name).Open(); s.Write(bytes); }
        return m.ToArray();
    }
}

/// <param name="Totals">שדות מהטבלה שמסוכמים בשורה האחרונה שלה.</param>
public sealed record LetterDraft(string? Title, string Opening, IReadOnlyList<string>? TableFields, IReadOnlyList<string>? Totals, string? Closing);

/// <summary>בונה תבנית Word ראשונה מתוך טקסט ושדות שנבחרו במסך. אחר כך אפשר לעצב אותה ב-Word.</summary>
public static class WordBuilder
{
    public static byte[] Build(LetterDraft draft)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XElement Run(string text, bool bold, int size) => new(w + "r", new XElement(w + "rPr", bold ? new XElement(w + "b") : null, bold ? new XElement(w + "bCs") : null, new XElement(w + "sz", new XAttribute(w + "val", size * 2)), new XElement(w + "szCs", new XAttribute(w + "val", size * 2)), new XElement(w + "rtl")),
            new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));
        XElement Paragraph(string text, bool bold = false, int size = 12, string? align = null, int after = 120) => new(w + "p", new XElement(w + "pPr", new XElement(w + "bidi"), new XElement(w + "spacing", new XAttribute(w + "after", after)), align is null ? null : new XElement(w + "jc", new XAttribute(w + "val", align))), Run(Clean(text), bold, size));
        IEnumerable<XElement> Text(string? text) => (text ?? "").Replace("\r\n", "\n").TrimEnd().Split('\n').Select(l => Paragraph(l));

        var body = new XElement(w + "body"); if (!string.IsNullOrWhiteSpace(draft.Title)) body.Add(Paragraph(draft.Title.Trim(), true, 16, "center", 240));
        body.Add(Text(draft.Opening));
        if (draft.TableFields is { Count: > 0 } fields)
        {
            if (fields.Count > 20) throw new ReportException("אפשר עד 20 עמודות בטבלה.");
            var width = 9000 / fields.Count;
            XElement Cell(string text, bool bold, string? fill) => new(w + "tc", new XElement(w + "tcPr", new XElement(w + "tcW", new XAttribute(w + "w", width), new XAttribute(w + "type", "dxa")), fill is null ? null : new XElement(w + "shd", new XAttribute(w + "val", "clear"), new XAttribute(w + "color", "auto"), new XAttribute(w + "fill", fill))), Paragraph(text, bold, 11, null, 40));
            var border = new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(b => new XElement(w + b, new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 4), new XAttribute(w + "space", 0), new XAttribute(w + "color", "9AA5AB")));
            var totals = (draft.Totals ?? []).ToHashSet();
            body.Add(new XElement(w + "tbl", new XElement(w + "tblPr", new XElement(w + "bidiVisual"), new XElement(w + "tblW", new XAttribute(w + "w", 9000), new XAttribute(w + "type", "dxa")), new XElement(w + "tblBorders", border)), new XElement(w + "tblGrid", fields.Select(_ => new XElement(w + "gridCol", new XAttribute(w + "w", width)))),
                new XElement(w + "tr", new XElement(w + "trPr", new XElement(w + "cantSplit"), new XElement(w + "tblHeader")), fields.Select(f => Cell(f, true, "E3ECF4"))),
                new XElement(w + "tr", new XElement(w + "trPr", new XElement(w + "cantSplit")), fields.Select(f => Cell("{{" + LetterData.RowPrefix + ":" + f + "}}", false, null))),
                totals.Count == 0 ? null : new XElement(w + "tr", fields.Select((f, i) => Cell(totals.Contains(f) ? "{{סכום:" + f + "}}" : i == 0 ? "סה״כ" : "", true, "F4F6F7")))), Paragraph(""));
        }
        body.Add(Text(draft.Closing));
        body.Add(new XElement(w + "sectPr", new XElement(w + "pgSz", new XAttribute(w + "w", 11906), new XAttribute(w + "h", 16838)), new XElement(w + "pgMar", new XAttribute(w + "top", 1440), new XAttribute(w + "right", 1440), new XAttribute(w + "bottom", 1440), new XAttribute(w + "left", 1440), new XAttribute(w + "header", 708), new XAttribute(w + "footer", 708), new XAttribute(w + "gutter", 0)), new XElement(w + "bidi")));

        static byte[] X(string xml) => Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" + xml);
        return WordTemplate.Zip(new Dictionary<string, byte[]>
        {
            ["[Content_Types].xml"] = X("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/></Types>"""),
            ["_rels/.rels"] = X("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>"""),
            ["word/_rels/document.xml.rels"] = X("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>"""),
            ["word/styles.xml"] = X("""<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Arial" w:hAnsi="Arial" w:cs="Arial"/><w:sz w:val="24"/><w:szCs w:val="24"/><w:lang w:val="he-IL" w:bidi="he-IL"/></w:rPr></w:rPrDefault></w:docDefaults><w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style></w:styles>"""),
            ["word/document.xml"] = Encoding.UTF8.GetBytes(new XDocument(new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w.NamespaceName), body)).ToString(SaveOptions.DisableFormatting)),
        });
        static string Clean(string s) => string.Concat(s.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)));
    }
}
