using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>Values: ערכים לפרמטרים. תאריך יכול להיות יחסי, כמו monthStart, ואז הוא מחושב בכל ריצה. פרמטר שחסר כאן מקבל את ברירת המחדל שלו. Format: ‏xlsx,‏ csv,‏ json,‏ xml או letters.</summary>
public sealed record Schedule(Guid Id, string? Name, Guid ReportId, ScheduleTime When, string Format = "xlsx", string? Database = null, IReadOnlyDictionary<string, string?>? Values = null, bool Enabled = true, int Keep = 30, string? Owner = null, MailSettings? Mail = null);

/// <summary>מה קרה בריצה האחרונה, ומתי הבאה. Files הם הקבצים שהתזמון יצר, מהחדש לישן. הזמנים ב-UTC.</summary>
public sealed record ScheduleState(DateTime? Due = null, DateTime? LastAt = null, string? Error = null, string? Note = null, long Rows = 0, IReadOnlyList<string>? Files = null, int Sent = 0);
public sealed record ScheduleEntry(Schedule Schedule, ScheduleState State);

/// <summary>התזמונים, בקובץ JSON אחד, והקבצים שנוצרו: תיקייה לכל תזמון.</summary>
public sealed class ScheduleStore
{
    private readonly string _file, _output;
    private readonly Lock _lock = new();
    private List<ScheduleEntry> _all;

    public ScheduleStore(IConfiguration config, IWebHostEnvironment env)
    {
        _file = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Schedules:File"] ?? "App_Data/schedules.json"));
        _output = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Schedules:Output"] ?? "App_Data/output"));
        // קובץ פגום עוצר את ההפעלה, כדי שהשמירה הבאה לא תמחק תזמונים קיימים
        _all = !File.Exists(_file) ? [] : JsonSerializer.Deserialize<List<ScheduleEntry>>(File.ReadAllText(_file), Json.Options) is { } data && data.All(e => e is { Schedule.When: not null, State: not null }) ? data : throw new InvalidDataException($"קובץ התזמונים פגום: {_file}");
    }

    public IReadOnlyList<ScheduleEntry> All { get { lock (_lock) return [.. _all]; } }
    public IReadOnlyList<ScheduleEntry> For(UserAccess user) => All.Where(e => CanSee(e, user)).ToList();
    /// <summary>לתזמון של משתמש אחר מתייחסים כאילו הוא לא קיים.</summary>
    public ScheduleEntry Get(Guid id, UserAccess user) => All.FirstOrDefault(e => e.Schedule.Id == id && CanSee(e, user)) ?? throw new KeyNotFoundException("התזמון לא נמצא.");
    private static bool CanSee(ScheduleEntry e, UserAccess user) => user.IsAdmin || string.Equals(e.Schedule.Owner, user.Name, StringComparison.OrdinalIgnoreCase);

    public ScheduleEntry Save(Schedule s, UserAccess user)
    {
        lock (_lock)
        {
            var old = s.Id == Guid.Empty ? null : Get(s.Id, user);
            // הדוח רץ תמיד בהרשאות של מי שיצר את התזמון, גם אם מנהל ערך אותו
            var saved = s with { Id = old?.Schedule.Id ?? Guid.NewGuid(), Owner = old is null ? user.Name : old.Schedule.Owner };
            var entry = new ScheduleEntry(saved, (old?.State ?? new ScheduleState()) with { Due = saved.Enabled ? saved.When.Next(DateTime.UtcNow, TimeZoneInfo.Local) : null });
            Write([.. _all.Where(e => e.Schedule.Id != saved.Id), entry]);
            return entry;
        }
    }

    /// <summary>הקבצים שכבר נוצרו נשארים בדיסק.</summary>
    public void Delete(Guid id, UserAccess user) { lock (_lock) { Get(id, user); Write(_all.Where(e => e.Schedule.Id != id).ToList()); } }

    /// <summary>מעדכן את המצב בלבד. אם התזמון נמחק בינתיים, אין מה לעדכן.</summary>
    public void Update(Guid id, Func<ScheduleEntry, ScheduleState> change)
    {
        lock (_lock) { if (_all.Any(e => e.Schedule.Id == id)) Write(_all.Select(e => e.Schedule.Id == id ? e with { State = change(e) } : e).ToList()); }
    }

    private void Write(List<ScheduleEntry> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(all, Json.Options));
        File.Move(_file + ".tmp", _file, true);
        _all = all;
    }

    public string FolderOf(Schedule s)
    {
        Directory.CreateDirectory(_output);
        // המזהה קובע, כך ששינוי השם לא מפזר את הקבצים בין שתי תיקיות
        return Directory.EnumerateDirectories(_output, $"*_{s.Id:N}").FirstOrDefault() ?? Directory.CreateDirectory(Path.Combine(_output, $"{ReportStore.CleanName(s.Name)}_{s.Id:N}")).FullName;
    }

    /// <summary>שומר קובץ חדש, ומוחק קבצים ישנים מעבר למספר שנקבע. נמחקים רק קבצים שהתזמון עצמו יצר.</summary>
    public string AddFile(ScheduleEntry entry, LetterFile file, DateTime at)
    {
        var folder = FolderOf(entry.Schedule); var extension = Path.GetExtension(file.Name); var name = $"{ReportStore.CleanName(entry.Schedule.Name)} {at.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)}";
        var unique = name + extension; for (var n = 2; File.Exists(Path.Combine(folder, unique)); n++) unique = $"{name} ({n}){extension}";
        var path = Path.Combine(folder, unique);
        File.WriteAllBytes(path + ".tmp", file.Content); File.Move(path + ".tmp", path);
        Update(entry.Schedule.Id, e =>
        {
            var files = new List<string> { unique }; files.AddRange(e.State.Files ?? []);
            foreach (var old in files.Skip(e.Schedule.Keep)) try { File.Delete(Path.Combine(folder, old)); } catch (IOException) { } // פתוח בתוכנה אחרת
            return e.State with { Files = files.Take(e.Schedule.Keep).ToList() };
        });
        return unique;
    }

    public string PathOf(ScheduleEntry entry, string name) =>
        entry.State.Files?.Contains(name) == true && Path.Combine(FolderOf(entry.Schedule), name) is var path && File.Exists(path) ? path : throw new KeyNotFoundException("הקובץ לא נמצא.");
}

/// <summary>מריץ את הדוחות המתוזמנים כשמגיע הזמן שלהם. ריצה שהוחמצה כי השרת היה כבוי מתבצעת פעם אחת אחרי ההפעלה.</summary>
public sealed class Scheduler(ScheduleStore store, ReportStore reports, UserStore users, ReportRunner runner, LetterMaker letters, Mailer mailer, IConfiguration config, ILogger<Scheduler> log) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly SemaphoreSlim _slots = new(2); // כדי שתזמונים רבים באותה שעה לא יעמיסו על המסד
    private readonly CancellationTokenSource _stopping = new();

    public bool Enabled => config.GetValue("Schedules:Enabled", true);
    public bool IsRunning(Guid id) => _running.ContainsKey(id);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Schedules:CheckSeconds", 15), 1, 60)));
        try
        {
            do
            {
                try { foreach (var e in store.All.Where(e => e.Schedule.Enabled && e.State.Due <= DateTime.UtcNow)) Start(e.Schedule.Id); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "בדיקת התזמונים נכשלה"); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        _stopping.Cancel();
        await base.StopAsync(ct);
        try { await Task.WhenAll(_running.Values).WaitAsync(ct); } catch (OperationCanceledException) { }
    }

    /// <returns>false אם התזמון כבר רץ.</returns>
    public bool Start(Guid id)
    {
        var done = new TaskCompletionSource();
        if (!_running.TryAdd(id, done.Task)) return false;
        _ = Task.Run(async () => { try { await RunAsync(id); } catch (Exception e) { log.LogError(e, "שמירת התוצאה של תזמון {Id} נכשלה", id); } finally { _running.TryRemove(id, out _); done.SetResult(); } });
        return true;
    }

    private async Task RunAsync(Guid id)
    {
        // הזמן הבא נקבע לפני הריצה, כדי שדוח שמפיל את השרת לא ירוץ שוב ושוב
        store.Update(id, e => e.State with { Due = e.Schedule.Enabled ? e.Schedule.When.Next(DateTime.UtcNow, TimeZoneInfo.Local) : null });
        if (store.All.FirstOrDefault(e => e.Schedule.Id == id) is not { } entry) return;
        try
        {
            await _slots.WaitAsync(_stopping.Token);
            try
            {
                var (file, rows, truncated) = await CreateAsync(entry.Schedule, _stopping.Token);
                var name = store.AddFile(entry, file, DateTime.Now); var sent = 0; string? error = null;
                var note = truncated ? $"הדוח ארוך מהמותר, ובקובץ יש רק {runner.ExportRows:N0} השורות הראשונות." : null;
                if (entry.Schedule.Mail is { } mail && (rows > 0 || !mail.OnlyWithRows))
                    try
                    {
                        var body = $"הדוח {entry.Schedule.Name} הופק בתאריך {DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}, ובו {rows:N0} שורות.{(note is null ? "" : "\r\n" + note)}";
                        if (!await mailer.SendAsync(mail, entry.Schedule.Name!, body, name, file, _stopping.Token)) note = $"{note} הקובץ גדול מדי למייל, ולכן נשלחה הודעה בלעדיו.".Trim();
                        sent = mail.To.Count;
                    }
                    // הקובץ כבר נשמר, ולכן תקלה בשליחה לא מבטלת את הריצה
                    catch (ReportException e) { error = "הקובץ נשמר, אבל המייל לא נשלח. " + e.Message; log.LogWarning(e, "שליחת הדוח המתוזמן {Name} במייל נכשלה", entry.Schedule.Name); }
                store.Update(id, e => e.State with { LastAt = DateTime.UtcNow, Error = error, Rows = rows, Note = note, Sent = sent });
            }
            finally { _slots.Release(); }
        }
        catch (Exception e)
        {
            var message = e switch
            {
                ReportException or KeyNotFoundException => e.Message, DbException => "שגיאה ממסד הנתונים: " + e.Message, OperationCanceledException => "הריצה הופסקה כי השרת נסגר.",
                IOException or UnauthorizedAccessException => "לא ניתן לשמור את הקובץ: " + e.Message, _ => "אירעה שגיאה לא צפויה. הפרטים נרשמו ביומן.",
            };
            log.LogWarning(e, "הדוח המתוזמן {Name} נכשל", entry.Schedule.Name);
            store.Update(id, x => x.State with { LastAt = DateTime.UtcNow, Error = message, Note = null, Sent = 0 });
        }
    }

    private async Task<(LetterFile File, long Rows, bool Truncated)> CreateAsync(Schedule s, CancellationToken ct)
    {
        var desktop = config.GetValue<bool>("Desktop");
        // ההרשאות נבדקות בכל ריצה, ולכן שינוי בפרופיל או מחיקה של המשתמש חלים גם על התזמונים שלו
        var access = desktop || !users.Enabled || s.Owner is null ? UserAccess.Full : users.AccessOf(s.Owner) ?? throw new ReportException($"המשתמש {s.Owner}, שיצר את התזמון, כבר לא קיים.");
        var report = await PrepareAsync(s, ct);
        if (s.Format == "letters")
        {
            var run = await runner.RunAsync(access, report, s.Values, runner.ExportRows, null, false, ct);
            return (await letters.CreateAsync(run.Raw, report.Letter!, false, ct), run.Raw.Rows.Count, run.Raw.Truncated);
        }
        var runs = report.Combine?.Mode == CombineMode.Separate ? await runner.RunSeparateAsync(access, report, s.Values, runner.ExportRows, null, false, ct)
            : [(report.Name, await runner.RunAsync(access, report, s.Values, runner.ExportRows, null, false, ct))];
        var file = ExportFiles.Create(runs, s.Format, s.Name, new ExportOptions(SheetName: report.Name), ReportHeading.Of(report, runs.Min(r => r.Run.At), s.Owner ?? (desktop ? Environment.UserName : null)));
        return (file, runs.Sum(r => (long)r.Run.Layout.Rows.Count(x => x.Kind == RowKind.Detail)), runs.Any(r => r.Run.Layout.Truncated));
    }

    /// <summary>הדוח השמור כמו שהוא עכשיו, אחרי בדיקה שהתזמון עדיין מתאים לו. משמש גם לפני שמירה של תזמון.</summary>
    public async Task<ReportDefinition> PrepareAsync(Schedule s, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Name)) throw new ReportException("יש לתת שם לתזמון.");
        if (s.When is null) throw new ReportException("יש לקבוע מתי הדוח ירוץ.");
        s.When.Validate();
        if (s.Keep is < 1 or > 1000) throw new ReportException("מספר הקבצים לשמירה צריך להיות בין 1 ל-1000.");
        ReportDefinition report;
        try { report = (await reports.GetAsync(s.ReportId, ct)).Definition.Active(); } catch (KeyNotFoundException) { throw new ReportException("הדוח שהתזמון מריץ נמחק."); }
        if (!string.IsNullOrWhiteSpace(s.Database)) report = report with { Database = s.Database };
        if (s.Format is not ("xlsx" or "csv" or "json" or "xml" or "letters")) throw new ReportException("סוג הקובץ לא מוכר.");
        if (s.Format == "letters" && report.Letter is null) throw new ReportException("לדוח הזה לא הוגדרו מכתבים.");
        var parameters = Combiner.Parameters(report);
        if (s.Values?.Keys.FirstOrDefault(k => !parameters.Any(p => p.Name.Equals(k, StringComparison.OrdinalIgnoreCase))) is { } unknown) throw new ReportException($"לדוח אין פרמטר בשם {unknown}.");
        ParameterResolver.Resolve(report with { Parameters = parameters }, runner.Inputs(report, s.Values, ct));
        return report;
    }
}
