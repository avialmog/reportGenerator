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
            // בדיקה אוטומטית של GitHub: פותחת את החלון, מצלמת אותו ונסגרת
            if (args is ["--self-test", var output]) return SelfTest.Run(folder, connections, output);
            Application.Run(new MainForm(folder, connections));
            return 0;
        }
        catch (Exception e)
        {
            if (args.Contains("--self-test")) throw;
            ShowError(null, e.Message);
            return 1;
        }
    }

    // DPAPI: רק אותו משתמש באותו מחשב יכול לפענח
    private static string Protect(string text) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));
    private static string Unprotect(string text) => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser));

    public static void ShowError(IWin32Window? owner, string text) => Show(owner, text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    public static bool Confirm(IWin32Window owner, string text) => Show(owner, text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private static DialogResult Show(IWin32Window? owner, string text, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        MessageBox.Show(owner, text, Title, buttons, icon, MessageBoxDefaultButton.Button1, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
}
