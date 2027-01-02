using System.Data.Common;
using System.Text;
using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>
/// הפעלה של דוח שמור מתוכנה אחרת, בשורת הפקודה. עם ‎--output הדוח נשמר לקובץ בלי חלון, ובלעדיו נפתח החלון עם הדוח והערכים.
/// </summary>
public sealed record ExternalRun(string Report, IReadOnlyDictionary<string, string?> Values, string? Output, string? Format, string? Database, bool Last, bool Run, string? Log)
{
    public const int Ok = 0, Failed = 1, BadArguments = 2;
    public const string Usage = """
        ReportGenerator.exe --report "שם הדוח או המזהה שלו" [אפשרויות]
          --param "שם=ערך"     ערך לפרמטר. חוזרים עליו לכל פרמטר, וגם לכמה ערכים של אותו פרמטר
          --output קובץ        שמירה לקובץ בלי לפתוח חלון: xlsx, csv, xml או json
          --format סוג         סוג הקובץ, כשהסיומת שלו אחרת
          --database שם        הרצה על מסד אחר מזה שנשמר בדוח
          --last               פרמטר שלא נשלח מקבל את הערך מההרצה האחרונה, ולא את ברירת המחדל
          --no-run             רק לפתוח את הדוח בחלון, בלי להריץ
          --log קובץ           לכאן נכתבת השגיאה, אם יש
        קוד היציאה: 0 הצליח, 1 הדוח נכשל, 2 שגיאה בשורת הפקודה.
        """;

    public static bool Wanted(string[] args) => args.Contains("--report");

    public static ExternalRun Parse(string[] args)
    {
        string? report = null, output = null, format = null, database = null, log = null; var (last, run) = (false, true); var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ReportException($"אחרי {args[i]} חסר ערך.");
            switch (args[i])
            {
                case "--report": report = Next(); break;
                case "--output": output = Next(); break;
                case "--format": format = Next().ToLowerInvariant(); break;
                case "--database": database = Next(); break;
                case "--log": log = Next(); break;
                case "--last": last = true; break;
                case "--no-run": run = false; break;
                case "--param":
                    var p = Next(); var at = p.IndexOf('='); if (at < 1) throw new ReportException($"פרמטר כותבים כך: --param \"שם=ערך\". התקבל: {p}");
                    var name = p[..at].Trim().TrimStart('@'); if (!values.TryGetValue(name, out var list)) values[name] = list = []; list.Add(p[(at + 1)..]); break;
                default: throw new ReportException($"האפשרות {args[i]} לא מוכרת.");
            }
        }
        if (string.IsNullOrWhiteSpace(report)) throw new ReportException("חסר שם הדוח אחרי --report.");
        if (output is not null)
        {
            format ??= Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
            if (format is not ("xlsx" or "csv" or "xml" or "json")) throw new ReportException("סוג הקובץ צריך להיות xlsx, csv, xml או json. אפשר לקבוע אותו בסיומת של הקובץ או עם --format.");
        }
        return new(report.Trim(), values.ToDictionary(v => v.Key, v => v.Value.Count > 1 ? JsonSerializer.Serialize(v.Value) : (string?)v.Value[0], StringComparer.OrdinalIgnoreCase), output, format, database, last, run, log);
    }

    /// <summary>אותם ערכים כחלק מכתובת של הממשק. כך גם קישור באתר פותח דוח.</summary>
    public string Query()
    {
        var parts = new List<(string, string)> { ("report", Report) };
        if (Database is not null) parts.Add(("database", Database)); if (Last) parts.Add(("last", "1")); if (!Run) parts.Add(("run", "0"));
        parts.AddRange(Values.Select(v => ("p." + v.Key, v.Value ?? "")));
        return string.Join("&", parts.Select(p => $"{Uri.EscapeDataString(p.Item1)}={Uri.EscapeDataString(p.Item2)}"));
    }

    /// <summary>מוצא דוח לפי מזהה או לפי שם.</summary>
    public static async Task<SavedReport> FindAsync(ReportStore store, string report, CancellationToken ct)
    {
        if (Guid.TryParse(report, out var id)) return await store.GetAsync(id, ct);
        var found = (await store.ListAsync(ct)).Where(r => string.Equals(r.Definition.Name, report, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count switch { 1 => found[0], 0 => throw new ReportException($"אין דוח שמור בשם {report}."), _ => throw new ReportException($"יש {found.Count} דוחות בשם {report}. יש לשלוח את המזהה: {string.Join(", ", found.Select(r => r.Id))}.") };
    }

    /// <summary>הערכים להרצה. שם שלא קיים בדוח הוא שגיאה, כי אחרת טעות כתיב הייתה מבטלת סינון בשקט.</summary>
    public async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(SavedReport saved, SqlServerDatabase database, CancellationToken ct)
    {
        var known = Combiner.Parameters(saved.Definition).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Values.Keys.FirstOrDefault(k => !known.Contains(k)) is { } unknown) throw new ReportException($"לדוח אין פרמטר בשם {unknown}.{(known.Count > 0 ? $" הפרמטרים שלו: {string.Join(", ", known)}." : "")}");
        if (!Last) return Values;
        var all = new Dictionary<string, string?>((await database.LastValuesAsync(Database ?? saved.Definition.Database, saved.Id, Environment.UserName, ct)).Values.Where(v => known.Contains(v.Key)), StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in Values) all[k] = v;
        return all;
    }

    public async Task SaveAsync(IServiceProvider services, CancellationToken ct)
    {
        var saved = await FindAsync(services.GetRequiredService<ReportStore>(), Report, ct);
        var values = await ValuesAsync(saved, services.GetRequiredService<SqlServerDatabase>(), ct); var runner = services.GetRequiredService<ReportRunner>();
        var report = (Database is null ? saved.Definition : saved.Definition with { Database = Database }).Active();
        var runs = report.Combine?.Mode == CombineMode.Separate ? await runner.RunSeparateAsync(UserAccess.Full, report, values, runner.ExportRows, null, false, ct)
            : [(report.Name, await runner.RunAsync(UserAccess.Full, report, values, runner.ExportRows, null, false, ct))];
        if (Format == "csv" && runs.Count > 1) throw new ReportException("בדוח הזה יש כמה טבלאות, ובקובץ CSV יש מקום לאחת. אפשר לשמור אותו כ-xlsx, כ-xml או כ-json.");
        var file = ExportFiles.Create(runs, Format!, report.Name, new ExportOptions(SheetName: report.Name), ReportHeading.Of(report, runs.Min(r => r.Run.At), Environment.UserName));
        var path = Path.GetFullPath(Output!); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp"; await File.WriteAllBytesAsync(temp, file.Content, ct); File.Move(temp, path, true); // תוכנה שמחכה לקובץ לא תראה אותו חצי כתוב
    }

    /// <summary>מריץ ושומר לקובץ, ומחזיר את קוד היציאה. השגיאה נכתבת ל-error, ולקובץ של ‎--log אם נשלח.</summary>
    public static int SaveToFile(string[] args, Func<WebApplication> build, TextWriter error)
    {
        ExternalRun? run = null;
        try
        {
            run = Parse(args); var app = build(); // השרת נבנה ולא מופעל: אין כתובת פתוחה, והתזמונים לא רצים
            try { Task.Run(() => run.SaveAsync(app.Services, CancellationToken.None)).GetAwaiter().GetResult(); } finally { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            return Ok;
        }
        catch (Exception e)
        {
            var text = e switch { DbException => "שגיאה ממסד הנתונים: " + e.Message, _ => e.Message };
            try { error.WriteLine(text); } catch (IOException) { }
            var log = run?.Log ?? (Array.IndexOf(args, "--log") is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null);
            if (log is not null) try { File.WriteAllText(log, text + Environment.NewLine, new UTF8Encoding(true)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return run is null ? BadArguments : Failed;
        }
    }
}
