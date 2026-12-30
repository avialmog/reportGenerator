using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ReportGenerator.Core.Letters;

/// <summary>כותב קובץ PDF חדש, ומעתיק אליו דפים מקבצים אחרים. כך גם מחברים כמה קבצים לאחד.</summary>
public sealed class PdfWriter
{
    private readonly List<object?> _objects = [null]; // המספור מתחיל ב-1
    private readonly List<object?> _pages = [];
    private readonly Dictionary<PdfFile, Dictionary<int, PdfRef>> _copied = new(ReferenceEqualityComparer.Instance as IEqualityComparer<PdfFile>);
    private readonly PdfRef _root;

    public PdfWriter() => _root = Add(new PdfDict { ["Type"] = new PdfName("Pages") });
    public int PageCount => _pages.Count;

    public PdfRef Add(object? value) { _objects.Add(value); return new PdfRef(_objects.Count - 1); }
    public void Set(PdfRef r, object? value) => _objects[r.Number] = value;

    public static PdfStream Compress(byte[] content, PdfDict? dict = null)
    {
        var o = new MemoryStream(); using (var z = new ZLibStream(o, CompressionLevel.Optimal, true)) z.Write(content);
        return new PdfStream(new PdfDict(dict ?? []) { ["Filter"] = new PdfName("FlateDecode") }, o.ToArray());
    }

    /// <param name="overlay">תוכן שנכתב מעל הדף, והמשאבים שהוא צריך לפי סוג (Font, XObject).</param>
    public void AddPage(PdfFile source, PdfDict page, byte[]? overlay = null, Dictionary<string, PdfDict>? resources = null)
    {
        var copy = new PdfDict { ["Type"] = new PdfName("Page"), ["Parent"] = _root };
        foreach (var key in new[] { "MediaBox", "CropBox", "BleedBox", "TrimBox", "ArtBox", "Rotate", "UserUnit", "Group", "Resources" })
            if (page.TryGetValue(key, out var v)) copy[key] = Copy(source, v, 0);

        var contents = source.Resolve(page.GetValueOrDefault("Contents")) switch { List<object?> l => l, PdfStream => [page["Contents"]], _ => new List<object?>() };
        var parts = contents.Select(c => Copy(source, c, 0)).ToList();
        if (overlay is not null)
        {
            // הדף המקורי נעטף, כדי שהגדרות שהוא השאיר פתוחות לא יזיזו את מה שנכתב מעליו
            parts.Insert(0, Add(new PdfStream([], "q\n"u8.ToArray()))); parts.Add(Add(Compress([.. "\nQ\n"u8, .. overlay])));
            var own = new PdfDict(source.Dict(page.GetValueOrDefault("Resources")) is { } r ? (PdfDict)Copy(source, r, 0)! : []);
            foreach (var (kind, items) in resources ?? [])
            {
                var merged = new PdfDict(own.GetValueOrDefault(kind) switch { PdfDict d => d, PdfRef x when _objects[x.Number] is PdfDict d => d, _ => [] });
                foreach (var (k, v) in items) merged[k] = v;
                own[kind] = merged;
            }
            copy["Resources"] = own;
        }
        copy["Contents"] = parts;

        // נשמרים רק קישורים לאתרים. קישור לדף אחר היה גורר איתו את כל הקובץ המקורי.
        var links = (source.Array(page.GetValueOrDefault("Annots")) ?? []).Select(source.Dict).Where(a => a is not null && source.Name(a.GetValueOrDefault("Subtype")) == "Link" && source.Dict(a.GetValueOrDefault("A")) is { } action && source.Name(action.GetValueOrDefault("S")) == "URI")
            .Select(a => (object?)Add(new PdfDict { ["Type"] = new PdfName("Annot"), ["Subtype"] = new PdfName("Link"), ["Rect"] = Copy(source, a!.GetValueOrDefault("Rect"), 0), ["Border"] = new List<object?> { new PdfNumber("0"), new PdfNumber("0"), new PdfNumber("0") }, ["A"] = new PdfDict { ["S"] = new PdfName("URI"), ["URI"] = Copy(source, source.Dict(a!["A"])!.GetValueOrDefault("URI"), 0) } })).ToList();
        if (links.Count > 0) copy["Annots"] = links;
        _pages.Add(Add(copy));
    }

    public void AddPages(PdfFile source) { foreach (var p in source.Pages()) AddPage(source, p); }

    /// <summary>מעתיק ערך עם כל מה שהוא מפנה אליו. אובייקט משותף, כמו גופן, מועתק פעם אחת.</summary>
    public object? Copy(PdfFile source, object? value, int depth)
    {
        if (depth > 200) return null;
        switch (value)
        {
            case PdfRef r:
                if (!_copied.TryGetValue(source, out var map)) _copied[source] = map = [];
                if (map.TryGetValue(r.Number, out var known)) return known;
                var target = map[r.Number] = Add(null); // נרשם לפני ההעתקה, כי הפניות יכולות להיות מעגליות
                Set(target, Copy(source, source.Resolve(r), depth + 1));
                return target;
            case PdfDict d:
                // עץ הדפים לא מועתק דרך הפניות צדדיות
                if (depth > 0 && source.Name(d.GetValueOrDefault("Type")) is "Page" or "Pages" or "Catalog" && source.Name(d.GetValueOrDefault("Type")) is not null) return null;
                var copy = new PdfDict(); foreach (var (k, v) in d) if (k != "StructParent" && k != "StructParents") copy[k] = Copy(source, v, depth + 1);
                return copy;
            case List<object?> l: return l.Select(x => Copy(source, x, depth + 1)).ToList();
            case PdfStream s: return new PdfStream((PdfDict)Copy(source, s.Dict, depth + 1)!, s.Raw);
            default: return value;
        }
    }

    public void Write(Stream output)
    {
        if (_pages.Count == 0) throw new ReportException("אין דפים לכתוב.");
        _objects[_root.Number] = new PdfDict { ["Type"] = new PdfName("Pages"), ["Kids"] = _pages, ["Count"] = new PdfNumber($"{_pages.Count}") };
        var catalog = Add(new PdfDict { ["Type"] = new PdfName("Catalog"), ["Pages"] = _root });
        long position = 0; var offsets = new long[_objects.Count];
        void Put(byte[] b) { output.Write(b); position += b.Length; }
        Put([.. "%PDF-1.7\n%"u8, 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        for (var i = 1; i < _objects.Count; i++)
        {
            offsets[i] = position; var b = new MemoryStream();
            b.Write(Encoding.ASCII.GetBytes($"{i} 0 obj\n")); Encode(b, _objects[i]); b.Write("\nendobj\n"u8); Put(b.ToArray());
        }
        var start = position; var x = new StringBuilder($"xref\n0 {_objects.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < _objects.Count; i++) x.Append(offsets[i].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        x.Append($"trailer\n<</Size {_objects.Count}/Root {catalog.Number} 0 R>>\nstartxref\n{start}\n%%EOF\n");
        Put(Encoding.ASCII.GetBytes(x.ToString()));
    }

    private static void Encode(MemoryStream o, object? value)
    {
        void Text(string s) => o.Write(Encoding.Latin1.GetBytes(s));
        switch (value)
        {
            case null: Text("null"); break;
            case bool b: Text(b ? "true" : "false"); break;
            case PdfNumber n: Text(n.Raw); break;
            case PdfRef r: Text($"{r.Number} 0 R"); break;
            case PdfName n: Text("/"); foreach (var c in n.Value) Text(c is > ' ' and < (char)127 && !"()<>[]{}/%#".Contains(c) ? c.ToString() : $"#{(int)c & 255:X2}"); break;
            case PdfString s: Text("<" + Convert.ToHexString(s.Bytes) + ">"); break;
            case List<object?> l: Text("["); foreach (var (i, v) in l.Index()) { if (i > 0) Text(" "); Encode(o, v); } Text("]"); break;
            case PdfDict d: Text("<<"); foreach (var (k, v) in d) { Encode(o, new PdfName(k)); Text(" "); Encode(o, v); } Text(">>"); break;
            case PdfStream s: Encode(o, new PdfDict(s.Dict) { ["Length"] = new PdfNumber($"{s.Raw.Length}") }); Text("\nstream\n"); o.Write(s.Raw); Text("\nendstream"); break;
            default: throw new InvalidOperationException(value.GetType().Name);
        }
    }
}
