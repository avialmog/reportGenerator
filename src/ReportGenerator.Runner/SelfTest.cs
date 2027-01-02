using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ReportGenerator.Runner
{
    /// <summary>הבדיקה ב-GitHub: מפעילה את התוכנה הראשית כמנוע, קוראת ממנה דוח שמור ומצלמת את המסך. אין שם מסד נתונים, ולכן ההרצה עצמה צריכה להיכשל בהודעה ברורה.</summary>
    internal static class SelfTest
    {
        public static int Run(string program, string output)
        {
            Directory.CreateDirectory(output); Exception? error = null;
            var form = new MainForm(new Source { Program = Path.GetFullPath(program) }) { Quiet = true };
            form.Shown += async (_, __) => { try { await CheckAsync(form, output); } catch (Exception e) { error = e; } form.Close(); };
            Application.Run(form); File.WriteAllText(Path.Combine(output, "runner.txt"), error?.ToString() ?? "ok"); return error is null ? 0 : 1;
        }

        private static async Task Until(Func<bool> done, MainForm form, string what) { for (var i = 0; i < 400; i++) { if (form.LastError.Length > 0) throw new InvalidOperationException(what + ": " + form.LastError); if (done()) return; await Task.Delay(200); } throw new TimeoutException(what); }

        private static async Task CheckAsync(MainForm form, string output)
        {
            await Until(() => form.ReportCount == 1, form, "The reports were not listed"); form.Choose(0);
            await Until(() => form.CanRun, form, "The parameters were not read"); if (form.ParameterCount != 4) throw new InvalidOperationException("Wrong number of parameters: " + form.ParameterCount);
            form.Quiet = true; try { await form.RunAsync(); throw new InvalidOperationException("The run should fail without a database"); } catch (RunnerException e) { if (!e.Message.Contains("מסד")) throw; }
            Dictionary<string, object?> Row(string kind, string? text, params string[] cells) => new Dictionary<string, object?> { ["kind"] = kind, ["text"] = text, ["cells"] = cells };
            var rows = new List<object?> { Row("groupHeader", "עיר: חיפה", "", "", "") }; rows.AddRange(Enumerable.Range(1, 300).Select(i => (object?)Row("detail", null, "לקוח " + i, "1,250.50", "31/12/2026"))); rows.Add(Row("total", "סה״כ", "", "375,150.00", ""));
            Dictionary<string, object?> Column(string header, string kind) => new Dictionary<string, object?> { ["header"] = header, ["kind"] = kind };
            form.Show(new Dictionary<string, object?> { ["results"] = new object?[] { new Dictionary<string, object?> { ["name"] = "דוגמה", ["columns"] = new object?[] { Column("לקוח", "text"), Column("סכום", "decimal"), Column("תאריך", "date") }, ["rows"] = rows } } }, TimeSpan.FromSeconds(1.2));
            await Task.Delay(500); using (var picture = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size)); picture.Save(Path.Combine(output, "runner.png"), ImageFormat.Png); }
        }
    }
}
