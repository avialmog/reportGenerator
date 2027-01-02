using System.Net;
using System.Text;

namespace ReportGenerator.Web;

/// <summary>
/// מנוע בלי חלון, לתוכנת ההרצה הקטנה. היא מפעילה אותו, ופונה ל-API שלו עם מפתח שהיא בחרה ושעובר במשתנה סביבה, ולכן לא נראה ברשימת התהליכים.
/// הכתובת פתוחה רק במחשב הזה, והמנוע נסגר כשהתוכנה שהפעילה אותו נסגרת.
/// </summary>
public static class EngineHost
{
    public const string Argument = "--engine", KeyVariable = "REPORT_ENGINE_KEY", Ready = "READY ";
    public static bool Wanted(string[] args) => args is [Argument, ..];

    public static async Task<WebApplication> StartAsync(Func<WebApplication> build, string key)
    {
        if (key.Length < 32) throw new InvalidOperationException("המנוע מופעל רק מתוך תוכנת ההרצה.");
        var app = build();
        app.Configuration["Api:Keys:engine"] = key; app.Configuration["Schedules:Enabled"] = "false"; // התזמונים רצים בתוכנה הראשית
        app.Urls.Clear(); app.Urls.Add($"http://{IPAddress.Loopback}:0");
        await app.StartAsync(); return app;
    }

    public static int Run(Func<WebApplication> build) => Task.Run(async () =>
    {
        // הפלט הוא ערוץ בין שתי תוכנות, ולכן תמיד UTF-8 ולא הקידוד של Windows
        using var output = Console.OpenStandardOutput(); using var input = Console.OpenStandardInput();
        async Task Say(string text) { await output.WriteAsync(Encoding.UTF8.GetBytes(text + "\n")); await output.FlushAsync(); }
        try
        {
            var key = Environment.GetEnvironmentVariable(KeyVariable) ?? ""; Environment.SetEnvironmentVariable(KeyVariable, null);
            Environment.SetEnvironmentVariable("Logging__Console__LogLevel__Default", "None"); // היומן היה מתערבב עם ההודעות לתוכנה שהפעילה אותנו
            await using var app = await StartAsync(build, key);
            await Say(Ready + app.Urls.First());
            var buffer = new byte[64]; while (await input.ReadAsync(buffer) > 0) { } // הקלט נסגר כשהתוכנה שהפעילה אותנו נסגרת, גם אם קרסה
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3)); try { await app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
            return 0;
        }
        catch (Exception e) { await Say(e.Message.ReplaceLineEndings(" ")); return 1; }
    }).GetAwaiter().GetResult();
}
