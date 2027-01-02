// דוגמה מלאה ל-API של מחולל הדוחות: רשימת דוחות, פרמטרים, הרצה, קריאת השורות, שמירה ל-Excel וטיפול בשגיאות.
//
//   set REPORT_API_KEY=המפתח מ-appsettings.Local.json של השרת
//   dotnet run                                                  רשימת הדוחות והפרמטרים שלהם
//   dotnet run -- "שם הדוח" From=2026-01-01 Customers=1,3       הרצה, הצגת השורות ושמירה ל-Excel
//
// השרת הוא http://localhost:5080, אלא אם REPORT_API_URL קובע אחרת.
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
var key = Environment.GetEnvironmentVariable("REPORT_API_KEY");
if (string.IsNullOrWhiteSpace(key)) { Console.Error.WriteLine("חסר משתנה הסביבה REPORT_API_KEY."); return 2; }

using var api = new ReportApi(Environment.GetEnvironmentVariable("REPORT_API_URL") ?? "http://localhost:5080", key);
try
{
    var reports = await api.ReportsAsync();
    if (args.Length == 0)
    {
        Console.WriteLine("מסדי נתונים: " + string.Join(", ", await api.DatabasesAsync()));
        foreach (var r in reports)
        {
            Console.WriteLine($"\n{r.Name}   {r.Id}");
            foreach (var p in r.Parameters) Console.WriteLine($"   {p.Name} ({p.Kind}){(p.Required ? " חובה" : "")}{(p.Multiple ? " כמה ערכים" : "")}{(p.Value is null ? "" : " ברירת מחדל: " + p.Value)}");
        }
        return 0;
    }

    var report = reports.FirstOrDefault(r => r.Name == args[0]) ?? throw new ReportApiException($"אין דוח בשם {args[0]}.");

    // שם=ערך. פרמטר שמקבל כמה ערכים נשלח כמערך.
    var values = new Dictionary<string, object?>();
    foreach (var arg in args.Skip(1))
    {
        var (name, value) = arg.Split('=', 2) is [var n, var v] ? (n, v) : throw new ReportApiException($"צריך לכתוב שם=ערך, ולא {arg}.");
        var parameter = report.Parameters.FirstOrDefault(p => p.Name == name) ?? throw new ReportApiException($"אין בדוח פרמטר בשם {name}.");
        values[name] = parameter.Multiple ? value.Split(',') : value;
    }

    // 1. התוצאה כנתונים. אחרי השורות עצמן (detail) מגיעות גם כותרות של קבוצות וסיכומים.
    var result = await api.RunAsync(report.Id, values);
    Console.WriteLine(string.Join(" | ", result.Columns.Select(c => c.Header)));
    foreach (var row in result.Rows.Take(20)) Console.WriteLine((row.Kind == "detail" ? "" : $"[{row.Kind}] {row.Text} ") + string.Join(" | ", row.Cells.Select(c => c.ToString())));
    Console.WriteLine($"{result.Rows.Count(r => r.Kind == "detail"):N0} שורות{(result.Truncated ? " (התוצאה נחתכה)" : "")}");
    foreach (var warning in result.Warnings ?? []) Console.WriteLine("אזהרה: " + warning);

    // 2. אותו דוח כקובץ: xlsx, csv, xml או rows
    var file = Path.GetFullPath("report.xlsx");
    await api.SaveAsync(report.Id, values, "xlsx", file);
    Console.WriteLine("נשמר: " + file);
    return 0;
}
catch (ReportApiException e) { Console.Error.WriteLine(e.Message); return 1; }
catch (HttpRequestException e) { Console.Error.WriteLine("אין תקשורת עם השרת: " + e.Message); return 1; }
catch (TaskCanceledException) { Console.Error.WriteLine("השרת לא ענה בזמן."); return 1; }

/// <summary>הלקוח. אפשר להעתיק אותו כמו שהוא לתוכנה אחרת.</summary>
public sealed class ReportApi : IDisposable
{
    private readonly HttpClient _http;

    public ReportApi(string address, string key)
    {
        _http = new HttpClient { BaseAddress = new Uri(address.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) }; // דוח גדול רץ כמה דקות
        _http.DefaultRequestHeaders.Add("X-Api-Key", key);
    }

    public Task<List<string>> DatabasesAsync() => ReadAsync<List<string>>(_http.GetAsync("api/v1/databases"));
    public Task<List<ReportInfo>> ReportsAsync() => ReadAsync<List<ReportInfo>>(_http.GetAsync("api/v1/reports"));

    /// <param name="database">null: המסד שנשמר בדוח.</param>
    public Task<ReportData> RunAsync(Guid id, IReadOnlyDictionary<string, object?> values, string? database = null) => ReadAsync<ReportData>(PostAsync(id, values, "json", database));

    public async Task SaveAsync(Guid id, IReadOnlyDictionary<string, object?> values, string format, string file, string? database = null)
    {
        using var response = await CheckedAsync(PostAsync(id, values, format, database));
        await using var target = File.Create(file);
        await response.Content.CopyToAsync(target);
    }

    private Task<HttpResponseMessage> PostAsync(Guid id, IReadOnlyDictionary<string, object?> values, string format, string? database) =>
        _http.PostAsJsonAsync($"api/v1/reports/{id}/run?format={format}{(database is null ? "" : "&database=" + Uri.EscapeDataString(database))}", new { parameters = values });

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> request)
    {
        using var response = await CheckedAsync(request);
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new ReportApiException("התשובה ריקה.");
    }

    /// <summary>כל שגיאה חוזרת כ-{"error": "הסבר"}: ‏400 פרמטר או דוח שגוי, 401 מפתח, 404 דוח לא קיים, 502 שגיאה מ-SQL Server.</summary>
    private static async Task<HttpResponseMessage> CheckedAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            string? message = null;
            try { message = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString(); } catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
            throw new ReportApiException(message ?? $"השרת החזיר {(int)response.StatusCode}.", response.StatusCode);
        }
    }

    public void Dispose() => _http.Dispose();
}

public sealed class ReportApiException(string message, HttpStatusCode? status = null) : Exception(message) { public HttpStatusCode? Status => status; }
public sealed record ReportInfo(Guid Id, string Name, string? Database, List<ReportParameterInfo> Parameters);
public sealed record ReportParameterInfo(string Name, string Kind, bool Required, bool Multiple, string? Value);
public sealed record ReportData(string Name, bool Truncated, List<string>? Warnings, List<ReportColumn> Columns, List<ReportRow> Rows);
public sealed record ReportColumn(string Header, string Kind);
public sealed record ReportRow(string Kind, int Level, string? Text, List<JsonElement> Cells);
