using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ReportGenerator.Core.Letters;

public sealed record PdfName(string Value);
public sealed record PdfRef(int Number);
/// <summary>מספר כמו שנכתב בקובץ, כדי שהעתקה לא תשנה אותו.</summary>
public sealed record PdfNumber(string Raw) { public double Value => double.TryParse(Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0; }
public sealed class PdfString(byte[] bytes)
{
    public byte[] Bytes => bytes;
    public string Text => bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2) : bytes is [0xEF, 0xBB, 0xBF, ..] ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.Latin1.GetString(bytes);
}
public sealed class PdfDict : Dictionary<string, object?>
{
    public PdfDict() { }
    public PdfDict(PdfDict other) : base(other) { }
}
public sealed class PdfStream(PdfDict dict, byte[] raw) { public PdfDict Dict => dict; public byte[] Raw => raw; }

/// <summary>קורא קובץ PDF: טבלאות הפניות רגילות ודחוסות, אובייקטים דחוסים, וגם קבצים שטבלת ההפניות שלהם פגומה.</summary>
public sealed class PdfFile
{
    private const int MaxDepth = 100;
    private readonly byte[] _data;
    private readonly Dictionary<int, (long Offset, int InStream)> _index = []; // InStream: מספר האובייקט המכיל, או 0
    private readonly Dictionary<int, object?> _objects = [];
    private readonly Dictionary<int, Dictionary<int, object?>> _containers = [];
    private readonly HashSet<int> _loading = [];
    public PdfDict Trailer { get; private set; } = [];

    public PdfFile(byte[] data)
    {
        _data = data;
        if (data.AsSpan(0, Math.Min(1024, data.Length)).IndexOf("%PDF-"u8) < 0) throw new ReportException("הקובץ אינו קובץ PDF.");
        try { ReadIndex(); } catch (Exception e) when (e is FormatException or IndexOutOfRangeException or InvalidDataException or ArgumentException or OverflowException or KeyNotFoundException) { _index.Clear(); Trailer = []; }
        if (Resolve(Trailer.GetValueOrDefault("Root")) is not PdfDict root || Resolve(root.GetValueOrDefault("Pages")) is not PdfDict) Rebuild();
        if (Trailer.ContainsKey("Encrypt")) throw new ReportException("קובץ ה-PDF מוגן בסיסמה או בהרשאות. יש לשמור אותו בלי הגנה ולהעלות שוב.");
        if (Resolve(Trailer.GetValueOrDefault("Root")) is not PdfDict) throw new ReportException("קובץ ה-PDF פגום.");
    }

    public PdfDict Root => (PdfDict)Resolve(Trailer["Root"])!;

    public object? Resolve(object? value)
    {
        for (var i = 0; value is PdfRef r; i++) { if (i > 20) return null; value = Load(r.Number); }
        return value;
    }

    public PdfDict? Dict(object? value) => Resolve(value) switch { PdfDict d => d, PdfStream s => s.Dict, _ => null };
    public List<object?>? Array(object? value) => Resolve(value) as List<object?>;
    public double Number(object? value, double fallback = 0) => Resolve(value) is PdfNumber n ? n.Value : fallback;
    public string? Name(object? value) => (Resolve(value) as PdfName)?.Value;
    public string? Text(object? value) => (Resolve(value) as PdfString)?.Text;

    /// <summary>הדפים לפי הסדר, עם ההגדרות שהם יורשים מהדפים שמעליהם.</summary>
    public List<PdfDict> Pages()
    {
        var pages = new List<PdfDict>(); var seen = new HashSet<PdfDict>(ReferenceEqualityComparer.Instance);
        void Walk(object? node, PdfDict inherited, int depth)
        {
            if (Resolve(node) is not PdfDict d || depth > MaxDepth || !seen.Add(d)) return;
            var next = new PdfDict(inherited);
            foreach (var key in new[] { "Resources", "MediaBox", "CropBox", "Rotate" }) if (d.TryGetValue(key, out var v)) next[key] = v;
            if (Array(d.GetValueOrDefault("Kids")) is { } kids) { foreach (var k in kids) Walk(k, next, depth + 1); return; }
            var page = new PdfDict(d); foreach (var (k, v) in next) page[k] = v;
            pages.Add(page);
        }
        Walk(Root.GetValueOrDefault("Pages"), [], 0);
        return pages.Count > 0 ? pages : throw new ReportException("בקובץ ה-PDF אין דפים.");
    }

    private object? Load(int number)
    {
        if (_objects.TryGetValue(number, out var known)) return known;
        if (!_index.TryGetValue(number, out var place) || !_loading.Add(number)) return null;
        object? value = null;
        try
        {
            if (place.InStream > 0) value = Container(place.InStream).GetValueOrDefault(number);
            else
            {
                var p = new Parser(_data, (int)place.Offset, this);
                p.Integer(); p.Integer(); p.Keyword("obj");
                value = p.Value(allowStream: true);
            }
        }
        catch (Exception e) when (e is FormatException or IndexOutOfRangeException or InvalidDataException or ArgumentException) { }
        finally { _loading.Remove(number); }
        return _objects[number] = value;
    }

    private Dictionary<int, object?> Container(int number)
    {
        if (_containers.TryGetValue(number, out var known)) return known;
        var result = _containers[number] = [];
        if (Load(number) is not PdfStream s) return result;
        var bytes = Decode(s); var (n, first) = ((int)Number(s.Dict.GetValueOrDefault("N")), (int)Number(s.Dict.GetValueOrDefault("First")));
        var head = new Parser(bytes, 0, this); var places = new List<(int, int)>();
        for (var i = 0; i < n; i++) places.Add((head.Integer(), head.Integer()));
        foreach (var (id, offset) in places) result[id] = new Parser(bytes, first + offset, this).Value(false);
        return result;
    }

    /// <summary>מפענח תוכן דחוס. מוחזר null כשהדחיסה לא נתמכת.</summary>
    public byte[] Decode(PdfStream s)
    {
        var filter = Resolve(s.Dict.GetValueOrDefault("Filter")) switch { PdfName n => [n.Value], List<object?> l => l.Select(Name).ToList(), _ => new List<string?>() };
        if (filter.Count == 0) return s.Raw;
        if (filter is not ["FlateDecode"]) throw new InvalidDataException("דחיסה לא נתמכת");
        using var z = new ZLibStream(new MemoryStream(s.Raw), CompressionMode.Decompress); var o = new MemoryStream();
        var buffer = new byte[81920]; int read;
        try { while ((read = z.Read(buffer)) > 0) { o.Write(buffer, 0, read); if (o.Length > 200_000_000) throw new ReportException("קובץ ה-PDF גדול מדי."); } }
        catch (InvalidDataException) when (o.Length > 0) { } // סוף קטוע: משתמשים במה שנפתח
        var parms = Resolve(s.Dict.GetValueOrDefault("DecodeParms")); if (parms is List<object?> pl) parms = pl.Count > 0 ? Resolve(pl[0]) : null;
        return parms is PdfDict d && Number(d.GetValueOrDefault("Predictor"), 1) >= 10 ? Unpredict(o.ToArray(), d) : o.ToArray();
    }

    private byte[] Unpredict(byte[] data, PdfDict d)
    {
        var bpp = Math.Max(1, (int)(Number(d.GetValueOrDefault("Colors"), 1) * Number(d.GetValueOrDefault("BitsPerComponent"), 8) / 8));
        var row = (int)Math.Ceiling(Number(d.GetValueOrDefault("Columns"), 1) * Number(d.GetValueOrDefault("Colors"), 1) * Number(d.GetValueOrDefault("BitsPerComponent"), 8) / 8);
        var output = new byte[data.Length / (row + 1) * row]; var previous = new byte[row];
        for (int i = 0, o = 0; o + row <= output.Length; i += row + 1, o += row)
        {
            var current = data.AsSpan(i + 1, row).ToArray();
            for (var x = 0; x < row; x++)
            {
                int a = x >= bpp ? current[x - bpp] : 0, b = previous[x], c = x >= bpp ? previous[x - bpp] : 0;
                int Paeth() { int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c); return pa <= pb && pa <= pc ? a : pb <= pc ? b : c; }
                current[x] += (byte)(data[i] switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(), _ => 0 });
            }
            current.CopyTo(output, o); previous = current;
        }
        return output;
    }

    private void ReadIndex()
    {
        var tail = _data.AsSpan().LastIndexOf("startxref"u8);
        if (tail < 0) throw new FormatException();
        var p = new Parser(_data, tail + 9, this); var next = (long)p.Integer(); var seen = new HashSet<long>();
        var queue = new Queue<long>([next]);
        while (queue.TryDequeue(out var at))
        {
            if (at < 0 || at >= _data.Length || !seen.Add(at)) continue;
            p = new Parser(_data, (int)at, this); PdfDict trailer;
            if (p.TryKeyword("xref"))
            {
                while (!p.TryKeyword("trailer"))
                {
                    var (start, count) = (p.Integer(), p.Integer());
                    for (var i = 0; i < count; i++)
                    {
                        var offset = p.Integer(); p.Integer();
                        if (p.TryKeyword("n")) _index.TryAdd(start + i, (offset, 0)); else { p.Keyword("f"); _index.TryAdd(start + i, (-1, 0)); }
                    }
                }
                trailer = (PdfDict)p.Value(false)!;
                if (trailer.GetValueOrDefault("XRefStm") is PdfNumber hybrid) queue.Enqueue((long)hybrid.Value);
            }
            else
            {
                p.Integer(); p.Integer(); p.Keyword("obj");
                var s = (PdfStream)p.Value(true)!; trailer = s.Dict; var bytes = Decode(s);
                var w = Array(trailer["W"])!.Select(x => (int)Number(x)).ToArray();
                var ranges = Array(trailer.GetValueOrDefault("Index"))?.Select(x => (int)Number(x)).ToArray() ?? [0, (int)Number(trailer["Size"])];
                var at2 = 0;
                long Field(int width) { long v = 0; for (var i = 0; i < width; i++) v = v << 8 | bytes[at2++]; return v; }
                for (var r = 0; r + 1 < ranges.Length; r += 2)
                    for (var i = 0; i < ranges[r + 1] && at2 + w.Sum() <= bytes.Length; i++)
                    {
                        var type = w[0] == 0 ? 1 : Field(w[0]); var (a, _) = (Field(w[1]), Field(w[2]));
                        _index.TryAdd(ranges[r] + i, type switch { 1 => (a, 0), 2 => (0, (int)a), _ => (-1, 0) });
                    }
            }
            foreach (var (k, v) in trailer) Trailer.TryAdd(k, v);
            if (trailer.GetValueOrDefault("Prev") is PdfNumber prev) queue.Enqueue((long)prev.Value);
        }
        foreach (var free in _index.Where(x => x.Value.Offset < 0).Select(x => x.Key).ToList()) _index.Remove(free);
    }

    /// <summary>טבלת הפניות פגומה: מוצאים את האובייקטים בסריקה של הקובץ.</summary>
    private void Rebuild()
    {
        _index.Clear(); _objects.Clear(); _containers.Clear(); Trailer = [];
        var span = _data.AsSpan();
        for (var at = 0; ;)
        {
            var i = span[at..].IndexOf(" obj"u8); if (i < 0) break;
            i += at; at = i + 4;
            var j = i - 1; while (j >= 0 && char.IsAsciiDigit((char)_data[j])) j--; if (j == i - 1 || j < 1 || _data[j] != ' ') continue;
            var k = j - 1; while (k >= 0 && char.IsAsciiDigit((char)_data[k])) k--; if (k == j - 1 || j - k > 10) continue;
            _index[int.Parse(Encoding.ASCII.GetString(_data, k + 1, j - k - 1))] = (k + 1, 0);
        }
        foreach (var number in _index.Keys.ToList())
        {
            if (Load(number) is not PdfStream s) { if (_objects[number] is PdfDict d && Name(d.GetValueOrDefault("Type")) == "Catalog") Trailer["Root"] = new PdfRef(number); continue; }
            if (Name(s.Dict.GetValueOrDefault("Type")) == "ObjStm")
                try { foreach (var id in Container(number).Keys) { _index.TryAdd(id, (0, number)); if (Container(number)[id] is PdfDict c && Name(c.GetValueOrDefault("Type")) == "Catalog") Trailer["Root"] = new PdfRef(id); } } catch (InvalidDataException) { }
            if (s.Dict.TryGetValue("Encrypt", out var e)) Trailer["Encrypt"] = e;
        }
        for (var t = span.LastIndexOf("trailer"u8); t >= 0; t = -1)
            try { if (new Parser(_data, t + 7, this).Value(false) is PdfDict d && d.TryGetValue("Encrypt", out var e)) Trailer["Encrypt"] = e; } catch (FormatException) { }
    }

    private sealed class Parser(byte[] data, int at, PdfFile file)
    {
        private int _at = at, _depth;

        private void Space()
        {
            for (; _at < data.Length; _at++)
            {
                if (data[_at] == '%') { while (_at < data.Length && data[_at] is not ((byte)'\r' or (byte)'\n')) _at++; _at--; }
                else if (data[_at] is not (0 or 9 or 10 or 12 or 13 or 32)) return;
            }
        }
        private static bool Regular(byte b) => b is not (0 or 9 or 10 or 12 or 13 or 32) && "()<>[]{}/%"u8.IndexOf(b) < 0;
        private string Word() { Space(); var s = _at; while (_at < data.Length && Regular(data[_at])) _at++; return Encoding.Latin1.GetString(data, s, _at - s); }
        public int Integer() => int.TryParse(Word(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? i : throw new FormatException();
        public void Keyword(string k) { if (!TryKeyword(k)) throw new FormatException(k); }
        public bool TryKeyword(string k)
        {
            Space();
            if (_at + k.Length > data.Length) return false;
            for (var i = 0; i < k.Length; i++) if (data[_at + i] != k[i]) return false;
            _at += k.Length; return true;
        }

        public object? Value(bool allowStream)
        {
            if (++_depth > MaxDepth) throw new FormatException();
            try
            {
                Space(); var c = (char)data[_at];
                if (c == '/') { _at++; return new PdfName(NameText()); }
                if (c == '(') return Literal();
                if (c == '[') { _at++; var list = new List<object?>(); for (Space(); data[_at] != ']'; Space()) list.Add(Value(false)); _at++; return list; }
                if (c == '<' && data[_at + 1] != '<') return Hex();
                if (c == '<')
                {
                    _at += 2; var d = new PdfDict();
                    for (Space(); data[_at] != '>'; Space()) { if (data[_at] != '/') throw new FormatException(); _at++; var key = NameText(); d[key] = Value(false); }
                    _at += 2;
                    return allowStream && TryKeyword("stream") ? Stream(d) : d;
                }
                var start = _at; var w = Word();
                if (w.Length == 0) throw new FormatException();
                if (w is "true" or "false") return w == "true";
                if (w == "null") return null;
                if (!"+-.0123456789".Contains(w[0])) throw new FormatException(w);
                // "12 0 R" הוא הפניה
                if (char.IsAsciiDigit(w[0]) && int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    var save = _at; var g = Word();
                    if (g.Length > 0 && g.All(char.IsAsciiDigit) && Word() == "R") return new PdfRef(number);
                    _at = save;
                }
                return new PdfNumber(w);
            }
            finally { _depth--; }
        }

        private string NameText()
        {
            var b = new StringBuilder();
            for (; _at < data.Length && Regular(data[_at]); _at++)
                if (data[_at] == '#' && _at + 2 < data.Length && char.IsAsciiHexDigit((char)data[_at + 1]) && char.IsAsciiHexDigit((char)data[_at + 2])) { b.Append((char)Convert.ToByte(Encoding.ASCII.GetString(data, _at + 1, 2), 16)); _at += 2; }
                else b.Append((char)data[_at]);
            return b.ToString();
        }

        private PdfString Hex()
        {
            var digits = new StringBuilder(); for (_at++; data[_at] != '>'; _at++) if (char.IsAsciiHexDigit((char)data[_at])) digits.Append((char)data[_at]);
            _at++; if (digits.Length % 2 == 1) digits.Append('0');
            return new PdfString(Convert.FromHexString(digits.ToString()));
        }

        private PdfString Literal()
        {
            var o = new MemoryStream(); var depth = 1;
            for (_at++; ; _at++)
            {
                var c = data[_at];
                if (c == '(') depth++; else if (c == ')' && --depth == 0) { _at++; return new PdfString(o.ToArray()); }
                if (c != '\\') { o.WriteByte(c); continue; }
                c = data[++_at];
                if (c is >= (byte)'0' and <= (byte)'7')
                {
                    var v = 0; for (var i = 0; i < 3 && data[_at] is >= (byte)'0' and <= (byte)'7'; i++) v = v * 8 + data[_at++] - '0';
                    _at--; o.WriteByte((byte)v); continue;
                }
                if (c == '\r') { if (data[_at + 1] == '\n') _at++; continue; }
                if (c == '\n') continue;
                o.WriteByte(c switch { (byte)'n' => 10, (byte)'r' => 13, (byte)'t' => 9, (byte)'b' => 8, (byte)'f' => 12, _ => c });
            }
        }

        private PdfStream Stream(PdfDict d)
        {
            if (data[_at] == '\r') _at++; if (data[_at] == '\n') _at++;
            var length = (int)file.Number(d.GetValueOrDefault("Length"), -1);
            var good = length >= 0 && _at + length <= data.Length;
            if (good) { var check = new Parser(data, _at + length, file); good = check.TryKeyword("endstream"); }
            if (!good) // האורך שגוי, מחפשים את הסוף
            {
                var end = data.AsSpan(_at).IndexOf("endstream"u8); if (end < 0) throw new FormatException();
                length = end; if (length > 0 && data[_at + length - 1] == '\n') length--; if (length > 0 && data[_at + length - 1] == '\r') length--;
            }
            return new PdfStream(d, data.AsSpan(_at, length).ToArray());
        }
    }
}
