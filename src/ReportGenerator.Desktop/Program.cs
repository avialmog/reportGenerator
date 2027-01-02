using System.Security.Cryptography;
using System.Text;
using ReportGenerator.Web;

namespace ReportGenerator.Desktop;

internal static class Program
{
    public const string Title = "מחולל דוחות";

    [STAThread]
    private static int Main(string[] args)
    {
        // תהליך העזר של הסקריפטים, בלי חלון
        if (ScriptWorker.Wanted(args)) return ScriptWorker.Run(args);
        // מנוע לתוכנת ההרצה הקטנה, בלי חלון. שגיאה מגיעה אליה ולא לחלון הודעה.
        var engine = EngineHost.Wanted(args);
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError(null, e.Exception.Message);

        // הדוחות, החיבורים וההגדרות של כל משתמש נשמרים בתיקייה שלו
        var folder = Environment.GetEnvironmentVariable("REPORT_GENERATOR_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReportGenerator");
        var connections = new ConnectionStore(folder, Protect, Unprotect);
        try
        {
            Directory.CreateDirectory(folder);
            if (engine) return EngineHost.Run(() => MainForm.Server(folder, connections));
            // בדיקה אוטומטית של GitHub: פותחת את החלון, מצלמת אותו ונסגרת
            if (args is ["--self-test", var output]) return SelfTest.Run(folder, connections, output);
            ExternalRun? start = null;
            if (ExternalRun.Wanted(args))
            {
                if (args.Contains("--output"))
                {
                    AttachConsole(-1); // כשמפעילים מחלון פקודות, השגיאה מופיעה בו
                    return ExternalRun.SaveToFile(args, () => MainForm.Server(folder, connections), Console.Error);
                }
                try { start = ExternalRun.Parse(args); } catch (ReportGenerator.Core.ReportException e) { ShowError(null, e.Message + "\n\n" + ExternalRun.Usage); return ExternalRun.BadArguments; }
            }
            Application.Run(new MainForm(folder, connections, start: start));
            return 0;
        }
        catch (Exception e)
        {
            if (args.Contains("--self-test")) throw;
            ShowError(null, e.Message);
            return 1;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool AttachConsole(int process);

    // DPAPI: רק אותו משתמש באותו מחשב יכול לפענח
    private static string Protect(string text) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));
    private static string Unprotect(string text) => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser));

    public static void ShowError(IWin32Window? owner, string text) => Show(owner, text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    public static bool Confirm(IWin32Window owner, string text) => Show(owner, text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private static DialogResult Show(IWin32Window? owner, string text, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        MessageBox.Show(owner, text, Title, buttons, icon, MessageBoxDefaultButton.Button1, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
}
