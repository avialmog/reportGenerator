using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;

namespace ReportGenerator.Core;

/// <summary>
/// JSON ו-XML לתוכנות אחרות: שורות הנתונים בלבד, בלי קבוצות וסיכומים, וגם השדות שלפיהם מקבצים מופיעים בכל שורה.
/// כמה תוצאות נכתבות לקובץ אחד, כל אחת בשם שלה.
/// </summary>
public static class DataExporter
{
    public static void Json(Stream output, IReadOnlyList<(string? Name, ReportResult Result)> results)
    {
        using var w = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        if (results.Count == 1) { Rows(results[0].Result); return; }
        w.WriteStartObject();
        foreach (var (name, r) in Unique(results.Select(r => r.Name ?? "")).Zip(results)) { w.WritePropertyName(name); Rows(r.Result); }
        w.WriteEndObject();

        void Rows(ReportResult r)
        {
            var columns = Shown(r); var names = Unique(columns.Select(i => r.Columns[i].Header));
            w.WriteStartArray();
            foreach (var row in r.Rows)
            {
                w.WriteStartObject();
                foreach (var (n, i) in names.Zip(columns))
                {
                    w.WritePropertyName(n);
                    switch (row[i])
                    {
                        case null: w.WriteNullValue(); break;
                        case bool b: w.WriteBooleanValue(b); break;
                        case byte or short or int or long: w.WriteNumberValue(Convert.ToInt64(row[i], CultureInfo.InvariantCulture)); break;
                        case decimal d: w.WriteNumberValue(d); break;
                        case double d when double.IsFinite(d): w.WriteNumberValue(d); break;
                        case float f when float.IsFinite(f): w.WriteNumberValue(f); break;
                        default: w.WriteStringValue(Text(row[i]!)); break;
                    }
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
    }

    /// <summary>שם השדה הוא שם האלמנט. רווח הופך לקו תחתון, ותו אחר שאסור בשם נכתב כמו ב-FOR XML של SQL Server. ערך ריק (NULL) לא נכתב.</summary>
    public static void Xml(Stream output, string? title, IReadOnlyList<(string? Name, ReportResult Result)> results)
    {
        using var w = XmlWriter.Create(output, new XmlWriterSettings { Indent = true, Encoding = new System.Text.UTF8Encoding(false) });
        w.WriteStartElement("report");
        if (!string.IsNullOrWhiteSpace(title)) w.WriteAttributeString("name", XlsxExporter.Clean(title));
        foreach (var (name, r) in results)
        {
            if (results.Count > 1) { w.WriteStartElement("query"); w.WriteAttributeString("name", XlsxExporter.Clean(name ?? "")); }
            var columns = Shown(r); var names = Unique(columns.Select(i => XmlConvert.EncodeLocalName(string.IsNullOrWhiteSpace(r.Columns[i].Header) ? "field" : r.Columns[i].Header.Trim().Replace(' ', '_'))!), "_");
            foreach (var row in r.Rows)
            {
                w.WriteStartElement("row");
                foreach (var (n, i) in names.Zip(columns)) if (row[i] is { } v) w.WriteElementString(n, XlsxExporter.Clean(Text(v)));
                w.WriteEndElement();
            }
            if (results.Count > 1) w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    private static List<int> Shown(ReportResult r) => Enumerable.Range(0, r.Columns.Count).Where(i => !r.Columns[i].Format.Hidden).ToList();

    internal static List<string> Unique(IEnumerable<string> names, string? separator = null)
    {
        var used = new HashSet<string>(); var result = new List<string>();
        foreach (var name in names) { var unique = name; for (var n = 2; !used.Add(unique); n++) unique = separator is null ? $"{name} ({n})" : $"{name}{separator}{n}"; result.Add(unique); }
        return result;
    }

    private static string Text(object v) => v switch
    {
        bool b => b ? "true" : "false",
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };
}
