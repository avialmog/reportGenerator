using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record SavedReport(Guid Id, ReportDefinition Definition, DateTime SavedAt, string? Owner = null);

/// <summary>
/// שומר כל דוח בדיסק כקובץ "שם הדוח_מזהה.rson". התוכן הוא JSON. נשמרת ההגדרה בלבד, בלי נתונים ובלי מחרוזת חיבור.
/// גרסאות קודמות שמרו עם הסיומת json. קובץ כזה נקרא כרגיל, והופך ל-rson בשמירה הבאה.
/// </summary>
public sealed class ReportStore
{
    public const string Extension = ".rson";
    private const string Older = ".json";
    private readonly string _path;
    /// <summary>התיקייה נוצרת מחדש גם אם נמחקה בזמן שהתוכנה פועלת.</summary>
    private string Folder => Directory.CreateDirectory(_path).FullName;
    private readonly ILogger<ReportStore> _log;
    private readonly SharedParameters? _shared;
    private readonly SemaphoreSlim _write = new(1, 1);

    public ReportStore(IConfiguration config, IWebHostEnvironment env, ILogger<ReportStore> log, SharedParameters? shared = null)
    {
        (_log, _shared) = (log, shared);
        _path = Path.Combine(env.ContentRootPath, config["Reports:Folder"] ?? "App_Data/reports");
    }

    /// <summary>המזהה בסוף שם הקובץ קובע, כך שאפשר למצוא דוח גם אחרי ששמו השתנה.</summary>
    private string? Find(Guid id) => Files($"*{id:N}").FirstOrDefault();
    private IEnumerable<string> Files(string name) => Directory.EnumerateFiles(Folder, name + Extension).Concat(Directory.EnumerateFiles(Folder, name + Older));

    public async Task<IReadOnlyList<SavedReport>> ListAsync(CancellationToken ct)
    {
        var all = new List<SavedReport>(); var seen = new HashSet<Guid>();
        foreach (var file in Files("*"))
        {
            if (IdOf(file) is not { } id || !seen.Add(id)) continue; // אותו דוח בשתי הסיומות: החדשה קובעת
            try { all.Add(await ReadAsync(file, ct)); }
            catch (Exception e) when (e is JsonException or IOException) { _log.LogWarning(e, "לא ניתן לקרוא את קובץ הדוח {File}", file); }
        }
        return all.OrderBy(r => r.Definition.Name, StringComparer.CurrentCulture).ToList();
    }

    public async Task<SavedReport> GetAsync(Guid id, CancellationToken ct) =>
        Find(id) is { } file ? await ReadAsync(file, ct) : throw new KeyNotFoundException("הדוח לא נמצא.");

    public async Task<SavedReport> SaveAsync(Guid? id, ReportDefinition definition, CancellationToken ct, UserAccess? user = null)
    {
        if (string.IsNullOrWhiteSpace(definition.Name)) throw new ReportException("יש לתת שם לדוח לפני השמירה.");
        await DemandScriptsAsync(definition, user, ct);
        await _write.WaitAsync(ct);
        try
        {
            var owner = user?.Name;
            if (id is { } existing) { var old = await GetAsync(existing, ct); DemandOwner(old, user); owner = old.Owner; }
            return await WriteAsync(id, definition with { Name = definition.Name.Trim() }, owner, ct);
        }
        finally { _write.Release(); }
    }

    /// <summary>קולט קובץ שהורד מהמערכת, או הגדרת דוח בלבד. תמיד נוצר דוח חדש, ודוח קיים לא נדרס.</summary>
    public async Task<SavedReport> ImportAsync(JsonElement file, CancellationToken ct, UserAccess? user = null)
    {
        ReportDefinition? d = null;
        try
        {
            if (file.ValueKind == JsonValueKind.Object)
                d = (file.TryGetProperty("definition", out var inner) ? inner : file).Deserialize<ReportDefinition>(Json.Options);
        }
        catch (JsonException) { }
        if (d is null || !IsComplete(d)) throw new ReportException("הקובץ אינו קובץ דוח תקין.");
        await DemandScriptsAsync(d, user, ct);

        await _write.WaitAsync(ct);
        try
        {
            var names = (await ListAsync(ct)).Select(r => r.Definition.Name!).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var wanted = string.IsNullOrWhiteSpace(d.Name) ? "דוח" : d.Name.Trim();
            var name = wanted;
            for (var n = 2; names.Contains(name); n++) name = $"{wanted} ({n})";
            return await WriteAsync(null, d with { Name = name }, user?.Name, ct);
        }
        finally { _write.Release(); }
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct, UserAccess? user = null)
    {
        if (Find(id) is null) return;
        if (user is { IsAdmin: false }) DemandOwner(await GetAsync(id, ct), user);
        foreach (var file in Files($"*{id:N}").ToList()) File.Delete(file);
    }

    /// <summary>
    /// מי שאין לו הרשאה לכתוב סקריפטים יכול להריץ ולשמור רק סקריפט שכבר נמצא, מילה במילה, בדוח שמור. הממשק שולח את הדוח עצמו ולא את המזהה שלו, ולכן זה נבדק כאן.
    /// </summary>
    public async Task DemandScriptsAsync(ReportDefinition report, UserAccess? user, CancellationToken ct)
    {
        if (user is null || user.AllowScripts) return;
        var used = ReportScripts.Of(report).ToHashSet(); if (used.Count == 0) return;
        used.ExceptWith((await ListAsync(ct)).SelectMany(r => ReportScripts.Of(r.Definition)));
        if (used.Count > 0) throw new ReportException("למשתמש הזה אין הרשאה לכתוב או לשנות סקריפטים. אפשר להריץ סקריפטים שכבר נמצאים בדוחות שמורים.");
    }

    /// <summary>כל משתמש יכול להריץ דוח שמור, אבל רק מי שיצר אותו, או מנהל, יכול לשנות או למחוק.</summary>
    private static void DemandOwner(SavedReport report, UserAccess? user)
    {
        if (user is null || user.IsAdmin || string.Equals(report.Owner, user.Name, StringComparison.OrdinalIgnoreCase)) return;
        throw new ReportException("את הדוח הזה יכול לשנות רק מי שיצר אותו. אפשר לשמור עותק: לוחצים על חדש, או מורידים ומעלים את הקובץ.");
    }

    public static string CleanName(string? name)
    {
        var clean = new string((name ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c) && !"\\/:*?\"<>|".Contains(c) && !char.IsControl(c)).ToArray()).Trim(' ', '.');
        // מגבלת אורך השם בדיסק היא בבתים, ואות עברית תופסת שניים
        return clean.Length == 0 ? "דוח" : clean.Length > 80 ? clean[..80].Trim() : clean;
    }

    private async Task<SavedReport> WriteAsync(Guid? id, ReportDefinition definition, string? owner, CancellationToken ct)
    {
        var old = id is { } existing ? Find(existing) ?? throw new KeyNotFoundException("הדוח לא נמצא.") : null;
        var saved = new SavedReport(id ?? Guid.NewGuid(), definition, DateTime.UtcNow, owner);
        var path = Path.Combine(Folder, $"{CleanName(definition.Name)}_{saved.Id:N}{Extension}");
        var temp = path + ".tmp"; // כתיבה לקובץ זמני, כדי שתקלה באמצע לא תשאיר דוח חצי כתוב
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(saved, Json.Options), ct);
        File.Move(temp, path, true);
        if (old is not null && Path.GetFullPath(old) != Path.GetFullPath(path)) File.Delete(old); // שם הדוח או הסיומת השתנו
        return saved;
    }

    private static Guid? IdOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return name.Length >= 32 && Guid.TryParseExact(name[^32..], "N", out var id) ? id : null;
    }

    private async Task<SavedReport> ReadAsync(string file, CancellationToken ct)
    {
        var saved = JsonSerializer.Deserialize<SavedReport>(await File.ReadAllTextAsync(file, ct), Json.Options);
        if (saved?.Definition is null || !IsComplete(saved.Definition)) throw new JsonException("חסרה הגדרת דוח");
        return saved with { Id = IdOf(file) ?? saved.Id, Definition = _shared?.Apply(saved.Definition) ?? saved.Definition };
    }

    /// <summary>קובץ שנערך ביד יכול להיות JSON תקין ועדיין לחסור ערכים שהקוד מסתמך עליהם.</summary>
    private static bool IsComplete(ReportDefinition d) =>
        (d.Fields is { Count: > 0 } || d.Procedure?.Id is not null || d.Sql is not null || d.Combine?.Parts is { Count: > 0 })
        && (d.Combine is null || All(d.Combine.Parts, p => p.Name is not null && p.Report is { Combine: null } r && IsComplete(r)))
        && All(d.Fields, f => f.Table is not null && f.Column is not null && All(f.Functions, x => x.Name is not null) && (f.Calc is not { } c || IsComplete(c)))
        && All(d.Links, l => l.Left is not null && l.Right is not null && All(l.Columns, p => p.Left is not null && p.Right is not null))
        && All(d.Filters, f => f.Table is not null && f.Column is not null) && All(d.FilterGroups, _ => true)
        && All(d.Parameters, p => p.Name is not null && All(p.Choice?.Options, o => o.Value is not null)) && All(d.Procedure?.Arguments, a => a.Name is not null)
        && All(d.Sorts, _ => true) && All(d.Totals, _ => true) && All(d.Gauges, _ => true)
        && All(d.Groups, g => All(g.Header, _ => true) && All(g.Footer, _ => true));

    internal static bool IsComplete(CalcTable c) => c.Table is not null && All(c.Values, v => v.Column is not null) && All(c.Keys, k => k.Column is not null && k.Table is not null && k.Field is not null) && All(c.Conditions, f => f.Column is not null)
        && (c.Period is null || c.Period is { Column: not null, From: not null, To: not null }) && (c.Spread?.Values?.All(v => v is not null) ?? true) && (c.Pick is null || c.Pick.Plus is not null && c.Pick.Plus.Concat(c.Pick.Minus ?? []).All(v => v is not null));

    private static bool All<T>(IReadOnlyList<T>? list, Func<T, bool> ok) where T : class => list is null || list.All(x => x is not null && ok(x));
}
