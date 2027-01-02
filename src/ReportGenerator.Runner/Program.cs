using System;
using System.Windows.Forms;

namespace ReportGenerator.Runner
{
    internal static class Program
    {
        public const string Title = "הרצת דוחות";

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 3 && args[0] == "--self-test") return SelfTest.Run(args[1], args[2]);
            Application.ThreadException += (_, e) => Error(null, e.Exception.Message);
            // אפשר להפעיל עם שם של דוח, והוא נבחר מיד
            Application.Run(new MainForm(Source.Load(), args.Length > 0 ? args[0] : null));
            return 0;
        }

        private const MessageBoxOptions Rtl = MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading;
        public static void Error(IWin32Window? owner, string text) => MessageBox.Show(owner, text, Title, MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, Rtl);
        public static bool Confirm(IWin32Window owner, string text) => MessageBox.Show(owner, text, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, Rtl) == DialogResult.Yes;
    }
}
