using System.Collections.Concurrent;

namespace ReportGenerator.Web;

/// <summary>
/// ההתקדמות של בקשה ארוכה. הדפדפן שולח מזהה בכותרת X-Progress-Id, ושואל לפיו מה המצב עד שהבקשה מסתיימת.
/// הערך עובר עם הבקשה לכל מה שהיא מפעילה, ולכן אין צורך להעביר אותו בין הפונקציות.
/// </summary>
public sealed class RunProgress
{
    private static readonly AsyncLocal<RunProgress?> Request = new();
    private static readonly ConcurrentDictionary<string, RunProgress> Active = new();
    private long _rows; private int _done; private volatile int _total; private volatile string _stage = "query";

    /// <summary>query: מחכים למסד, או קוראים שורות. file: כותבים קובץ. letters: יוצרים מכתבים, Done מתוך Total. convert: המרה ל-PDF. schema-*: קוראים את מבנה המסד, Done שורות מתוך Total אם ידוע.</summary>
    public object View => new { Stage = _stage, Rows = Interlocked.Read(ref _rows), Done = _done, Total = _total };

    public static RunProgress? Find(string id) => Active.GetValueOrDefault(id);
    public static void Row() { if (Request.Value is { } p) Interlocked.Increment(ref p._rows); }
    public static void Stage(string stage, int total = 0) { if (Request.Value is { } p) { p._total = total; p._done = 0; p._stage = stage; } }
    public static void Step() { if (Request.Value is { } p) Interlocked.Increment(ref p._done); }

    public static async Task Track(HttpContext context, Func<Task> next)
    {
        var id = context.Request.Headers["X-Progress-Id"].ToString();
        var progress = new RunProgress();
        if (!Guid.TryParse(id, out _) || !Active.TryAdd(id, progress)) { await next(); return; }
        Request.Value = progress;
        try { await next(); } finally { Active.TryRemove(id, out _); }
    }
}
