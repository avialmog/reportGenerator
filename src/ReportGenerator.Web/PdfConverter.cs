using System.Diagnostics;
using System.Runtime.InteropServices;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>ממיר מסמכי Word ל-PDF, עם LibreOffice (חינם, מתאים גם לשרת) או עם Word עצמו כשהתוכנה רצה במחשב של המשתמש.</summary>
public sealed class PdfConverter(IConfiguration config, ILogger<PdfConverter> log)
{
    private readonly SemaphoreSlim _one = new(1, 1); // שתי המרות במקביל היו מתנגשות
    private const int Batch = 40;

    private string? LibreOffice()
    {
        if (config["Letters:LibreOffice"] is { Length: > 0 } set) return File.Exists(set) ? set : throw new ReportException($"LibreOffice לא נמצא בנתיב שבהגדרות: {set}");
        if (OperatingSystem.IsWindows())
            return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(f => Path.Combine(Environment.GetFolderPath(f), "LibreOffice", "program", "soffice.com")).FirstOrDefault(File.Exists);
        if (OperatingSystem.IsMacOS() && File.Exists("/Applications/LibreOffice.app/Contents/MacOS/soffice")) return "/Applications/LibreOffice.app/Contents/MacOS/soffice";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Select(d => Path.Combine(d, "soffice")).FirstOrDefault(File.Exists);
    }

    // Microsoft לא תומכת בהפעלת Word בשרת, ולכן שם הוא דורש היתר מפורש
    private bool WordAllowed => OperatingSystem.IsWindows() && config.GetValue("Letters:UseWord", config.GetValue("Desktop", false)) && Type.GetTypeFromProgID("Word.Application") is not null;
    public bool Available => LibreOffice() is not null || WordAllowed;

    public async Task<List<byte[]>> ConvertAsync(IReadOnlyList<byte[]> documents, CancellationToken ct)
    {
        var office = LibreOffice();
        if (office is null && !WordAllowed) throw new ReportException("כדי להפיק PDF ממכתב Word צריך להתקין LibreOffice (חינם) במחשב שעליו רץ המחולל. בינתיים אפשר להפיק קובצי Word.");
        await _one.WaitAsync(ct);
        var folder = Directory.CreateTempSubdirectory("letters-").FullName;
        try
        {
            var files = documents.Select((d, i) => { var f = Path.Combine(folder, $"{i:D5}.docx"); File.WriteAllBytes(f, d); return f; }).ToList();
            if (office is not null) foreach (var part in files.Chunk(Batch)) await RunLibreOfficeAsync(office, folder, part, ct);
            else await Task.Run(() => { if (OperatingSystem.IsWindows()) RunWord(files, ct); }, ct);
            return files.Select(f => Path.ChangeExtension(f, ".pdf")).Select(f => File.Exists(f) ? File.ReadAllBytes(f) : throw new ReportException("המרת המכתב ל-PDF נכשלה. כדאי לפתוח את התבנית ולבדוק שהיא נפתחת כרגיל.")).ToList();
        }
        finally
        {
            _one.Release();
            try { Directory.Delete(folder, true); } catch (IOException e) { log.LogWarning(e, "תיקייה זמנית לא נמחקה: {Folder}", folder); }
        }
    }

    private async Task RunLibreOfficeAsync(string office, string folder, string[] files, CancellationToken ct)
    {
        var start = new ProcessStartInfo(office) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        // פרופיל נפרד, כדי שההמרה תעבוד גם כש-LibreOffice פתוח
        foreach (var a in (string[])["--headless", "--norestore", "--nologo", $"-env:UserInstallation={new Uri(Path.Combine(folder, "profile")).AbsoluteUri}", "--convert-to", "pdf", "--outdir", folder, .. files]) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new ReportException("LibreOffice לא הופעל.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(90 + files.Length * 5));
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(limit.Token), process.StandardError.ReadToEndAsync(limit.Token));
        try { await process.WaitForExitAsync(limit.Token); await output; if (await errors is { Length: > 0 } e) log.LogInformation("LibreOffice: {Message}", e); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested(); throw new ReportException("ההמרה ל-PDF נמשכה יותר מדי זמן והופסקה.");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RunWord(IReadOnlyList<string> files, CancellationToken ct)
    {
        const int pdf = 17, noSave = 0, noMacros = 3;
        dynamic word = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application")!)!;
        try
        {
            word.Visible = false; word.DisplayAlerts = 0; word.AutomationSecurity = noMacros;
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                dynamic d = word.Documents.Open(f, false, true);
                try { d.ExportAsFixedFormat(Path.ChangeExtension(f, ".pdf"), pdf); } finally { d.Close(noSave); Marshal.FinalReleaseComObject(d); }
            }
        }
        finally { word.Quit(noSave); Marshal.FinalReleaseComObject(word); }
    }
}
