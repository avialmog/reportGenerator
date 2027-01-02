using System.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace ReportGenerator.Server;

/// <summary>
/// התקנה והסרה. ה-Service רץ בחשבון משלו עם מעט הרשאות, ולא כ-SYSTEM.
/// השם אינו ReportServer, כי זה השם של SQL Server Reporting Services.
/// </summary>
internal static class WindowsService
{
    public const string Name = "ReportGeneratorServer";
    private const string Account = @"NT SERVICE\" + Name, Administrators = "*S-1-5-32-544", System = "*S-1-5-18";

    public static void Install()
    {
        var settings = Setup.FileIn(Program.Folder); var data = Path.Combine(Program.Folder, "App_Data"); var exe = Environment.ProcessPath!;
        if (!File.Exists(settings)) Setup.Run(Program.Folder);
        Directory.CreateDirectory(data);
        if (Exists) { Stop(); Must("sc.exe", "config", Name, "binPath=", $"\"{exe}\""); }
        else Must("sc.exe", "create", Name, "binPath=", $"\"{exe}\"", "start=", "auto", "obj=", Account, "DisplayName=", "Report Generator Server");
        Must("sc.exe", "description", Name, "Report Generator web site, API and schedules");
        Must("sc.exe", "failure", Name, "reset=", "86400", "actions=", "restart/60000/restart/60000/restart/60000");
        // בקובץ ההגדרות יש סיסמה ומפתח, וב-App_Data יש דוחות. ה-Service והמנהלים בלבד קוראים אותם.
        Must("icacls.exe", Program.Folder.TrimEnd('\\'), "/grant", $"{Account}:(OI)(CI)RX");
        Must("icacls.exe", settings, "/inheritance:r", "/grant:r", $"{Administrators}:F", $"{System}:F", $"{Account}:R");
        Must("icacls.exe", data, "/inheritance:r", "/grant:r", $"{Administrators}:(OI)(CI)F", $"{System}:(OI)(CI)F", $"{Account}:(OI)(CI)M");
        Must("sc.exe", "start", Name);

        var config = new ConfigurationBuilder().AddJsonFile(settings).Build();
        var address = Program.LocalAddress((config["Urls"] ?? Setup.DefaultAddress).Split(';')[0]);
        if (!Answers(address)) throw new InvalidOperationException($"The service was installed, but {address} does not answer. Look in Event Viewer, Windows Logs, Application.");
        Console.WriteLine($"\nThe service is running and starts with Windows.\nSite: {address}\nSettings (open as administrator): {settings}");
        if (config.GetSection("ConnectionStrings").GetChildren().Any(c => c.Value?.Contains("Integrated Security", StringComparison.OrdinalIgnoreCase) == true))
            Console.WriteLine($"\nThe connection uses a Windows account, and the service has its own. Ask the SQL Server administrator to give it read access:\n  SQL Server on this computer:     CREATE LOGIN [{Account}] FROM WINDOWS\n  SQL Server on another computer:  CREATE LOGIN [{Environment.UserDomainName}\\{Environment.MachineName}$] FROM WINDOWS\nThen add the login as a user of the database, with the role db_datareader.");
    }

    public static void Uninstall()
    {
        if (!Exists) { Console.WriteLine("The service is not installed."); return; }
        Stop(); Must("sc.exe", "delete", Name);
        // חוזרים להרשאות הרגילות של התיקייה, כדי שאפשר יהיה להפעיל את האתר בחלון
        foreach (var path in new[] { Setup.FileIn(Program.Folder), Path.Combine(Program.Folder, "App_Data") })
            if (File.Exists(path) || Directory.Exists(path)) Must("icacls.exe", path, "/reset", "/T", "/Q");
        Console.WriteLine("The service was removed. The reports and the settings were kept.");
    }

    private static bool Exists => Run("sc.exe", "query", Name).Code == 0;

    private static void Stop()
    {
        Run("sc.exe", "stop", Name);
        for (var i = 0; i < 60; i++) { if (Run("sc.exe", "query", Name).Text.Contains("STOPPED")) return; Thread.Sleep(500); }
        throw new InvalidOperationException("The service did not stop.");
    }

    private static bool Answers(string address)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        for (var end = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < end; Thread.Sleep(500))
            try { using var answer = http.GetAsync(address + "/").GetAwaiter().GetResult(); return true; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        return false;
    }

    private static void Must(string program, params string[] args)
    {
        var (code, text) = Run(program, args);
        if (code != 0) throw new InvalidOperationException($"{program} {args[0]} failed ({code}): {text.Trim()}");
    }

    private static (int Code, string Text) Run(string program, params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), args) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using var p = Process.Start(start)!; var errors = p.StandardError.ReadToEndAsync(); var text = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        return (p.ExitCode, text + errors.Result);
    }
}
