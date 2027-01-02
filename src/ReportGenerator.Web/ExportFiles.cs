using System.IO.Compression;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>הופך תוצאה של דוח, או כמה תוצאות, לקובץ אחד.</summary>
public static class ExportFiles
{
    public static LetterFile Create(IReadOnlyList<(string? Name, RunOutcome Run)> runs, string format, string? name, ExportOptions options, ReportHeading? heading)
    {
        RunProgress.Stage("file");
        var clean = ReportStore.CleanName(name);
        var stream = new MemoryStream();
        switch (format.ToLowerInvariant())
        {
            case "csv" when runs.Count == 1:
                CsvExporter.Write(stream, runs[0].Run.Layout, options);
                return new(stream.ToArray(), clean + ".csv", "text/csv; charset=utf-8");
            case "csv": // בקובץ CSV יש מקום לטבלה אחת, ולכן כמה תוצאות הן כמה קבצים
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                    foreach (var (i, r) in runs.Index()) { using var file = zip.CreateEntry($"{i + 1} {ReportStore.CleanName(r.Name)}.csv").Open(); CsvExporter.Write(file, r.Run.Layout, options); }
                return new(stream.ToArray(), clean + ".zip", "application/zip");
            case "xlsx":
                List<(string? Name, ReportLayout Layout)> sheets = runs.Count == 1 ? [(options.SheetName, runs[0].Run.Layout)] : [.. runs.Select(r => (r.Name, r.Run.Layout))];
                var charts = runs.Select(r => r.Run.Gauges).ToList();
                if (runs.Count == 1 && runs[0].Run.Look?.Pivot is { } pivot) { sheets.Add(("טבלת ציר", pivot.Layout)); charts.Add([]); }
                XlsxExporter.Write(stream, sheets, options, heading, charts);
                return new(stream.ToArray(), clean + ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            case "json":
                DataExporter.Json(stream, runs.Select(r => (r.Name, r.Run.Raw)).ToList());
                return new(stream.ToArray(), clean + ".json", "application/json; charset=utf-8");
            case "xml":
                DataExporter.Xml(stream, name, runs.Select(r => (r.Name, r.Run.Raw)).ToList());
                return new(stream.ToArray(), clean + ".xml", "application/xml; charset=utf-8");
            default: throw new ReportException("סוג הקובץ לא מוכר.");
        }
    }
}
