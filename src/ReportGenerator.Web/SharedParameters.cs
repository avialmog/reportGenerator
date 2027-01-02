using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>
/// הפרמטרים הקבועים: מוגדרים פעם אחת ואפשר לסמן אותם בכל דוח. נשמרים ב-App_Data/parameters.json.
/// בדוח נשמר עותק של ההגדרה, וההגדרה המעודכנת מחליפה אותו בכל קריאה. כך שינוי חל גם על ה-API ועל תזמונים, ומחיקה לא שוברת דוחות קיימים.
/// </summary>
public sealed class SharedParameters(IConfiguration config, IWebHostEnvironment env)
{
    /// <summary>פרמטרים שמגיעים עם התוכנה. כל אחד נוסף לרשימה פעם אחת, ואחרי שמנהל שינה או מחק אותו הוא לא חוזר.</summary>
    private static readonly ReportParameter[] BuiltIn = [new("חודש_משכורת", "חודש משכורת", FieldKind.Month, "monthStart", Required: true, Shared: true)];
    private bool _offered;
    private const int Most = 200;
    private readonly string _file = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Reports:Parameters"] ?? "App_Data/parameters.json"));
    private readonly Lock _lock = new();
    private (DateTime Written, IReadOnlyList<ReportParameter> List)? _known;

    public IReadOnlyList<ReportParameter> All
    {
        get
        {
            lock (_lock)
            {
                Offer();
                if (!File.Exists(_file)) return [];
                var written = File.GetLastWriteTimeUtc(_file); if (_known is { } k && k.Written == written) return k.List;
                try { var list = JsonSerializer.Deserialize<List<ReportParameter>>(File.ReadAllText(_file), Json.Options) ?? []; _known = (written, list); return list; }
                catch (JsonException) { throw new ReportException($"קובץ הפרמטרים הקבועים פגום: {_file}"); }
            }
        }
    }

    /// <summary>מוסיף, או מחליף את אלה שכבר קיימים באותו שם. שני הצדדים של טווח נשלחים יחד.</summary>
    public IReadOnlyList<ReportParameter> Save(IReadOnlyList<ReportParameter> changed)
    {
        lock (_lock)
        {
            if (changed.Count == 0 || changed.Any(p => string.IsNullOrWhiteSpace(p?.Name) || p.Choice?.Options?.Any(o => o?.Value is null) == true)) throw new ReportException("חסר שם לפרמטר.");
            var all = All.ToList();
            foreach (var p in changed.Select(p => p with { Shared = true })) if (all.FindIndex(x => Same(x.Name, p.Name)) is >= 0 and var i) all[i] = p; else all.Add(p);
            if (all.Count > Most) throw new ReportException($"אפשר להגדיר עד {Most} פרמטרים קבועים.");
            if (changed.FirstOrDefault(p => p.RangeStart is { } start && !all.Any(x => Same(x.Name, start))) is { } half) throw new ReportException($"חסרה ההתחלה של הטווח {half.Name}.");
            ParameterResolver.Resolve(new ReportDefinition(null, [], Parameters: all.Select(p => p with { Required = false }).ToList()), null); // שמות, כפילויות וברירות מחדל
            return Write(all);
        }
    }

    /// <summary>מוחק מהרשימה, ובטווח את שני הצדדים. דוחות שמשתמשים בפרמטר שומרים את העותק שלהם.</summary>
    public IReadOnlyList<ReportParameter> Delete(string name)
    {
        lock (_lock)
        {
            var start = All.FirstOrDefault(p => Same(p.Name, name))?.RangeStart ?? name;
            return Write(All.Where(p => !Same(p.Name, name) && !Same(p.Name, start) && !Same(p.RangeStart, start)).ToList());
        }
    }

    public ReportDefinition Apply(ReportDefinition report)
    {
        if (report.Parameters?.Any(p => p.Shared) != true && report.Combine is null) return report;
        var all = All; if (all.Count == 0) return report;
        ReportDefinition One(ReportDefinition r) => r.Parameters?.Any(p => p.Shared) != true ? r : r with { Parameters = r.Parameters.Select(p => p.Shared ? all.FirstOrDefault(x => Same(x.Name, p.Name)) ?? p : p).ToList() };
        report = One(report);
        return report.Combine is null ? report : report with { Combine = report.Combine with { Parts = report.Combine.Parts.Select(p => p with { Report = One(p.Report) }).ToList() } };
    }

    private void Offer()
    {
        if (_offered) return;
        _offered = true; var done = _file + ".builtin";
        try
        {
            var before = File.Exists(done) ? File.ReadAllLines(done) : [];
            var fresh = BuiltIn.Where(p => !before.Contains(p.Name)).ToList(); if (fresh.Count == 0) return;
            var all = All; Write([.. all, .. fresh.Where(p => !all.Any(x => Same(x.Name, p.Name)))]);
            File.WriteAllLines(done, BuiltIn.Select(p => p.Name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // תיקייה לקריאה בלבד: בלי הפרמטרים המובנים
    }

    private IReadOnlyList<ReportParameter> Write(List<ReportParameter> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!); var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(all, Json.Options)); File.Move(temp, _file, true);
        _known = null; return all;
    }

    private static bool Same(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
