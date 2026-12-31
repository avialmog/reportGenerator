using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>שדה מחושב ששמור ברשימת השדות, לשימוש בכל הדוחות.</summary>
public sealed record SavedFormula(string Name, string Formula);
/// <summary>שדה שמסכם טבלה אחרת, ששמור לשימוש בכל הדוחות. בלי Pick: כל דוח פורס אותו מחדש.</summary>
public sealed record SavedCalc(string Name, CalcTable Calc);

/// <summary>
/// תיאורים בעברית. ב-Tables המפתח הוא "סכמה.טבלה". ב-Fields המפתח הוא שם שדה, שתקף בכל הטבלאות, או "סכמה.טבלה.שדה", שגובר עליו.
/// Topics משייך כל "סכמה.טבלה" לנושא שלפיו היא מופיעה ברשימה.
/// </summary>
public sealed record Descriptions(IReadOnlyDictionary<string, string> Tables, IReadOnlyDictionary<string, string> Fields, IReadOnlyDictionary<string, string>? Topics = null,
    IReadOnlyList<SavedLink>? Links = null, Catalog? Catalog = null,
    IReadOnlyDictionary<string, NumberDate>? Dates = null, IReadOnlyList<SavedFormula>? Formulas = null, IReadOnlyList<SavedCalc>? Calcs = null)
{
    /// <summary>רק התיאורים של מה שמותר למשתמש לראות.</summary>
    public Descriptions For(DatabaseSchema visible)
    {
        var tables = visible.Tables.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fields = visible.Tables.SelectMany(t => t.Columns.SelectMany(c => new[] { c.Name, $"{t.Id}.{c.Name}" })).ToHashSet(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, string> Only(IReadOnlyDictionary<string, string>? d, HashSet<string> keys) => (d ?? new Dictionary<string, string>()).Where(x => keys.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
        return new Descriptions(Only(Tables, tables), Only(Fields, fields), Only(Topics, tables), (Links ?? []).Where(l => tables.Contains(l.Left) && tables.Contains(l.Right)).ToList(),
            Formulas: (Formulas ?? []).Where(f => { try { Formula.Tables(visible, f.Formula); return true; } catch (ReportException) { return false; } }).ToList(),
            Calcs: (Calcs ?? []).Where(c => tables.Contains(c.Calc.Table) && c.Calc.OuterTables().All(tables.Contains)).ToList());
    }
}

/// <summary>שומר את המילון בדיסק כקובץ JSON אחד, משותף לכל המסדים.</summary>
public sealed class DictionaryStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private sealed record Cached(DateTime Time, Descriptions Value);
    private Cached? _cached;

    public DictionaryStore(IConfiguration config, IWebHostEnvironment env)
    {
        _file = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Reports:Dictionary"] ?? "App_Data/dictionary.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
    }

    public async Task<Descriptions> GetAsync(CancellationToken ct)
    {
        // הקובץ נקרא שוב רק כשהוא השתנה, גם אם ערכו אותו מחוץ לתוכנה
        var time = File.Exists(_file) ? File.GetLastWriteTimeUtc(_file) : DateTime.MinValue;
        if (_cached is { } c && c.Time == time) return c.Value;
        try
        {
            var value = Clean(time == DateTime.MinValue ? null : JsonSerializer.Deserialize<Descriptions>(await File.ReadAllTextAsync(_file, ct), Json.Options));
            _cached = new(time, value);
            return value;
        }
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
            _cached = null;
        }
        finally { _lock.Release(); }
        return clean;
    }

    private static Descriptions Clean(Descriptions? d) => new(CleanPart(d?.Tables), CleanPart(d?.Fields), CleanPart(d?.Topics),
        (d?.Links ?? []).Where(l => l?.Left is not null && l.Right is not null && l.Columns is { Count: > 0 } && l.Columns.All(p => p?.Left is not null && p.Right is not null)).ToList(),
        new Catalog(d?.Catalog?.OnlyTopics ?? false, d?.Catalog?.HiddenTables ?? [], d?.Catalog?.HiddenFields ?? []),
        new Dictionary<string, NumberDate>((d?.Dates ?? new Dictionary<string, NumberDate>()).Where(x => x.Value != NumberDate.None).DistinctBy(x => x.Key, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase),
        (d?.Formulas ?? []).Where(f => !string.IsNullOrWhiteSpace(f?.Name) && !string.IsNullOrWhiteSpace(f.Formula)).DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
        (d?.Calcs ?? []).Where(c => !string.IsNullOrWhiteSpace(c?.Name) && c.Calc is not null && ReportStore.IsComplete(c.Calc)).DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList());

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
