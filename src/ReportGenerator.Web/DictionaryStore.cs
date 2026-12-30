using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>
/// תיאורים בעברית. ב-Tables המפתח הוא "סכמה.טבלה". ב-Fields המפתח הוא שם שדה, שתקף בכל הטבלאות, או "סכמה.טבלה.שדה", שגובר עליו.
/// Topics משייך כל "סכמה.טבלה" לנושא שלפיו היא מופיעה ברשימה.
/// </summary>
public sealed record Descriptions(IReadOnlyDictionary<string, string> Tables, IReadOnlyDictionary<string, string> Fields, IReadOnlyDictionary<string, string>? Topics = null);

/// <summary>שומר את המילון בדיסק כקובץ JSON אחד, משותף לכל המסדים.</summary>
public sealed class DictionaryStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public DictionaryStore(IConfiguration config, IWebHostEnvironment env)
    {
        _file = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Reports:Dictionary"] ?? "App_Data/dictionary.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
    }

    public async Task<Descriptions> GetAsync(CancellationToken ct)
    {
        if (!File.Exists(_file)) return Clean(null);
        try { return Clean(JsonSerializer.Deserialize<Descriptions>(await File.ReadAllTextAsync(_file, ct), Json.Options)); }
        catch (JsonException) { throw new ReportException($"קובץ המילון פגום: {_file}"); }
    }

    public async Task<Descriptions> SaveAsync(Descriptions descriptions, CancellationToken ct)
    {
        var clean = Clean(descriptions);
        await _lock.WaitAsync(ct);
        try
        {
            await File.WriteAllTextAsync(_file + ".tmp", JsonSerializer.Serialize(clean, Json.Options), ct);
            File.Move(_file + ".tmp", _file, true);
        }
        finally { _lock.Release(); }
        return clean;
    }

    private static Descriptions Clean(Descriptions? d) => new(CleanPart(d?.Tables), CleanPart(d?.Fields), CleanPart(d?.Topics));

    private static SortedDictionary<string, string> CleanPart(IReadOnlyDictionary<string, string>? source)
    {
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source ?? new Dictionary<string, string>())
        {
            var text = new string((value ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (key.Trim().Length > 0 && text.Length > 0) result[key.Trim()] = text.Length > 100 ? text[..100] : text;
        }
        return result;
    }
}
