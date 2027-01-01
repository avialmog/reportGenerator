using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace ReportGenerator.Core;

public sealed record ExportOptions(bool Headers = true, bool Totals = true, char Separator = ',', string? SheetName = null, bool Charts = true);

/// <summary>כותב את הערכים עצמם, בלי עיצוב, כדי שתוכנות אחרות יוכלו לקרוא אותם.</summary>
public static class CsvExporter
{
    public static void Write(Stream output, ReportLayout r, ExportOptions options)
    {
        using var w = new StreamWriter(output, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" }; // BOM, כדי ש-Excel יזהה עברית
        void Line(IEnumerable<string> cells) => w.WriteLine(string.Join(options.Separator, cells.Select(c => Escape(c, options.Separator))));
        if (options.Headers) Line(r.Columns.Select(c => Safe(c.Header)));
        foreach (var row in r.Rows)
        {
            if (row.Kind != RowKind.Detail && !options.Totals) continue;
            if (row.Text is not null && row.Cells.All(c => c is null)) { Line([Safe(row.Text)]); continue; }
            Line(row.Cells.Select((c, i) => i == 0 && c is null && row.Text is not null ? Safe(row.Text) : Text(c)));
        }
    }

    private static string Text(object? v) => v switch
    {
        null => "",
        string s => Safe(s),
        bool b => b ? "כן" : "לא",
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Safe(v.ToString() ?? ""),
    };

    /// <summary>טקסט שמתחיל כמו נוסחה היה מופעל ב-Excel, ולכן מקבל גרש לפניו.</summary>
    private static string Safe(string s) => s.Length > 0 && "=+-@\t\r".Contains(s[0]) ? "'" + s : s;

    private static string Escape(string s, char separator) =>
        s.AsSpan().IndexOfAny([separator, '"', '\r', '\n']) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
}

/// <summary>כותב xlsx בלי ספרייה חיצונית: גיליון לכל שאילתה, מימין לשמאל, עם מאפייני השדות, ותאריכים ומספרים כערכים אמיתיים.</summary>
public static class XlsxExporter
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const int MaxCell = 32767;
    /// <summary>גיליון של Excel מכיל עד 1,048,576 שורות, כולל הכותרות. ההמשך נכתב בגיליון נוסף.</summary>
    public const int MaxSheetRows = 1_048_000;

    /// <summary>אוסף את העיצובים שבשימוש. סדר ההוספה הוא המספר שהתאים מפנים אליו.</summary>
    private sealed class Styles
    {
        public readonly List<(string? Format, Alignment Align, bool Bold, CellStyle? Look)> Used = [(null, Alignment.Auto, false, null)];
        public int Id(string? format, Alignment align, bool bold, CellStyle? look = null)
        {
            var i = Used.IndexOf((format, align, bold, look));
            if (i >= 0) return i;
            Used.Add((format, align, bold, look));
            return Used.Count - 1;
        }
    }

    public static void Write(Stream output, ReportLayout r, ExportOptions options, ReportHeading? heading = null) => Write(output, [(options.SheetName, r)], options, heading);

    public static void Write(Stream output, IReadOnlyList<(string? Name, ReportLayout Layout)> sheets, ExportOptions options, ReportHeading? heading = null,
        IReadOnlyList<IReadOnlyList<GaugeSet>>? charts = null, int sheetRows = MaxSheetRows)
    {
        var separate = sheets.Count > 1;
        if (sheets.Any(s => s.Layout.Rows.Count > sheetRows))
        {
            charts = charts is null ? null : sheets.SelectMany((s, i) => Enumerable.Range(0, Math.Max(1, (s.Layout.Rows.Count + sheetRows - 1) / sheetRows)).Select(n => n == 0 ? charts[i] : [])).ToList();
            sheets = sheets.SelectMany(s => s.Layout.Rows.Count <= sheetRows ? [s] : s.Layout.Rows.Chunk(sheetRows).Select(rows => (s.Name, s.Layout with { Rows = rows }))).ToList();
        }
        // Excel לא פותח קובץ עם שני גיליונות באותו שם, גם אם ההבדל הוא רק באותיות גדולות
        var names = new List<string>();
        var drawn = options.Charts && charts is not null ? charts.Index().Where(x => x.Item.Count > 0).ToList() : []; // גיליון גרפים אחרי הנתונים, לכל שאילתה שיש בה גרפים
        foreach (var name in sheets.Select(s => s.Name).Concat(drawn.Select(x => separate ? $"גרפים - {sheets[x.Index].Name}" : "גרפים"))) { var clean = SheetName(name); var unique = clean; for (var n = 2; names.Contains(unique, StringComparer.OrdinalIgnoreCase); n++) { var end = $" ({n})"; unique = clean[..Math.Min(clean.Length, 31 - end.Length)] + end; } names.Add(unique); }
        var numbers = Enumerable.Range(1, names.Count).ToList();
        var pages = drawn.Select((x, i) => (Sheet: sheets.Count + 1 + i, Page: new XlsxCharts(names[sheets.Count + i], x.Item))).ToList();
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Part(zip, "[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""" + string.Concat(numbers.Select(n => $"""<Override PartName="/xl/worksheets/sheet{n}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>"""))
            + string.Concat(pages.Where(p => p.Page.Charts.Count > 0).Select(p => $"""<Override PartName="/xl/drawings/drawing{p.Sheet}.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/>""" + string.Concat(Enumerable.Range(1, p.Page.Charts.Count).Select(n => $"""<Override PartName="/xl/charts/chart{p.Sheet}_{n}.xml" ContentType="application/vnd.openxmlformats-officedocument.drawingml.chart+xml"/>""")))) + "</Types>");
        Part(zip, "_rels/.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Part(zip, "xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="styles" Type="{Rel}/styles" Target="styles.xml"/>{string.Concat(numbers.Select(n => $"<Relationship Id=\"rId{n}\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>"))}</Relationships>""");
        Part(zip, "xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets>{string.Concat(numbers.Select(n => $"<sheet name=\"{Xml(names[n - 1])}\" sheetId=\"{n}\" r:id=\"rId{n}\"/>"))}</sheets>{Areas()}</workbook>""");
        // מדפיסים את הגרפים בלי הטבלאות שלצידם
        string Areas() => pages.Count == 0 ? "" : $"<definedNames>{string.Concat(pages.Select(p => $"<definedName name=\"_xlnm.Print_Area\" localSheetId=\"{p.Sheet - 1}\">{Xml($"'{names[p.Sheet - 1]}'!$A$1:${XlsxCharts.Letter(XlsxCharts.Width - 1)}${Math.Max(1, p.Page.Rows)}")}</definedName>"))}</definedNames>";
        var styles = new Styles();
        foreach (var n in numbers.Take(sheets.Count))
            using (var x = XmlWriter.Create(zip.CreateEntry($"xl/worksheets/sheet{n}.xml").Open(), new XmlWriterSettings { CloseOutput = true }))
                Sheet(x, sheets[n - 1].Layout, options, styles, separate ? heading is null ? null : heading with { Subtitle = heading.Subtitle is null ? sheets[n - 1].Name : $"{heading.Subtitle} - {sheets[n - 1].Name}" } : heading);
        foreach (var (n, page) in pages)
        {
            using (var x = XmlWriter.Create(zip.CreateEntry($"xl/worksheets/sheet{n}.xml").Open(), new XmlWriterSettings { CloseOutput = true })) ChartSheet(x, page, styles);
            if (page.Charts.Count == 0) continue;
            const string Relations = "http://schemas.openxmlformats.org/package/2006/relationships";
            Part(zip, $"xl/worksheets/_rels/sheet{n}.xml.rels", $"""<Relationships xmlns="{Relations}"><Relationship Id="rId1" Type="{Rel}/drawing" Target="../drawings/drawing{n}.xml"/></Relationships>""");
            Part(zip, $"xl/drawings/drawing{n}.xml", page.Drawing);
            Part(zip, $"xl/drawings/_rels/drawing{n}.xml.rels", $"""<Relationships xmlns="{Relations}">{string.Concat(page.Charts.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{Rel}/chart\" Target=\"../charts/chart{n}_{i + 1}.xml\"/>"))}</Relationships>""");
            foreach (var (i, chart) in page.Charts.Index()) Part(zip, $"xl/charts/chart{n}_{i + 1}.xml", chart);
        }
        Part(zip, "xl/styles.xml", StylesXml(styles));
    }

    private static void ChartSheet(XmlWriter x, XlsxCharts page, Styles styles)
    {
        void Element(string name, params (string Name, string Value)[] attributes) { x.WriteStartElement(name, Main); foreach (var (n, v) in attributes) x.WriteAttributeString(n, v); }
        void Empty(string name, params (string Name, string Value)[] attributes) { Element(name, attributes); x.WriteEndElement(); }
        x.WriteStartElement("worksheet", Main);
        Element("sheetViews"); Empty("sheetView", ("showGridLines", "0"), ("rightToLeft", "1"), ("workbookViewId", "0")); x.WriteEndElement();
        Empty("sheetFormatPr", ("defaultRowHeight", "15"));
        Element("cols"); Empty("col", ("min", "1"), ("max", $"{XlsxCharts.Width}"), ("width", "9"), ("customWidth", "1"));
        if (page.Columns > XlsxCharts.Width) Empty("col", ("min", $"{XlsxCharts.FirstData + 1}"), ("max", $"{page.Columns}"), ("width", "16"), ("customWidth", "1"));
        x.WriteEndElement();
        Element("sheetData");
        foreach (var row in page.Cells.GroupBy(c => c.Key.Row))
        {
            Element("row", ("r", $"{row.Key + 1}"));
            foreach (var ((r, c), v) in row)
            {
                var number = v.Content is double or decimal; var style = styles.Id(v.Format, Alignment.Auto, v.Bold);
                Cell(x, Convert.ToString(v.Content, CultureInfo.InvariantCulture) is { Length: > 0 } text ? text : null, number ? null : "inlineStr", style, $"{XlsxCharts.Letter(c)}{r + 1}");
            }
            x.WriteEndElement();
        }
        x.WriteEndElement();
        // הגודל מתאים את רוחב הגרפים לדף A4. התאמה אוטומטית לדף הייתה מבטלת את מעברי הדפים.
        Empty("pageMargins", ("left", "0.4"), ("right", "0.4"), ("top", "0.6"), ("bottom", "0.6"), ("header", "0.3"), ("footer", "0.3"));
        Empty("pageSetup", ("paperSize", "9"), ("scale", "80"), ("orientation", "portrait"));
        if (page.Breaks.Count > 0) { Element("rowBreaks", ("count", $"{page.Breaks.Count}"), ("manualBreakCount", $"{page.Breaks.Count}")); foreach (var b in page.Breaks) Empty("brk", ("id", $"{b}"), ("max", "16383"), ("man", "1")); x.WriteEndElement(); }
        if (page.Charts.Count > 0) { Element("drawing"); x.WriteAttributeString("r", "id", Rel, "rId1"); x.WriteEndElement(); }
        x.WriteEndElement();
    }

    private static void Sheet(XmlWriter x, ReportLayout r, ExportOptions options, Styles styles, ReportHeading? heading)
    {
        var above = heading is null ? [] : new[] { heading.Title, heading.Subtitle, heading.Produced }.OfType<string>().ToList();
        var top = (above.Count > 0 ? above.Count + 1 : 0) + 1; // השורה של כותרות העמודות
        x.WriteStartElement("worksheet", Main);
        x.WriteStartElement("sheetViews", Main);
        x.WriteStartElement("sheetView", Main);
        x.WriteAttributeString("rightToLeft", "1"); x.WriteAttributeString("workbookViewId", "0");
        if (options.Headers)
        {
            x.WriteStartElement("pane", Main);
            x.WriteAttributeString("ySplit", $"{top}"); x.WriteAttributeString("topLeftCell", $"A{top + 1}");
            x.WriteAttributeString("activePane", "bottomLeft"); x.WriteAttributeString("state", "frozen");
            x.WriteEndElement();
        }
        x.WriteEndElement(); x.WriteEndElement();

        x.WriteStartElement("cols", Main);
        for (var i = 0; i < r.Columns.Count; i++)
        {
            var c = r.Columns[i];
            var auto = r.Rows.Take(300).Select(row => row.Cells[i] is DateTime ? 16 : Convert.ToString(row.Cells[i], CultureInfo.InvariantCulture)?.Length ?? 0).Append(c.Header.Length).Max();
            var width = c.Format.Width is { } px ? px / 7.0 : Math.Clamp(auto + 3, 10, 50);
            x.WriteStartElement("col", Main);
            x.WriteAttributeString("min", $"{i + 1}"); x.WriteAttributeString("max", $"{i + 1}");
            x.WriteAttributeString("width", width.ToString("0.##", CultureInfo.InvariantCulture)); x.WriteAttributeString("customWidth", "1");
            x.WriteEndElement();
        }
        x.WriteEndElement();

        x.WriteStartElement("sheetData", Main);
        foreach (var (i, text) in above.Index()) { x.WriteStartElement("row", Main); Cell(x, text, "inlineStr", i == 0 && heading!.Title is not null ? styles.Id(null, Alignment.Auto, true) : 0); x.WriteEndElement(); }
        if (above.Count > 0) { x.WriteStartElement("row", Main); x.WriteEndElement(); }
        if (options.Headers)
        {
            x.WriteStartElement("row", Main);
            foreach (var c in r.Columns) Cell(x, c.Header, "inlineStr", styles.Id(null, c.Format.Align, true));
            x.WriteEndElement();
        }
        foreach (var row in r.Rows)
            if (row.Kind == RowKind.Detail || options.Totals) Row(x, row, r.Columns, styles);
        x.WriteEndElement();
        if (above.Count > 0)
        {
            // הכותרות נפרסות על כמה עמודות, כדי שלא ייחתכו בהדפסה של טבלה צרה
            var last = (char)('A' + Math.Clamp(r.Columns.Count, 5, 12) - 1);
            x.WriteStartElement("mergeCells", Main);
            for (var i = 1; i <= above.Count; i++) { x.WriteStartElement("mergeCell", Main); x.WriteAttributeString("ref", $"A{i}:{last}{i}"); x.WriteEndElement(); }
            x.WriteEndElement();
        }
        if (heading is not null && (heading.PageNumbers || heading.Footer is not null))
        {
            // הסימן & הוא פקודה בתחתית של Excel, והאורך מוגבל ל-255 תווים
            var footer = heading.Footer is { } f ? "&R " + (f.Length > 100 ? f[..100] : f).Replace("&", "&&") : "";
            x.WriteStartElement("headerFooter", Main);
            x.WriteElementString("oddFooter", Main, (heading.PageNumbers ? "&C&P / &N" : "") + Clean(footer));
            x.WriteEndElement();
        }
        x.WriteEndElement();
    }

    private static void Row(XmlWriter x, ReportRow layoutRow, IReadOnlyList<OutputColumn> columns, Styles styles)
    {
        var (row, bold) = (layoutRow.Cells, layoutRow.Kind != RowKind.Detail);
        var inv = CultureInfo.InvariantCulture;
        x.WriteStartElement("row", Main);
        for (var i = 0; i < row.Length; i++)
        {
            var (v, c) = (row[i], columns[i]);
            var numberDate = c.Format.NumberDate is { } nd && nd != NumberDate.None ? Periods.Pattern(nd) : null;
            if (numberDate is not null && Periods.Read(v, c.Format.NumberDate!.Value) is { } period) v = period;
            int Style(string? format) => styles.Id(format, c.Format.Align, bold, layoutRow.Styles?[i]);
            switch (v)
            {
                case null when i == 0 && layoutRow.Text is not null: Cell(x, layoutRow.Text, "inlineStr", styles.Id(null, Alignment.Auto, true)); break;
                case null: Cell(x, null, null, Style(null)); break;
                case bool b: Cell(x, b ? "כן" : "לא", "inlineStr", Style(null)); break;
                case DateTime d when d.Year >= 1901: // Excel לא מכיר תאריכים מוקדמים יותר
                    var date = c.Format.DateFormat ?? numberDate ?? (d.TimeOfDay == TimeSpan.Zero ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm");
                    Cell(x, d.ToOADate().ToString("R", inv), null, Style(date.Replace("MM", "mm").Replace("HH", "hh"))); break;
                case DateTime d: Cell(x, d.ToString("dd/MM/yyyy", inv), "inlineStr", Style(null)); break;
                case double n when !double.IsFinite(n): Cell(x, n.ToString(inv), "inlineStr", Style(null)); break;
                // Excel שומר 15 ספרות בלבד, ולכן מזהה ארוך יותר נשמר כטקסט
                case long l when l is >= 1_000_000_000_000_000 or <= -1_000_000_000_000_000: Cell(x, l.ToString(inv), "inlineStr", Style(null)); break;
                case byte or short or int or long or decimal or double or float:
                    Cell(x, Convert.ToString(v, inv), null, Style(NumberFormat(c, v))); break;
                default: Cell(x, Convert.ToString(v, inv), "inlineStr", Style(null)); break;
            }
        }
        x.WriteEndElement();
    }

    internal static string? NumberFormat(OutputColumn c, object v)
    {
        // ממוצע של שדה שלם הוא מספר עשרוני, וספירה של כל שדה היא מספר שלם
        var isDecimal = ValueFormatter.IsDecimal(c.Kind, v);
        if (!isDecimal && c.Format.Decimals is null && c.Format.Thousands is null) return null;
        var decimals = c.Format.Decimals ?? (isDecimal ? 2 : 0);
        return (c.Format.Thousands ?? isDecimal ? "#,##0" : "0") + (decimals > 0 ? "." + new string('0', decimals) : "");
    }

    private static void Cell(XmlWriter x, string? value, string? type, int style, string? at = null)
    {
        x.WriteStartElement("c", Main);
        if (at is not null) x.WriteAttributeString("r", at);
        if (type is not null && value is not null) x.WriteAttributeString("t", type);
        if (style != 0) x.WriteAttributeString("s", $"{style}");
        if (value is not null && type is null) x.WriteElementString("v", Main, value);
        else if (value is not null)
        {
            x.WriteStartElement("is", Main);
            x.WriteStartElement("t", Main);
            x.WriteAttributeString("xml", "space", null, "preserve");
            x.WriteString(Clean(value.Length > MaxCell ? value[..MaxCell] : value));
            x.WriteEndElement(); x.WriteEndElement();
        }
        x.WriteEndElement();
    }

    private static string StylesXml(Styles styles)
    {
        var formats = styles.Used.Select(s => s.Format).OfType<string>().Distinct().ToList();
        var b = new StringBuilder($"<styleSheet xmlns=\"{Main}\">");
        if (formats.Count > 0)
        {
            b.Append($"<numFmts count=\"{formats.Count}\">");
            foreach (var (i, f) in formats.Index()) b.Append($"<numFmt numFmtId=\"{164 + i}\" formatCode=\"{Xml(f)}\"/>");
            b.Append("</numFmts>");
        }
        // שני הגופנים ושלושת המילויים הראשונים קבועים. סקריפט יכול להוסיף צבעים.
        static (bool Bold, bool Italic, string? Color) Font(bool bold, CellStyle? look) => (bold || look?.Bold == true, look?.Italic == true, look?.Color);
        var fonts = new[] { (false, false, (string?)null), (true, false, null) }.Concat(styles.Used.Select(s => Font(s.Bold, s.Look))).Distinct().ToList();
        var fills = styles.Used.Select(s => s.Look?.Background).OfType<string>().Distinct().ToList();
        int Fill(bool bold, CellStyle? look) => look?.Background is { } c ? 3 + fills.IndexOf(c) : bold ? 2 : 0;
        static string Argb(string color) => "FF" + color[1..].ToUpperInvariant();
        b.Append($"<fonts count=\"{fonts.Count}\">");
        foreach (var (bold, italic, color) in fonts) b.Append($"<font>{(bold ? "<b/>" : "")}{(italic ? "<i/>" : "")}<sz val=\"11\"/>{(color is null ? "" : $"<color rgb=\"{Argb(color)}\"/>")}<name val=\"Arial\"/></font>");
        b.Append($"</fonts><fills count=\"{3 + fills.Count}\">").Append("""<fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE3ECF4"/></patternFill></fill>""");
        foreach (var color in fills) b.Append($"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"{Argb(color)}\"/></patternFill></fill>");
        b.Append("""</fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>""");
        b.Append($"<cellXfs count=\"{styles.Used.Count}\">");
        foreach (var (format, align, bold, look) in styles.Used)
        {
            b.Append($"<xf numFmtId=\"{(format is null ? 0 : 164 + formats.IndexOf(format))}\" fontId=\"{fonts.IndexOf(Font(bold, look))}\" fillId=\"{Fill(bold, look)}\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\"");
            b.Append(align == Alignment.Auto ? "/>" : $" applyAlignment=\"1\"><alignment horizontal=\"{align.ToString().ToLowerInvariant()}\"/></xf>");
        }
        return b.Append("""</cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""").ToString();
    }

    /// <summary>תווי בקרה ותווים קטועים אסורים ב-XML והיו מפילים את כל הקובץ.</summary>
    internal static string Clean(string s)
    {
        var b = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
            if (XmlConvert.IsXmlChar(s[i])) b.Append(s[i]);
            else if (i + 1 < s.Length && XmlConvert.IsXmlSurrogatePair(s[i + 1], s[i])) b.Append(s[i]).Append(s[++i]);
        return b.ToString();
    }

    private static string Xml(string s) => System.Security.SecurityElement.Escape(Clean(s));

    private static string SheetName(string? name)
    {
        var s = new string((name ?? "").Where(c => !"[]:*?/\\'".Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        return s.Length == 0 ? "דוח" : s.Length > 31 ? s[..31] : s;
    }

    private static void Part(ZipArchive zip, string path, string xml)
    {
        using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
        w.Write("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" + xml);
    }
}
