using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReportGenerator.Web;

namespace ReportGenerator.Server;

/// <summary>
/// האתר כקובץ אחד: בלי פקודה הוא רץ בחלון, ו-install מתקין אותו כ-Windows Service.
/// ההודעות באנגלית, כי חלון הפקודות של Windows מציג עברית בסדר הפוך.
/// </summary>
internal static class Program
{
    private const string Help = """
        ReportServer.exe              Run the web site in this window (Ctrl+C stops it)
        ReportServer.exe setup        Choose the SQL Server and the database
        ReportServer.exe install      Install and start the Windows Service
        ReportServer.exe uninstall    Stop and remove the Windows Service (reports are kept)
        """;

    /// <summary>ההגדרות והדוחות נמצאים ליד הקובץ. התיקייה הנוכחית של Service היא תיקיית המערכת.</summary>
    public static string Folder => AppContext.BaseDirectory;

    private static int Main(string[] args)
    {
        if (ScriptWorker.Wanted(args)) return ScriptWorker.Run(args);
        if (EngineHost.Wanted(args)) return EngineHost.Run(() => Build([]));
        if (ExternalRun.Wanted(args)) return ExternalRun.SaveToFile(args, () => Build([]), Console.Error);
        try
        {
            switch (args.FirstOrDefault()?.ToLowerInvariant())
            {
                case "help" or "--help" or "-h" or "/?": Console.WriteLine(Help); return 0;
                case "setup": Setup.Run(Folder); return 0;
                case "install": return OnWindows(args, WindowsService.Install);
                case "uninstall": return OnWindows(args, WindowsService.Uninstall);
                case { } word when !word.StartsWith('-'): Console.Error.WriteLine($"Unknown command: {word}\n\n{Help}"); return 2;
                default: return Serve(args);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("\n" + Explain(e)); Pause(args); return 1;
        }
    }

    private static string Explain(Exception e) => e switch
    {
        UnauthorizedAccessException => e.Message + "\nIf the service is installed, it already serves the site. To run or change the files yourself, open the window as administrator.",
        IOException when e.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException => e.Message + "\nThe site is probably running already, as a service or in another window.",
        _ => e.Message,
    };

    private static int Serve(string[] args)
    {
        // כ-Service אין את מי לשאול. ברגע שיש קובץ הגדרות לא שואלים שוב.
        if (Interactive && !File.Exists(Setup.FileIn(Folder))) Setup.Run(Folder);
        using var app = Build(args);
        if (Interactive) app.Lifetime.ApplicationStarted.Register(() => Open(LocalAddress(app.Urls.First())));
        app.Run(); return 0;
    }

    private static bool Interactive => Environment.UserInteractive && !Console.IsInputRedirected;

    public static WebApplication Build(string[] args) =>
        ReportServer.Build(new WebApplicationOptions { Args = args, ContentRootPath = Folder, ApplicationName = typeof(ReportServer).Assembly.GetName().Name }, configure: builder =>
        {
            // ברירות מחדל בתחתית הסדר, כי appsettings.json לא חייב להיות ליד הקובץ
            ((IConfigurationBuilder)builder.Configuration).Sources.Insert(0, new MemoryConfigurationSource { InitialData = new Dictionary<string, string?> { ["Urls"] = Setup.DefaultAddress, ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning" } });
            builder.Services.AddWindowsService(o => o.ServiceName = WindowsService.Name); // פועל רק כש-Windows הפעיל אותנו כ-Service
        });

    /// <summary>כתובת שמאזינה לכל המחשבים נפתחת כאן דרך localhost, כי הממשק עצמו מקומי.</summary>
    public static string LocalAddress(string url) => url.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost").Replace("//*", "//localhost").Replace("//+", "//localhost").TrimEnd('/');

    private static void Open(string address)
    {
        Console.WriteLine($"\nThe site is open at {address}\nClosing this window stops it.\n");
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) { }
    }

    private static int OnWindows(string[] args, Action run)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("The service can only be installed on Windows."); return 2; }
        if (!Environment.IsPrivilegedProcess)
        {
            // חלון חדש עם הרשאת מנהל, אחרי האישור של Windows
            try { using var admin = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [args[0], "--pause"]) { UseShellExecute = true, Verb = "runas" }); admin!.WaitForExit(); return admin.ExitCode; }
            catch (System.ComponentModel.Win32Exception) { Console.Error.WriteLine("Administrator permission is needed."); return 1; }
        }
        run(); Pause(args); return 0;
    }

    private static void Pause(string[] args) { if (!args.Contains("--pause") || Console.IsInputRedirected) return; Console.WriteLine("\nPress Enter to close."); Console.ReadLine(); }
}
