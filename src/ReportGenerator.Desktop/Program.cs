using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using ReportGenerator.Web;

// גרסת הדסקטופ: מפעילה את השרת בכתובת פנימית אקראית, ופותחת אותו בחלון משלו של Edge.
// סגירת החלון סוגרת גם את התוכנה.
try
{
    // ההגדרות והדוחות של כל משתמש נשמרים בתיקייה שלו: %APPDATA%\ReportGenerator
    var data = Environment.GetEnvironmentVariable("REPORT_GENERATOR_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "ReportGenerator");
    Directory.CreateDirectory(data);
    var settings = Path.Combine(data, ReportServer.SettingsName);
    if (!File.Exists(settings)) File.WriteAllText(settings, "{\n  \"ConnectionStrings\": {\n    \"Default\": \"\"\n  }\n}\n");

    var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    await using var app = ReportServer.Build(new WebApplicationOptions { Args = args, ContentRootPath = data, ApplicationName = typeof(ReportServer).Assembly.GetName().Name }, key);
    app.Urls.Clear();
    app.Urls.Add("http://127.0.0.1:0"); // פורט פנוי כלשהו, רק במחשב הזה
    await app.StartAsync();

    using var profile = Profile.Take(data);
    var browser = app.Configuration["Desktop:Browser"] ?? Browser.Find()
        ?? throw new InvalidOperationException("לא נמצא Edge או Chrome במחשב. אפשר לציין נתיב לדפדפן תחת Desktop:Browser בקובץ " + settings);
    var start = new ProcessStartInfo(browser) { UseShellExecute = false };
    foreach (var a in new[] { $"--app={app.Urls.First()}/?window={key}", $"--user-data-dir={profile.Folder}", "--no-first-run", "--no-default-browser-check", "--disable-background-mode", "--window-size=1400,900" })
        start.ArgumentList.Add(a);
    foreach (var a in app.Configuration["Desktop:BrowserArguments"]?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []) start.ArgumentList.Add(a);
    using var window = Process.Start(start) ?? throw new InvalidOperationException("הדפדפן לא נפתח.");
    await window.WaitForExitAsync();
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    await app.StopAsync(stop.Token);
    return 0;
}
catch (Exception e)
{
    Message.Error(e.Message);
    return 1;
}

/// <summary>
/// תיקיית דפדפן לחלון. לכל חלון פתוח תיקייה משלו, כי דפדפן שנפתח על תיקייה תפוסה מעביר את הבקשה לחלון הקיים ונסגר מיד.
/// </summary>
sealed class Profile : IDisposable
{
    private readonly FileStream _lock;
    public string Folder { get; }
    private Profile(string folder, FileStream file) => (Folder, _lock) = (folder, file);

    public static Profile Take(string data)
    {
        for (var i = 1; i <= 50; i++)
        {
            var folder = Path.Combine(data, "windows", i.ToString());
            Directory.CreateDirectory(folder);
            try { return new Profile(folder, new FileStream(Path.Combine(folder, "in-use.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
            catch (IOException) { } // תפוסה, מנסים את הבאה
        }
        throw new InvalidOperationException("פתוחים יותר מדי חלונות.");
    }

    public void Dispose() => _lock.Dispose();
}

static class Browser
{
    public static string? Find()
    {
        if (OperatingSystem.IsWindows())
        {
            string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
            string[] files = [@"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe"];
            return files.SelectMany(f => roots.Select(r => Path.Combine(r, f))).FirstOrDefault(File.Exists);
        }
        if (OperatingSystem.IsMacOS())
            return new[] { "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" }.FirstOrDefault(File.Exists);
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
            .SelectMany(d => new[] { "microsoft-edge", "google-chrome", "chromium", "chromium-browser" }.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists);
    }
}

static partial class Message
{
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    public static void Error(string text)
    {
        const uint errorIcon = 0x10, rightAlign = 0x80000, rightToLeft = 0x100000;
        if (OperatingSystem.IsWindows()) _ = MessageBox(0, text, "מחולל דוחות", errorIcon | rightAlign | rightToLeft);
        else Console.Error.WriteLine(text);
    }
}
