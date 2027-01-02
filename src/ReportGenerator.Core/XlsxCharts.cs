using System.Globalization;
using System.Text;

namespace ReportGenerator.Core;

/// <summary>
/// הגיליון "גרפים": גרפים אמיתיים של Excel, שאפשר לערוך ולהעתיק, ולצידם הטבלאות שהם מצוירים מהן.
/// שינוי של מספר בטבלה משנה את הגרף.
/// </summary>
internal sealed class XlsxCharts
{
    private const string C = "http://schemas.openxmlformats.org/drawingml/2006/chart", A = "http://schemas.openxmlformats.org/drawingml/2006/main", Draw = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing", Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public const int Width = 12, FirstData = Width + 1;
    private const int GaugeWidth = 3, GaugeHeight = 10;
    private int _page;
    // אותם צבעים ואותו סדר כמו על המסך
    private static readonly string[] Colors = ["257DE0", "F47230", "00B894", "F2A600", "EE7FAC", "008A17", "6A4CE2", "EC4647"];

    public sealed record Value(object? Content, string? Format = null, bool Bold = false);
    public SortedDictionary<(int Row, int Column), Value> Cells { get; } = [];
    public List<string> Charts { get; } = [];
    /// <summary>השורות שמתחילות דף חדש בהדפסה, כדי שגרף לא ייחתך באמצע</summary>
    public List<int> Breaks { get; } = [];
    private const int PageRows = 54;
    /// <summary>השורה הראשונה שמתחת לכל הגרפים</summary>
    public int Rows { get; private set; }
    public int Columns { get; private set; } = Width;
    private readonly StringBuilder _anchors = new();
    private readonly string _sheet;
    private int _data = FirstData;

    public XlsxCharts(string sheet, IReadOnlyList<GaugeSet> sets)
    {
        _sheet = $"'{sheet.Replace("'", "''")}'";
        foreach (var set in sets)
        {
            var notes = new List<string>(set.Chart?.Notes ?? []);
            if (set.Partial) notes.Add("הגרף חלקי: הוא מחושב רק מהשורות שבקובץ.");
            if (set.Chart is { } chart) Add(chart, notes); else Add(set, notes);
            foreach (var note in notes) Cells[(Rows++, 0)] = new(note);
            Rows++;
        }
    }

    public string Drawing => $"""<xdr:wsDr xmlns:xdr="{Draw}" xmlns:a="{A}">{_anchors}</xdr:wsDr>""";

    private void Add(Chart chart, List<string> notes)
    {
        if (!chart.Series.Any(s => s.Values.Any(v => v is not null))) { Cells[(Rows++, 0)] = new(chart.Title, Bold: true); if (chart.Notes.Count == 0) notes.Insert(0, "אין נתונים לגרף."); return; }
        var (n, left) = (chart.Categories.Count, _data);
        Cells[(0, left)] = new(chart.Title, Bold: true);
        foreach (var (i, name) in chart.Categories.Index()) Cells[(i + 2, left)] = new(name);
        foreach (var (k, s) in chart.Series.Index())
        {
            Cells[(1, left + 1 + k)] = new(s.Name, Bold: true);
            foreach (var (i, v) in s.Values.Index()) Cells[(i + 2, left + 1 + k)] = new(v, s.Format);
        }
        Take(chart.Series.Count + 1);
        var kind = chart.Kind; var (pie, bar, stacked, many) = (kind.IsPie(), kind is ChartKind.Bar or ChartKind.StackedBar, kind.IsStacked(), chart.Series.Count > 1);
        var labels = !many && n <= 15 && kind is ChartKind.Column or ChartKind.Bar;
        var large = chart.Series.SelectMany(s => s.Values).Max(v => Math.Abs(v ?? 0)) >= 10;
        if (kind == ChartKind.Scatter) { Scatter(chart, left, n, large); return; }
        List<string> parts = [];
        foreach (var (k, s) in chart.Series.Index())
        {
            var b = new StringBuilder(); var line = kind is ChartKind.Line or ChartKind.Radar || kind == ChartKind.Combo && k == 1;
            var fill = $"<a:solidFill><a:srgbClr val=\"{Colors[k % Colors.Length]}\"/></a:solidFill>";
            b.Append($"<c:ser><c:idx val=\"{k}\"/><c:order val=\"{k}\"/><c:tx>{Text(1, left + 1 + k, [s.Name])}</c:tx>");
            if (line) b.Append($"<c:spPr><a:ln w=\"25400\" cap=\"rnd\">{fill}<a:round/></a:ln></c:spPr><c:marker><c:symbol val=\"{(n <= 24 ? "circle" : "none")}\"/>{(n <= 24 ? $"<c:size val=\"7\"/><c:spPr>{fill}<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill></a:ln></c:spPr>" : "")}</c:marker>");
            else if (pie) foreach (var i in Enumerable.Range(0, n)) b.Append(Slice(i, Colors[i % Colors.Length]));
            else if (kind == ChartKind.Area) b.Append($"<c:spPr>{fill}<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill></a:ln></c:spPr>");
            else b.Append($"<c:spPr>{fill}</c:spPr><c:invertIfNegative val=\"0\"/>");
            if (pie) b.Append(Labels(percent: true, place: kind == ChartKind.Pie)); else if (labels) b.Append(Labels(percent: false));
            b.Append($"<c:cat>{Text(2, left, chart.Categories)}</c:cat><c:val>{Numbers(2, left + 1 + k, s.Values, s.Format)}</c:val>{(line && kind != ChartKind.Radar ? "<c:smooth val=\"0\"/>" : "")}</c:ser>"); parts.Add(b.ToString());
        }
        var gap = chart.Series.Count == 1 ? n <= 6 ? 120 : 50 : 45;
        const string Ids = "<c:axId val=\"1\"/><c:axId val=\"2\"/>"; var all = string.Concat(parts);
        string Bars(string series) => $"<c:barChart><c:barDir val=\"{(bar ? "bar" : "col")}\"/><c:grouping val=\"{(kind == ChartKind.PercentColumn ? "percentStacked" : stacked ? "stacked" : "clustered")}\"/><c:varyColors val=\"0\"/>{series}<c:gapWidth val=\"{gap}\"/><c:overlap val=\"{(stacked ? 100 : many ? -6 : 0)}\"/>{Ids}</c:barChart>";
        string Lines(string series) => $"<c:lineChart><c:grouping val=\"standard\"/><c:varyColors val=\"0\"/>{series}<c:marker val=\"1\"/>{Ids}</c:lineChart>";
        var axes = Axes(bar, large, kind == ChartKind.PercentColumn, kind == ChartKind.Area);
        var plot = kind switch
        {
            ChartKind.Pie => $"<c:pieChart><c:varyColors val=\"1\"/>{all}<c:firstSliceAng val=\"0\"/></c:pieChart>",
            ChartKind.Doughnut => $"<c:doughnutChart><c:varyColors val=\"1\"/>{all}<c:firstSliceAng val=\"0\"/><c:holeSize val=\"58\"/></c:doughnutChart>",
            ChartKind.Line => Lines(all) + axes,
            ChartKind.Area => $"<c:areaChart><c:grouping val=\"{(many ? "stacked" : "standard")}\"/><c:varyColors val=\"0\"/>{all}{Ids}</c:areaChart>{axes}",
            ChartKind.Combo => Bars(parts[0]) + Lines(parts[1]) + axes,
            ChartKind.Radar => $"<c:radarChart><c:radarStyle val=\"marker\"/><c:varyColors val=\"0\"/>{all}{Ids}</c:radarChart>{axes}",
            _ => Bars(all) + axes,
        };
        var height = bar ? Math.Clamp((n * ((stacked ? 1 : chart.Series.Count) * 16 + 12) + 110) / 20, 11, PageRows) : 18;
        Fit(height);
        Place(ChartXml(chart.Title, plot, pie ? "r" : chart.Series.Count > 1 ? "t" : null), Rows, 0, Width, height, chart.Title);
        Rows += height;
    }

    /// <summary>כל נקודה היא ערך אחד של השדה שמחלקים לפיו, ושני הצירים הם מספרים</summary>
    private void Scatter(Chart chart, int left, int n, bool large)
    {
        var (x, y) = (chart.Series[0], chart.Series[1]); var fill = $"<a:solidFill><a:srgbClr val=\"{Colors[0]}\"/></a:solidFill>";
        string Axis(int id, string place, string name) => $"<c:valAx><c:axId val=\"{id}\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"{place}\"/><c:majorGridlines><c:spPr><a:ln w=\"9525\"><a:solidFill><a:srgbClr val=\"E3E8EA\"/></a:solidFill></a:ln></c:spPr></c:majorGridlines><c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr/></a:pPr><a:r><a:rPr lang=\"he-IL\" sz=\"1000\" b=\"0\"/><a:t>{Xml(name)}</a:t></a:r></a:p></c:rich></c:tx><c:overlay val=\"0\"/></c:title><c:numFmt formatCode=\"{(large ? "#,##0" : "General")}\" sourceLinked=\"0\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"low\"/><c:crossAx val=\"{3 - id}\"/><c:crosses val=\"autoZero\"/><c:crossBetween val=\"midCat\"/></c:valAx>";
        var plot = $"<c:scatterChart><c:scatterStyle val=\"lineMarker\"/><c:varyColors val=\"0\"/><c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:tx>{Text(1, left + 2, [y.Name])}</c:tx><c:spPr><a:ln w=\"19050\"><a:noFill/></a:ln></c:spPr><c:marker><c:symbol val=\"circle\"/><c:size val=\"8\"/><c:spPr>{fill}<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill></a:ln></c:spPr></c:marker><c:xVal>{Numbers(2, left + 1, x.Values, x.Format)}</c:xVal><c:yVal>{Numbers(2, left + 2, y.Values, y.Format)}</c:yVal><c:smooth val=\"0\"/></c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:scatterChart>{Axis(1, "b", x.Name)}{Axis(2, "l", y.Name)}";
        Fit(18); Place(ChartXml(chart.Title, plot, null), Rows, 0, Width, 18, chart.Title); Rows += 18;
    }

    /// <summary>ב-Excel אין מד, ולכן הוא חצי טבעת: החלק הצבוע הוא הערך, והחצי התחתון שקוף.</summary>
    private void Add(GaugeSet set, List<string> notes)
    {
        if (set.Gauges.Count == 0) return;
        var left = _data; var title = set.Gauges[0].Title;
        foreach (var (i, t) in new[] { title, "ערך", "תחילת הסקלה", "סוף הסקלה", "אחוז", "ציור: הערך", "ציור: היתרה", "ציור: החצי המוסתר" }.Index()) Cells[(1, left + i)] = new(t, Bold: true);
        foreach (var (i, g) in set.Gauges.Index())
        {
            var place = i % (Width / GaugeWidth); if (place == 0) { if (i > 0) Rows += GaugeHeight; Fit(GaugeHeight); }
            var row = i + 2; var part = g.Position ?? 0; double?[] arc = [part, 1 - part, 1];
            Cells[(row, left)] = new(g.Group ?? "כל הדוח"); Cells[(row, left + 1)] = new(g.Value, g.Format); Cells[(row, left + 2)] = new(g.Min, g.Format); Cells[(row, left + 3)] = new(g.Max, g.Format); Cells[(row, left + 4)] = new(g.Percent / 100, "0.0%");
            foreach (var (k, v) in arc.Index()) Cells[(row, left + 5 + k)] = new(v, "0.000");
            var color = g.Level switch { GaugeLevel.Bad => "CF4A3C", GaugeLevel.Middle => "E0A526", GaugeLevel.Good => "3A9A5F", _ => Colors[0] };
            var range = $"{_sheet}!${Letter(left + 5)}${row + 1}:${Letter(left + 7)}${row + 1}";
            var plot = $"<c:doughnutChart><c:varyColors val=\"1\"/><c:ser><c:idx val=\"0\"/><c:order val=\"0\"/>{Slice(0, color)}{Slice(1, "DDE3E6")}{Slice(2, null)}<c:val>{Numbers(range, arc, "0.000")}</c:val></c:ser><c:firstSliceAng val=\"270\"/><c:holeSize val=\"62\"/></c:doughnutChart>";
            var name = g.Group is null ? g.Title : $"{g.Title}: {g.Group}"; var percent = g.Percent is { } p ? $"{p.ToString("0.#", CultureInfo.InvariantCulture)}%" : g.Max is null ? g.MaxText : "";
            Place(ChartXml(name, plot, null, g.Text, percent), Rows, place * GaugeWidth, GaugeWidth, GaugeHeight, name);
        }
        Take(8);
        Rows += GaugeHeight;
        if (set.More > 0) notes.Insert(0, $"עוד {set.More:N0} ערכים לא מוצגים.");
    }

    private void Fit(int height) { if (Rows > _page && Rows + height - _page > PageRows) { Breaks.Add(Rows); _page = Rows; } }
    private void Take(int columns) { Columns = _data + columns; _data = Columns + 1; }

    private void Place(string xml, int row, int column, int width, int height, string name)
    {
        Charts.Add(xml); var id = Charts.Count;
        string Mark(string tag, int c, int r) => $"<xdr:{tag}><xdr:col>{c}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>{r}</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:{tag}>";
        _anchors.Append($"<xdr:twoCellAnchor>{Mark("from", column, row)}{Mark("to", column + width, row + height)}<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"{id + 1}\" name=\"Chart {id}\" descr=\"{Xml(name)}\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm><a:graphic><a:graphicData uri=\"{C}\"><c:chart xmlns:c=\"{C}\" xmlns:r=\"{Rel}\" r:id=\"rId{id}\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor>");
    }

    private static string ChartXml(string title, string plot, string? legend, params string[] more)
    {
        // מתחת לשם של מד כתובים הערך והאחוז
        string Line(string text, int size, bool bold) => $"<a:p><a:pPr algn=\"ctr\" rtl=\"1\"><a:defRPr/></a:pPr><a:r><a:rPr lang=\"he-IL\" sz=\"{size}\" b=\"{(bold ? 1 : 0)}\"/><a:t>{Xml(text)}</a:t></a:r></a:p>";
        var lines = more.Length == 0 ? Line(title, 1400, true) : Line(title, 1000, false) + Line(more[0], 1400, true) + string.Concat(more.Skip(1).Where(t => t.Length > 0).Select(t => Line(t, 900, false)));
        return $"""<c:chartSpace xmlns:c="{C}" xmlns:a="{A}" xmlns:r="{Rel}"><c:roundedCorners val="0"/><c:chart><c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/>{lines}</c:rich></c:tx><c:overlay val="0"/></c:title><c:autoTitleDeleted val="0"/><c:plotArea><c:layout/>{plot}</c:plotArea>{(legend is null ? "" : $"<c:legend><c:legendPos val=\"{legend}\"/><c:overlay val=\"0\"/></c:legend>")}<c:plotVisOnly val="1"/><c:dispBlanksAs val="gap"/></c:chart><c:spPr><a:solidFill><a:srgbClr val="FFFFFF"/></a:solidFill><a:ln w="9525"><a:solidFill><a:srgbClr val="D5DDE0"/></a:solidFill></a:ln></c:spPr></c:chartSpace>""";
    }

    /// <summary>בגרף שורות השמות מימין, הראשון למעלה, והשורות צומחות שמאלה, כמו על המסך.</summary>
    private static string Axes(bool bar, bool large, bool percent, bool edge)
    {
        static string Color(string hex) => $"<c:spPr><a:ln w=\"9525\"><a:solidFill><a:srgbClr val=\"{hex}\"/></a:solidFill></a:ln></c:spPr>";
        var order = $"<c:scaling><c:orientation val=\"{(bar ? "maxMin" : "minMax")}\"/></c:scaling><c:delete val=\"0\"/>";
        return $"<c:catAx><c:axId val=\"1\"/>{order}<c:axPos val=\"{(bar ? "r" : "b")}\"/><c:numFmt formatCode=\"General\" sourceLinked=\"0\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"low\"/>{Color("7A878E")}<c:crossAx val=\"2\"/><c:crosses val=\"autoZero\"/><c:auto val=\"0\"/><c:lblAlgn val=\"ctr\"/><c:lblOffset val=\"100\"/><c:noMultiLvlLbl val=\"1\"/></c:catAx>"
            + $"<c:valAx><c:axId val=\"2\"/>{order}<c:axPos val=\"{(bar ? "b" : "l")}\"/><c:majorGridlines>{Color("E3E8EA")}</c:majorGridlines><c:numFmt formatCode=\"{(percent ? "0%" : large ? "#,##0" : "General")}\" sourceLinked=\"0\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"nextTo\"/><c:spPr><a:ln><a:noFill/></a:ln></c:spPr><c:crossAx val=\"1\"/><c:crosses val=\"{(bar ? "max" : "autoZero")}\"/><c:crossBetween val=\"{(edge ? "midCat" : "between")}\"/></c:valAx>";
    }

    private static string Slice(int i, string? color) => $"<c:dPt><c:idx val=\"{i}\"/><c:bubble3D val=\"0\"/><c:spPr>{(color is null ? "<a:noFill/><a:ln><a:noFill/></a:ln>" : $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill><a:ln w=\"19050\"><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill></a:ln>")}</c:spPr></c:dPt>";
    private static string Labels(bool percent, bool place = true) => $"<c:dLbls>{(percent ? "<c:numFmt formatCode=\"0.0%\" sourceLinked=\"0\"/><c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>" : "")}{(place ? "<c:dLblPos val=\"outEnd\"/>" : "")}<c:showLegendKey val=\"0\"/><c:showVal val=\"{(percent ? 0 : 1)}\"/><c:showCatName val=\"0\"/><c:showSerName val=\"0\"/><c:showPercent val=\"{(percent ? 1 : 0)}\"/><c:showBubbleSize val=\"0\"/></c:dLbls>";

    private string Text(int row, int column, IReadOnlyList<string> values) => $"<c:strRef><c:f>{Xml(Down(row, column, values.Count))}</c:f><c:strCache><c:ptCount val=\"{values.Count}\"/>{string.Concat(values.Select((v, i) => $"<c:pt idx=\"{i}\"><c:v>{Xml(v)}</c:v></c:pt>"))}</c:strCache></c:strRef>";
    private string Numbers(int row, int column, IReadOnlyList<double?> values, string? format) => Numbers(Down(row, column, values.Count), values, format);
    private static string Numbers(string range, IReadOnlyList<double?> values, string? format) => $"<c:numRef><c:f>{Xml(range)}</c:f><c:numCache><c:formatCode>{Xml(format ?? "General")}</c:formatCode><c:ptCount val=\"{values.Count}\"/>{string.Concat(values.Select((v, i) => v is { } d ? $"<c:pt idx=\"{i}\"><c:v>{d.ToString("R", CultureInfo.InvariantCulture)}</c:v></c:pt>" : ""))}</c:numCache></c:numRef>";
    private string Down(int row, int column, int count) => $"{_sheet}!${Letter(column)}${row + 1}" + (count > 1 ? $":${Letter(column)}${row + count}" : "");
    private static string Xml(string s) => System.Security.SecurityElement.Escape(XlsxExporter.Clean(s));
    public static string Letter(int column) { var s = ""; for (var c = column + 1; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s; return s; }
}
