using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>View: כמו שהדוח נשמר, למשל כטבלת ציר.</summary>
public enum TileKind { Chart, Number, Table, View }

/// <summary>אריח אחד: מה להציג מתוך דוח שמור. Chart הוא המקום ברשימת הגרפים, ו-Field המקום ברשימת השדות.</summary>
/// <param name="Column">שם השדה, כדי למצוא אותו גם אחרי שסדר השדות בדוח השתנה.</param>
/// <param name="Width">כמה מתוך ארבע העמודות של הלוח.</param>
public sealed record DashboardTile(Guid Report, TileKind Show = TileKind.Chart, int? Chart = null, int? Field = null, string? Column = null, Summary Function = Summary.Sum, string? Title = null, int Width = 2);

/// <summary>Database: כל הדוחות רצים על המסד הזה. null: כל דוח על המסד שנשמר בו. Refresh: בדקות, ו-0 הוא בלי רענון.</summary>
public sealed record Dashboard(Guid Id, string? Name, IReadOnlyList<DashboardTile> Tiles, string? Database = null, IReadOnlyDictionary<string, string?>? Values = null, int Refresh = 0, string? Owner = null);

/// <param name="Text">הערך של אריח מספר.</param>
public sealed record TileResult(GaugeSet? Chart = null, string? Text = null, string? Label = null, string? Error = null);

/// <summary>הלוחות נשמרים ב-App_Data/dashboards.json. נשמר רק מה להציג, בלי נתונים.</summary>
public sealed class DashboardStore(IConfiguration config, IWebHostEnvironment env)
{
    public const int MaxTiles = 24, TileRows = 100;
    private const int Most = 500;
    private readonly string _file = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Reports:Dashboards"] ?? "App_Data/dashboards.json"));
    private readonly Lock _lock = new();

    public IReadOnlyList<Dashboard> All { get { lock (_lock) return Read().OrderBy(d => d.Name, StringComparer.CurrentCulture).ToList(); } }
    public Dashboard Get(Guid id) { lock (_lock) return Read().FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException("הלוח לא נמצא."); }
    public static bool CanEdit(Dashboard d, UserAccess user) => user.IsAdmin || string.Equals(d.Owner, user.Name, StringComparison.OrdinalIgnoreCase);

    public Dashboard Save(Dashboard d, UserAccess user)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) throw new ReportException("יש לתת שם ללוח לפני השמירה.");
        if (d.Name.Trim().Length > 100) throw new ReportException("שם הלוח ארוך מדי.");
        if (d.Tiles is null || d.Tiles.Any(t => t is null || t.Report == Guid.Empty)) throw new ReportException("ההגדרה של הלוח לא שלמה.");
        if (d.Tiles.Count > MaxTiles) throw new ReportException($"אפשר להציג עד {MaxTiles} אריחים בלוח.");
        lock (_lock)
        {
            var all = Read(); var old = d.Id == Guid.Empty ? null : Get(d.Id); if (old is not null) Demand(old, user);
            if (old is null && all.Count >= Most) throw new ReportException($"אפשר לשמור עד {Most} לוחות.");
            var saved = d with { Id = old?.Id ?? Guid.NewGuid(), Name = d.Name.Trim(), Owner = old is null ? user.Name : old.Owner, Refresh = Math.Clamp(d.Refresh, 0, 1440), Tiles = d.Tiles.Select(t => t with { Width = Math.Clamp(t.Width, 1, 4) }).ToList() };
            Write([.. all.Where(x => x.Id != saved.Id), saved]);
            return saved;
        }
    }

    public void Delete(Guid id, UserAccess user) { lock (_lock) { Demand(Get(id), user); Write(Read().Where(d => d.Id != id).ToList()); } }

    private static void Demand(Dashboard d, UserAccess user) { if (!CanEdit(d, user)) throw new ReportException("את הלוח הזה יכול לשנות רק מי שיצר אותו. אפשר לשמור עותק בשם אחר."); }

    private List<Dashboard> Read()
    {
        if (!File.Exists(_file)) return [];
        try { if (JsonSerializer.Deserialize<List<Dashboard>>(File.ReadAllText(_file), Json.Options) is { } all && all.All(d => d?.Tiles is not null && d.Tiles.All(t => t is not null))) return all; }
        catch (JsonException) { }
        throw new ReportException($"קובץ הלוחות פגום: {_file}"); // בלי זה השמירה הבאה הייתה מוחקת את כולם
    }

    private void Write(List<Dashboard> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!); var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(all, Json.Options)); File.Move(temp, _file, true);
    }
}

/// <summary>הופך דוח שמור ואריחים שלו להרצה אחת, ואת התוצאה שלה בחזרה לאריחים.</summary>
public sealed record DashboardPlan(ReportDefinition Report, IReadOnlyDictionary<string, string?> Values, IReadOnlyList<DashboardTile> Tiles, IReadOnlyList<int> Charts, IReadOnlyList<int?> Fields)
{
    public static DashboardPlan Of(ReportDefinition saved, string? database, IReadOnlyDictionary<string, string?>? values, IReadOnlyList<DashboardTile> tiles)
    {
        if (saved.Combine?.Mode == CombineMode.Separate) throw new ReportException("בדוח הזה כל שאילתה מוצגת לחוד. בלוח מציגים כל אחד מהדוחות שלו בנפרד.");
        var gauges = saved.Gauges ?? [];
        // גרף ששדה שלו סומן לא פעיל נופל ב-Active, ולכן נבדק מראש מי מהם יישאר
        var charts = tiles.Where(t => t.Show == TileKind.Chart).Select(t => t.Chart ?? 0).Distinct().Where(i => i >= 0 && i < gauges.Count && (saved with { Gauges = [gauges[i]] }).Active().Gauges!.Count == 1).ToList();
        var report = (saved with { Gauges = charts.Select(i => gauges[i]).ToList(), View = tiles.Any(t => t.Show == TileKind.View) ? saved.View : null, Database = string.IsNullOrWhiteSpace(database) ? saved.Database : database }).Active();
        var active = (saved.Fields ?? []).Index().Where(f => !f.Item.Disabled).Select(f => f.Index).ToList();
        int? Field(DashboardTile t)
        {
            if (t.Show != TileKind.Number) return null;
            var all = saved.Fields ?? []; bool Is(int i) => i >= 0 && i < all.Count && (t.Column is null || all[i].Column.Equals(t.Column, StringComparison.OrdinalIgnoreCase));
            var at = t.Field is { } f && Is(f) ? f : t.Column is null ? -1 : all.ToList().FindIndex(x => x.Column.Equals(t.Column, StringComparison.OrdinalIgnoreCase));
            return active.IndexOf(at) is >= 0 and var i ? i : null;
        }
        // הלוח שולח את הערכים של כל הדוחות שבו, וכל דוח מקבל את שלו בשם שמוגדר אצלו
        var sent = new Dictionary<string, string?>(values ?? new Dictionary<string, string?>(), StringComparer.OrdinalIgnoreCase); var used = new Dictionary<string, string?>();
        foreach (var p in Combiner.Parameters(report)) if (sent.TryGetValue(p.Name, out var v)) used[p.Name] = v;
        return new(report, used, tiles, charts, tiles.Select(Field).ToList());
    }

    public IReadOnlyList<TileResult> Results(RunOutcome run) => Tiles.Select((t, i) =>
    {
        if (t.Show == TileKind.Chart) return Charts.ToList().IndexOf(t.Chart ?? 0) is >= 0 and var at && at < run.Gauges.Count ? new TileResult(run.Gauges[at]) : new(Error: "הגרף לא נמצא בדוח, או שאחד השדות שלו לא פעיל.");
        if (t.Show != TileKind.Number) return new();
        if (Fields[i] is not { } field || field >= run.Raw.Columns.Count) return new(Error: "השדה לא נמצא בדוח, או שהוא לא פעיל.");
        var (text, label) = ViewBuilder.Number(run.Raw, field, t.Function); return new(Text: text, Label: label);
    }).ToList();
}
