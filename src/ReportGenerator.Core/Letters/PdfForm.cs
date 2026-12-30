using System.Globalization;
using System.Text;

namespace ReportGenerator.Core.Letters;

public enum FormFieldKind { Text, Check, Radio, Choice }
public sealed record FormField(string Name, FormFieldKind Kind, IReadOnlyList<string> Options);

/// <summary>
/// ממלא טופס PDF עם שדות. הערכים נכתבים כחלק מהדף והשדות מוסרים, ולכן הטופס נראה אותו דבר בכל תוכנה ואפשר לחבר כמה טפסים לקובץ אחד.
/// </summary>
public sealed class PdfForm
{
    private readonly PdfFile _file;
    private readonly List<PdfDict> _pages;
    private readonly PdfDict? _form;

    private sealed record Widget(PdfDict Dict, string Name, FormFieldKind Kind, int Flags);

    public PdfForm(byte[] data)
    {
        _file = new PdfFile(data); _pages = _file.Pages(); _form = _file.Dict(_file.Root.GetValueOrDefault("AcroForm"));
        if (Fields().Count == 0) throw new ReportException(_form?.ContainsKey("XFA") == true ? "הטופס נבנה בתבנית XFA, שלא נתמכת. אפשר לפתוח אותו ב-Acrobat ולשמור כטופס רגיל." : "בקובץ ה-PDF אין שדות למילוי.");
    }

    public IReadOnlyList<FormField> Fields() => _pages.SelectMany(Widgets).GroupBy(w => w.Name)
        .Select(g => new FormField(g.Key, g.First().Kind, g.First().Kind is FormFieldKind.Check or FormFieldKind.Radio ? g.SelectMany(OnStates).Distinct().ToList() : [])).ToList();

    private IEnumerable<Widget> Widgets(PdfDict page)
    {
        foreach (var a in _file.Array(page.GetValueOrDefault("Annots")) ?? [])
        {
            if (_file.Dict(a) is not { } d || _file.Name(d.GetValueOrDefault("Subtype")) != "Widget") continue;
            var names = new List<string>(); var at = d;
            for (var i = 0; at is not null && i < 50; i++, at = _file.Dict(at.GetValueOrDefault("Parent"))) if (_file.Text(at.GetValueOrDefault("T")) is { Length: > 0 } t) names.Insert(0, t);
            var flags = (int)_file.Number(Inherited(d, "Ff"));
            FormFieldKind? kind = _file.Name(Inherited(d, "FT")) switch { "Tx" => FormFieldKind.Text, "Ch" => FormFieldKind.Choice, "Btn" when (flags & 1 << 16) == 0 => (flags & 1 << 15) != 0 ? FormFieldKind.Radio : FormFieldKind.Check, _ => null };
            if (names.Count > 0 && kind is { } k) yield return new Widget(d, string.Join('.', names), k, flags);
        }
    }

    private object? Inherited(PdfDict d, string key)
    {
        for (var i = 0; i < 50; i++) { if (_file.Resolve(d.GetValueOrDefault(key)) is { } v) return v; if (_file.Dict(d.GetValueOrDefault("Parent")) is not { } p) break; d = p; }
        return _form is null ? null : _file.Resolve(_form.GetValueOrDefault(key));
    }

    private IEnumerable<string> OnStates(Widget w) => (_file.Resolve(_file.Dict(w.Dict.GetValueOrDefault("AP"))?.GetValueOrDefault("N")) as PdfDict)?.Keys.Where(k => k != "Off") ?? [];

    /// <summary>מוסיף לקובץ עותק ממולא של הטופס.</summary>
    /// <param name="value">הערך של כל שדה, או null כדי להשאיר את מה שכתוב בטופס.</param>
    public void Fill(PdfWriter writer, FormFont font, Func<string, object?> value, Func<string, string> text)
    {
        foreach (var page in _pages)
        {
            var o = new StringBuilder(); var images = new PdfDict();
            foreach (var w in Widgets(page))
            {
                var hidden = ((int)_file.Number(w.Dict.GetValueOrDefault("F")) & 0b100010) != 0;
                var r = _file.Array(w.Dict.GetValueOrDefault("Rect"))?.Select(x => _file.Number(x)).ToArray(); if (hidden || r is not { Length: 4 }) continue;
                var (x, y, width, height) = (Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Abs(r[2] - r[0]), Math.Abs(r[3] - r[1]));
                if (w.Kind is FormFieldKind.Check or FormFieldKind.Radio)
                {
                    var states = OnStates(w).ToList(); var v = value(w.Name); var t = text(w.Name).Trim();
                    var on = states.FirstOrDefault(s => s.Equals(t, StringComparison.OrdinalIgnoreCase)) ?? (w.Kind == FormFieldKind.Check && (v is true || t is "1" or "כן" or "X" or "x" or "V") ? states.FirstOrDefault() : null);
                    var look = _file.Dict(_file.Dict(w.Dict.GetValueOrDefault("AP"))?.GetValueOrDefault("N"));
                    if (_file.Resolve(look?.GetValueOrDefault(on ?? "Off")) is PdfStream drawing) Draw(drawing);
                    else if (on is not null) o.Append(CultureInfo.InvariantCulture, $"q 1.5 w {x + width * .2:0.##} {y + height * .5:0.##} m {x + width * .42:0.##} {y + height * .22:0.##} l {x + width * .8:0.##} {y + height * .8:0.##} l S Q\n");
                    continue;

                    void Draw(PdfStream s)
                    {
                        var box = _file.Array(s.Dict.GetValueOrDefault("BBox"))?.Select(n => _file.Number(n)).ToArray() ?? [0, 0, width, height];
                        var name = $"Frm{images.Count}"; images[name] = writer.Copy(_file, s, 1) is PdfStream c ? writer.Add(new PdfStream(new PdfDict(c.Dict) { ["Type"] = new PdfName("XObject"), ["Subtype"] = new PdfName("Form") }, c.Raw)) : null;
                        var (sx, sy) = (box[2] - box[0] is > 0 and var bw ? width / bw : 1, box[3] - box[1] is > 0 and var bh ? height / bh : 1);
                        o.Append(CultureInfo.InvariantCulture, $"q {sx:0.####} 0 0 {sy:0.####} {x - box[0] * sx:0.##} {y - box[1] * sy:0.##} cm /{name} Do Q\n");
                    }
                }
                Write(o, w, font, text(w.Name), x, y, width, height);
            }
            var extra = new Dictionary<string, PdfDict> { ["Font"] = new() { ["ReportFont"] = font.Reference } };
            if (images.Count > 0) extra["XObject"] = images;
            writer.AddPage(_file, page, Encoding.ASCII.GetBytes(o.ToString()), extra);
        }
    }

    private void Write(StringBuilder o, Widget w, FormFont font, string text, double x, double y, double width, double height)
    {
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        string? Color(object? array, string g, string rgb, string cmyk) => _file.Array(array) is { Count: 1 or 3 or 4 } c ? string.Join(' ', c.Select(v => F(_file.Number(v)))) + " " + (c.Count == 1 ? g : c.Count == 3 ? rgb : cmyk) : null;
        var mk = _file.Dict(w.Dict.GetValueOrDefault("MK"));
        if (Color(mk?.GetValueOrDefault("BG"), "g", "rg", "k") is { } back) o.Append($"q {back} {F(x)} {F(y)} {F(width)} {F(height)} re f Q\n");
        if (Color(mk?.GetValueOrDefault("BC"), "G", "RG", "K") is { } border) o.Append($"q {border} 1 w {F(x + .5)} {F(y + .5)} {F(width - 1)} {F(height - 1)} re S Q\n");
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' '); if (text.Trim().Length == 0) return;

        // הגדרת הגופן בטופס נראית כך: /Helv 12 Tf 0 0 0 rg
        var da = _file.Text(Inherited(w.Dict, "DA"))?.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries) ?? [];
        var tf = Array.IndexOf(da, "Tf"); double size = tf > 0 && double.TryParse(da[tf - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var given) ? Math.Abs(given) : 0;
        var paint = Array.FindIndex(da, d => d is "g" or "rg" or "k") is var ci and > 0 ? string.Join(' ', da.Take(ci + 1).TakeLast(da[ci] == "g" ? 2 : da[ci] == "rg" ? 4 : 5)) : "0 g";
        if (!paint.Split(' ').SkipLast(1).All(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out _))) paint = "0 g";

        o.Append($"q {F(x)} {F(y)} {F(width)} {F(height)} re W n {paint} ");
        var turn = ((int)_file.Number(mk?.GetValueOrDefault("R")) % 360 + 360) % 360;
        o.Append(turn switch { 90 => $"0 1 -1 0 {F(x + width)} {F(y)} cm ", 180 => $"-1 0 0 -1 {F(x + width)} {F(y + height)} cm ", 270 => $"0 -1 1 0 {F(x)} {F(y + height)} cm ", _ => $"1 0 0 1 {F(x)} {F(y)} cm " });
        if (turn is 90 or 270) (width, height) = (height, width);

        const double pad = 2; var rtl = Bidi.IsRightToLeft(text); var multiline = w.Kind == FormFieldKind.Text && (w.Flags & 1 << 12) != 0;
        var max = (int)_file.Number(Inherited(w.Dict, "MaxLen")); var align = Inherited(w.Dict, "Q") is PdfNumber q ? (int)q.Value : rtl ? 2 : 0;
        if (max > 0 && !multiline && (w.Flags & 1 << 24) != 0)
        {
            // שדה של משבצות: תו בכל משבצת
            var visual = Bidi.Visual(text.Replace("\n", "")).EnumerateRunes().Take(max).ToList(); if (size == 0) size = Math.Min(12, height * .7);
            var from = align == 2 ? max - visual.Count : align == 1 ? (max - visual.Count) / 2 : 0;
            foreach (var (i, r) in visual.Index()) Put(r.ToString(), (from + i + .5) * width / max - font.Font.Measure(r.ToString()) * size / 2, Middle(size), size);
            o.Append("Q\n"); return;
        }
        if (!multiline)
        {
            var line = text.Replace('\n', ' '); if (max > 0 && line.Length > max) line = line[..max]; var one = font.Font.Measure(line);
            if (size == 0) size = Math.Clamp(height * .7, 4, 12);
            if (one * size > width - 2 * pad) size = Math.Max(4, (width - 2 * pad) / one); // טקסט ארוך מוקטן ולא נחתך
            Put(Bidi.Visual(line), Start(one * size), Middle(size), size);
        }
        else
        {
            if (size == 0) { size = 12; while (size > 5 && Wrap(size).Count * size * 1.2 > height - 2 * pad) size -= .5; }
            var top = height - pad - font.Font.Ascent * size;
            foreach (var line in Wrap(size)) { if (top < -size) break; Put(Bidi.Visual(line, rtl), Start(font.Font.Measure(line) * size), top, size); top -= size * 1.2; }
        }
        o.Append("Q\n");

        double Middle(double s) => (height - (font.Font.Ascent - font.Font.Descent) * s) / 2 - font.Font.Descent * s;
        double Start(double length) => align switch { 1 => (width - length) / 2, 2 => width - pad - length, _ => pad };
        void Put(string visual, double left, double bottom, double s) => o.Append($"BT /ReportFont {F(s)} Tf 1 0 0 1 {F(left)} {F(bottom)} Tm <{font.Encode(visual)}> Tj ET ");
        List<string> Wrap(double s)
        {
            var lines = new List<string>();
            foreach (var paragraph in text.Split('\n'))
            {
                var current = "";
                foreach (var word in paragraph.Split(' ')) { var next = current.Length == 0 ? word : current + " " + word; if (current.Length > 0 && font.Font.Measure(next) * s > width - 2 * pad) { lines.Add(current); current = word; } else current = next; }
                lines.Add(current);
            }
            return lines;
        }
    }
}

/// <summary>גופן אחד לכל הקובץ. הוא מוטמע פעם אחת בסוף, עם האותיות שנכתבו בכל הטפסים.</summary>
public sealed class FormFont(TrueTypeFont font, PdfWriter writer)
{
    private readonly SortedDictionary<int, int> _used = [];
    public TrueTypeFont Font => font;
    public PdfRef Reference { get; } = writer.Add(null);
    public string Encode(string text)
    {
        var b = new StringBuilder();
        foreach (var r in text.EnumerateRunes()) { var g = font.Glyph(r.Value); if (g != 0) _used.TryAdd(g, r.Value); b.Append(g.ToString("X4", CultureInfo.InvariantCulture)); }
        return b.ToString();
    }
    public void Finish() => writer.Set(Reference, font.Embed(writer, _used));
}
