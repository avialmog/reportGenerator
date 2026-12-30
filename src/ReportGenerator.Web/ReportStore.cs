using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record SavedReport(Guid Id, ReportDefinition Definition, DateTime SavedAt);

/// <summary>שומר כל דוח כקובץ JSON. נשמרת ההגדרה בלבד, בלי נתונים.</summary>
public sealed class ReportStore
{
    private readonly string _folder;
    private readonly ILogger<ReportStore> _log;

    public ReportStore(IConfiguration config, IWebHostEnvironment env, ILogger<ReportStore> log)
    {
        _log = log;
        _folder = Path.Combine(env.ContentRootPath, config["Reports:Folder"] ?? "App_Data/reports");
        Directory.CreateDirectory(_folder);
    }

    private string PathOf(Guid id) => Path.Combine(_folder, id.ToString("N") + ".json");

    public async Task<IReadOnlyList<SavedReport>> ListAsync(CancellationToken ct)
    {
        var all = new List<SavedReport>();
        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
            try { all.Add(await ReadAsync(file, ct)); }
            catch (JsonException e) { _log.LogWarning(e, "קובץ דוח פגום: {File}", file); }
        return all.OrderBy(r => r.Definition.Name, StringComparer.CurrentCulture).ToList();
    }

    public async Task<SavedReport> GetAsync(Guid id, CancellationToken ct) =>
        File.Exists(PathOf(id)) ? await ReadAsync(PathOf(id), ct) : throw new KeyNotFoundException("הדוח לא נמצא.");

    public async Task<SavedReport> SaveAsync(Guid? id, ReportDefinition definition, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(definition.Name)) throw new ReportException("יש לתת שם לדוח לפני השמירה.");
        if (id is { } old && !File.Exists(PathOf(old))) throw new KeyNotFoundException("הדוח לא נמצא.");
        var saved = new SavedReport(id ?? Guid.NewGuid(), definition with { Name = definition.Name.Trim() }, DateTime.UtcNow);
        var temp = PathOf(saved.Id) + ".tmp"; // כתיבה לקובץ זמני, כדי שתקלה באמצע לא תשאיר דוח חצי כתוב
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(saved, Json.Options), ct);
        File.Move(temp, PathOf(saved.Id), true);
        return saved;
    }

    public void Delete(Guid id) => File.Delete(PathOf(id));

    private static async Task<SavedReport> ReadAsync(string file, CancellationToken ct) =>
        JsonSerializer.Deserialize<SavedReport>(await File.ReadAllTextAsync(file, ct), Json.Options) ?? throw new JsonException("קובץ ריק");
}
