using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ReportGenerator.Core.Letters;

/// <summary>גופן TrueType להטמעה ב-PDF, כדי שעברית תוצג בכל מחשב. מוטמעות רק האותיות שבשימוש.</summary>
public sealed class TrueTypeFont
{
    private readonly byte[] _data;
    private readonly Dictionary<string, (int Offset, int Length)> _tables = [];
    private readonly Dictionary<int, int> _glyphs = [];
    private readonly int _metrics, _count; private readonly bool _longOffsets;
    public double UnitsPerEm { get; }
    public double Ascent { get; }
    public double Descent { get; }

    public TrueTypeFont(byte[] data)
    {
        _data = data;
        if (data.Length < 12 || U32(0) is not (0x00010000 or 0x74727565)) throw new ReportException("קובץ הגופן אינו גופן TrueType רגיל (ttf).");
        for (var i = 0; i < U16(4); i++) _tables[Encoding.ASCII.GetString(data, 12 + i * 16, 4)] = ((int)U32(12 + i * 16 + 8), (int)U32(12 + i * 16 + 12));
        if (new[] { "head", "hhea", "hmtx", "maxp", "cmap", "glyf", "loca" }.FirstOrDefault(t => !_tables.ContainsKey(t)) is { } missing) throw new ReportException($"בקובץ הגופן חסר החלק {missing}.");
        UnitsPerEm = U16(At("head") + 18); _longOffsets = U16(At("head") + 50) == 1;
        Ascent = S16(At("hhea") + 4) / UnitsPerEm; Descent = S16(At("hhea") + 6) / UnitsPerEm;
        _metrics = U16(At("hhea") + 34); _count = U16(At("maxp") + 4);
        ReadMap();
    }

    private int At(string table) => _tables[table].Offset;
    private int U16(int o) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(o));
    private int S16(int o) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(o));
    private uint U32(int o) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(o));

    private void ReadMap()
    {
        var cmap = At("cmap");
        foreach (var o in Enumerable.Range(0, U16(cmap + 2)).Select(i => (Platform: U16(cmap + 4 + i * 8), Offset: cmap + (int)U32(cmap + 8 + i * 8))).Where(x => x.Platform is 0 or 3).Select(x => x.Offset))
        {
            if (U16(o) == 4)
            {
                var n = U16(o + 6) / 2;
                for (var i = 0; i < n; i++)
                {
                    int end = U16(o + 14 + i * 2), start = U16(o + 16 + n * 2 + i * 2), delta = U16(o + 16 + n * 4 + i * 2), at = o + 16 + n * 6 + i * 2, range = U16(at);
                    for (var c = start; c <= end && c != 0xFFFF; c++)
                    {
                        var g = range == 0 ? c + delta & 0xFFFF : U16(at + range + (c - start) * 2); if (range != 0 && g != 0) g = g + delta & 0xFFFF;
                        if (g != 0) _glyphs.TryAdd(c, g);
                    }
                }
            }
            else if (U16(o) == 12)
                for (var i = 0; i < U32(o + 12); i++) { var (s, e, g) = (U32(o + 16 + i * 12), U32(o + 20 + i * 12), U32(o + 24 + i * 12)); for (var c = s; c <= e && c - s < 70000; c++) _glyphs.TryAdd((int)c, (int)(g + c - s)); }
        }
    }

    public int Glyph(int character) => _glyphs.GetValueOrDefault(character);
    public double Width(int glyph) => U16(At("hmtx") + Math.Min(glyph, _metrics - 1) * 4) / UnitsPerEm;
    public double Measure(string text) => text.EnumerateRunes().Sum(r => Width(Glyph(r.Value)));

    private (int Start, int Length) Outline(int g)
    {
        var loca = At("loca"); int a = _longOffsets ? (int)U32(loca + g * 4) : U16(loca + g * 2) * 2, b = _longOffsets ? (int)U32(loca + g * 4 + 4) : U16(loca + g * 2 + 2) * 2;
        return (At("glyf") + a, b - a);
    }

    /// <summary>עותק של הגופן שבו נשארו רק צורות האותיות שבשימוש. המספור לא משתנה.</summary>
    private byte[] Subset(IEnumerable<int> used)
    {
        var keep = new SortedSet<int>(used.Where(g => g < _count)) { 0 }; var queue = new Queue<int>(keep);
        while (queue.TryDequeue(out var g))
        {
            var (at, length) = Outline(g); if (length < 10 || S16(at) >= 0) continue;
            // אות מורכבת, למשל אות עם ניקוד, מפנה לצורות אחרות
            for (int p = at + 10, flags = 0x20; (flags & 0x20) != 0;)
            {
                flags = U16(p); var part = U16(p + 2); if (part < _count && keep.Add(part)) queue.Enqueue(part);
                p += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
            }
        }
        var glyf = new MemoryStream(); var loca = new byte[(_count + 1) * 4];
        for (var g = 0; g < _count; g++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(g * 4), (uint)glyf.Length);
            if (!keep.Contains(g)) continue;
            var (at, length) = Outline(g); glyf.Write(_data, at, length); while (glyf.Length % 4 != 0) glyf.WriteByte(0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(_count * 4), (uint)glyf.Length);
        var head = Table("head"); head[50] = 0; head[51] = 1; // offsets ארוכים
        var parts = new SortedDictionary<string, byte[]>(StringComparer.Ordinal) { ["glyf"] = glyf.ToArray(), ["loca"] = loca, ["head"] = head };
        foreach (var name in new[] { "hhea", "hmtx", "maxp", "cvt ", "fpgm", "prep", "OS/2", "post", "cmap" }) if (_tables.ContainsKey(name)) parts[name] = Table(name);
        var o = new MemoryStream(); void W16(int v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); } void W32(uint v) { W16((int)(v >> 16)); W16((int)(v & 0xFFFF)); }
        var log = (int)Math.Log2(parts.Count);
        W32(0x00010000); W16(parts.Count); W16((1 << log) * 16); W16(log); W16(parts.Count * 16 - (1 << log) * 16);
        var offset = 12 + parts.Count * 16;
        foreach (var (name, bytes) in parts)
        {
            uint sum = 0; for (var i = 0; i < bytes.Length; i += 4) { uint v = 0; for (var j = 0; j < 4; j++) v = v << 8 | (i + j < bytes.Length ? bytes[i + j] : 0u); sum += v; }
            o.Write(Encoding.ASCII.GetBytes(name)); W32(sum); W32((uint)offset); W32((uint)bytes.Length); offset += bytes.Length + 3 & ~3;
        }
        foreach (var bytes in parts.Values) { o.Write(bytes); while (o.Length % 4 != 0) o.WriteByte(0); }
        return o.ToArray();
        byte[] Table(string name) => _data.AsSpan(_tables[name].Offset, Math.Min(_tables[name].Length, _data.Length - _tables[name].Offset)).ToArray();
    }

    /// <param name="used">האותיות שנכתבו, לפי מספר הצורה בגופן.</param>
    public PdfDict Embed(PdfWriter writer, IReadOnlyDictionary<int, int> used)
    {
        static PdfNumber N(double v) => new(Math.Round(v).ToString(CultureInfo.InvariantCulture));
        var bytes = Subset(used.Keys); var head = At("head"); double Scale(int o) => S16(o) * 1000 / UnitsPerEm;
        var file = writer.Add(PdfWriter.Compress(bytes, new PdfDict { ["Length1"] = new PdfNumber($"{bytes.Length}") }));
        var name = new PdfName("AAAAAA+ReportFont");
        var descriptor = writer.Add(new PdfDict
        {
            ["Type"] = new PdfName("FontDescriptor"), ["FontName"] = name, ["Flags"] = new PdfNumber("4"), ["ItalicAngle"] = new PdfNumber("0"), ["StemV"] = new PdfNumber("80"),
            ["FontBBox"] = new List<object?> { N(Scale(head + 36)), N(Scale(head + 38)), N(Scale(head + 40)), N(Scale(head + 42)) }, ["Ascent"] = N(Ascent * 1000), ["Descent"] = N(Descent * 1000), ["CapHeight"] = N(Ascent * 1000), ["FontFile2"] = file,
        });
        var widths = new List<object?>(); foreach (var g in used.Keys.Order()) { widths.Add(new PdfNumber($"{g}")); widths.Add(new List<object?> { N(Width(g) * 1000) }); }
        var cid = writer.Add(new PdfDict
        {
            ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("CIDFontType2"), ["BaseFont"] = name, ["CIDToGIDMap"] = new PdfName("Identity"), ["FontDescriptor"] = descriptor, ["W"] = widths,
            ["CIDSystemInfo"] = new PdfDict { ["Registry"] = new PdfString("Adobe"u8.ToArray()), ["Ordering"] = new PdfString("Identity"u8.ToArray()), ["Supplement"] = new PdfNumber("0") },
        });
        // מיפוי חזרה לאותיות, כדי שאפשר יהיה לחפש ולהעתיק טקסט מה-PDF
        var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var chunk in used.Chunk(100)) { map.Append($"{chunk.Length} beginbfchar\n"); foreach (var (g, c) in chunk) map.Append($"<{g:X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(c)))}>\n"); map.Append("endbfchar\n"); }
        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return new PdfDict { ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("Type0"), ["BaseFont"] = name, ["Encoding"] = new PdfName("Identity-H"), ["DescendantFonts"] = new List<object?> { cid }, ["ToUnicode"] = writer.Add(PdfWriter.Compress(Encoding.ASCII.GetBytes(map.ToString()))) };
    }
}

/// <summary>PDF שומר אותיות לפי הסדר שבו הן מצוירות משמאל לימין, ולכן שורה בעברית מסודרת מחדש לפני הכתיבה.</summary>
public static class Bidi
{
    private enum K { R, L, Number, Neutral }

    private static K KindOf(Rune r)
    {
        var v = r.Value;
        if (v is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF) return K.R;
        if (Rune.IsDigit(r)) return K.Number;
        return Rune.IsLetter(r) ? K.L : K.Neutral;
    }

    public static bool IsRightToLeft(string text) { foreach (var r in text.EnumerateRunes()) if (KindOf(r) is var k && k is K.R or K.L) return KindOf(r) == K.R; return false; }

    public static string Visual(string text, bool? rightToLeft = null)
    {
        var runes = text.EnumerateRunes().ToArray(); if (!runes.Any(r => KindOf(r) == K.R)) return text;
        var rtl = rightToLeft ?? IsRightToLeft(text); var kinds = runes.Select(KindOf).ToArray(); var level = new int[runes.Length];
        // סימן בתוך מספר או צמוד אליו, כמו 1,234.50 או 30/12/2026 או -5 או 17%, הוא חלק מהמספר
        for (var i = 0; i < runes.Length; i++)
            if (kinds[i] == K.Neutral && ".,:/-".Contains(runes[i].ToString()) && i > 0 && i + 1 < runes.Length && kinds[i - 1] == K.Number && char.IsDigit((char)runes[i + 1].Value)) kinds[i] = K.Number;
            else if (kinds[i] == K.Neutral && "%₪$€".Contains(runes[i].ToString()) && (i > 0 && kinds[i - 1] == K.Number || i + 1 < runes.Length && kinds[i + 1] == K.Number)) kinds[i] = K.Number;
            else if (kinds[i] == K.Neutral && "-+".Contains(runes[i].ToString()) && i + 1 < runes.Length && kinds[i + 1] == K.Number && (i == 0 || Rune.IsWhiteSpace(runes[i - 1]))) kinds[i] = K.Number;
        // מספר אחרי אנגלית שייך לאנגלית: "ABC 123"
        var strong = rtl ? K.R : K.L;
        for (var i = 0; i < runes.Length; i++) if (kinds[i] is K.R or K.L) strong = kinds[i]; else if (kinds[i] == K.Number && strong == K.L) kinds[i] = K.L;
        // סוגריים: לפי מה שבתוכם. עברית בפנים בשורה עברית, או סביבה עברית, משאירים אותם עבריים.
        var open = new Stack<int>(); var pairs = new List<(int Open, int Close)>();
        for (var i = 0; i < runes.Length; i++) if ("([{".Contains(runes[i].ToString())) open.Push(i); else if (")]}".Contains(runes[i].ToString()) && open.TryPop(out var from)) pairs.Add((from, i));
        foreach (var (from, to) in pairs.OrderBy(x => x.Open))
        {
            var (basic, inside) = (rtl ? K.R : K.L, kinds[(from + 1)..to].Select(k => k == K.Number ? K.R : k).ToHashSet());
            if (!inside.Contains(K.R) && !inside.Contains(K.L)) continue;
            var before = basic; for (var i = from - 1; i >= 0; i--) if (kinds[i] != K.Neutral) { before = kinds[i] == K.L ? K.L : K.R; break; }
            kinds[from] = kinds[to] = inside.Contains(basic) || before == basic ? basic : before;
        }
        for (var i = 0; i < runes.Length;)
        {
            if (kinds[i] != K.Neutral) { level[i] = kinds[i] == K.R ? 1 : kinds[i] == K.L ? (rtl ? 2 : 0) : 2; i++; continue; }
            var end = i; while (end < runes.Length && kinds[end] == K.Neutral) end++;
            var (before, after) = (i > 0 ? kinds[i - 1] != K.L : rtl, end < runes.Length ? kinds[end] != K.L : rtl); var right = before == after ? before : rtl;
            for (; i < end; i++) level[i] = right ? 1 : rtl ? 2 : 0;
        }
        for (var i = 0; i < runes.Length; i++) if (level[i] == 1 && "()[]{}<>".IndexOf((char)runes[i].Value) is >= 0 and var m) runes[i] = new Rune(")(][}{><"[m]);
        for (var l = level.Max(); l > 0; l--)
            for (var i = 0; i < runes.Length; i++)
            {
                if (level[i] < l) continue;
                var end = i; while (end < runes.Length && level[end] >= l) end++;
                Array.Reverse(runes, i, end - i); Array.Reverse(level, i, end - i); i = end;
            }
        return string.Concat(runes.Select(r => r.ToString()));
    }
}
