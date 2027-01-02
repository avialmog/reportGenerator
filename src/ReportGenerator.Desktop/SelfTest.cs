using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Extensions.Configuration;
using ReportGenerator.Core;
using ReportGenerator.Web;

namespace ReportGenerator.Desktop;

/// <summary>בדיקה שרצה ב-GitHub על Windows: פותחת את החלונות באמת, בודקת אותם ושומרת צילומי מסך.</summary>
internal static class SelfTest
{
    public static int Run(string folder, ConnectionStore store, string output)
    {
        Directory.CreateDirectory(output);
        Exception? error = null;
        var form = new MainForm(folder, store, interactive: false);
        form.Shown += async (_, _) =>
        {
            try { await CheckAsync(form, folder, store, output).WaitAsync(TimeSpan.FromSeconds(60)); }
            catch (Exception e) { error = e; }
            form.Close();
        };
        Application.Run(form);
        File.WriteAllText(Path.Combine(output, "result.txt"), error?.ToString() ?? "ok");
        return error is null ? 0 : 1;
    }

    private static async Task CheckAsync(MainForm form, string folder, ConnectionStore store, string output)
    {
        // הסיסמה נשמרת מוצפנת ונקראת בחזרה
        store.Save([new SavedConnection("בדיקה", "localhost", "ReportDemo", false, "user", store.Protect("סוד;=1"), true, true)]);
        var saved = store.Load().Single();
        if (saved.ProtectedPassword!.Contains("סוד") || !store.ConnectionString(saved).Contains("סוד;=1")) throw new InvalidOperationException("Password protection failed");

        // תהליך העזר הוא אותו קובץ, ו-V8 ארוז בתוכו, ולכן בודקים ששניהם עולים
        var fields = new ReportDefinition(null, [new("", "a"), new("", "b", Script: "row.a * 2")]);
        var data = new ReportResult([new OutputColumn("a", FieldKind.Integer, new FieldFormat())], [[21]], false).MatchByName(fields.Fields);
        using var engine = new V8Engine(new ConfigurationBuilder().Build());
        var (scripted, _) = new ScriptRunner(engine).Apply(fields, data, false, new Dictionary<string, string?>(), default);
        if (scripted.Rows[0][1] is not 42L) throw new InvalidOperationException("The script engine failed");

        await form.Ready;
        var core = form.View.CoreWebView2;
        for (var i = 0; ; i++)
        {
            if (await core.ExecuteScriptAsync("(() => { const d = document.querySelector('iframe')?.contentDocument; return !!d && d.querySelectorAll('#screens button').length > 3; })()") == "true") break;
            if (i == 50) throw new TimeoutException("The interface did not load: " + await core.ExecuteScriptAsync("document.body.innerText"));
            await Task.Delay(200);
        }
        await using (var file = File.Create(Path.Combine(output, "main.png"))) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);

        // הפקודות נמצאות בתפריט ולא בדף, והן פועלות על הדוח הפתוח
        const string Page = "reportTabs.active().eval(";
        if (await core.ExecuteScriptAsync(Page + "\"['new','save','export','theme','helpButton'].every(id => !$(id).offsetParent) && !!$('run').offsetParent\")") != "true") throw new InvalidOperationException("The page still shows the commands of the menu");
        var report = form.MainMenu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "דוח"); await form.UpdateAsync(report);
        ToolStripMenuItem Command(string id) => report.DropDownItems.OfType<ToolStripMenuItem>().Single(i => id.Equals(i.Tag));
        if (!Command("run").Enabled || Command("letters").Enabled) throw new InvalidOperationException("The menu does not follow the state of the report");
        Command("combine").PerformClick(); await Task.Delay(800);
        if (await core.ExecuteScriptAsync(Page + "\"$('dialog').open\")") != "true") throw new InvalidOperationException("The menu command did not reach the page");
        await core.ExecuteScriptAsync(Page + "\"$('dialog').close()\")");

        // הבחירה נשמרת בעוגייה, כי בכל הפעלה הפורט אחר
        if (await core.ExecuteScriptAsync("setTheme('dark'); themeChoice() === 'dark' && getComputedStyle(document.body).backgroundColor === 'rgb(17, 24, 27)'") != "true") throw new InvalidOperationException("The dark theme was not applied");
        await Task.Delay(300);
        await using (var file = File.Create(Path.Combine(output, "dark.png"))) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        if (form.MainMenu.BackColor.GetBrightness() > 0.3) throw new InvalidOperationException("The menu did not follow the dark theme");
        report.ShowDropDown(); await Task.Delay(400);
        using (var strip = new Bitmap(form.MainMenu.Width, form.MainMenu.Height)) { form.MainMenu.DrawToBitmap(strip, new Rectangle(Point.Empty, strip.Size)); strip.Save(Path.Combine(output, "menu.png"), ImageFormat.Png); }
        using (var drop = new Bitmap(report.DropDown.Width, report.DropDown.Height)) { report.DropDown.DrawToBitmap(drop, new Rectangle(Point.Empty, drop.Size)); drop.Save(Path.Combine(output, "menu-open.png"), ImageFormat.Png); }
        report.HideDropDown();
        // ערכת צבעים מגיעה מהדף עד לתפריט ולחלונות
        foreach (var (name, card) in new[] { ("sand", 0xfffdf8), ("contrast", 0x0a0a0a), ("dracula", 0x282a36), ("night", 0x14213b) })
        {
            await core.ExecuteScriptAsync($"setTheme('{name}')"); await Task.Delay(400);
            if ((form.MainMenu.BackColor.ToArgb() & 0xffffff) != card) throw new InvalidOperationException($"The menu did not follow the theme {name}: {form.MainMenu.BackColor}");
        }
        var known = form.MainMenu.Items.OfType<ToolStripMenuItem>().SelectMany(i => i.DropDownItems.OfType<ToolStripMenuItem>()).Single(i => i.HasDropDownItems);
        await core.ExecuteScriptAsync("setTheme('nord')"); await form.UpdateAsync(known);
        if (known.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Checked).Text != "Nord") throw new InvalidOperationException("The chosen theme is not marked in the menu");
        await core.ExecuteScriptAsync("setTheme('night')"); await Task.Delay(400);
        using (var themed = new ConnectionsForm(store))
        {
            Theme.Current.Apply(themed); themed.Show(form); await Task.Delay(400);
            using var shot = new Bitmap(themed.Width, themed.Height); themed.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size)); shot.Save(Path.Combine(output, "connections-night.png"), ImageFormat.Png); themed.Close();
        }
        await core.ExecuteScriptAsync("setTheme('light')"); await Task.Delay(300);
        if (form.MainMenu.BackColor.GetBrightness() < 0.9) throw new InvalidOperationException("The menu did not follow the light theme");

        // המדריך נפתח מהתפריט, עם הנושא של תוכנת Windows ובלי הנושא של ה-API
        if (await core.ExecuteScriptAsync("document.getElementById('helpButton').click(); reportTabs.active().eval(\"helpTopics().some(t => t.id === 'windows') && !helpTopics().some(t => t.id === 'api') && $('help').open\")") != "true") throw new InvalidOperationException("The help did not open");
        await Task.Delay(300);
        await using (var file = File.Create(Path.Combine(output, "help.png"))) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);

        // הפעלה משורת הפקודה: השגיאה מגיעה לקובץ, וקוד היציאה אומר מה קרה
        var log = Path.Combine(output, "external.log");
        if (ExternalRun.SaveToFile(["--report", "אין כזה", "--output", Path.Combine(output, "x.xlsx"), "--log", log], () => MainForm.Server(folder, store), TextWriter.Null) != ExternalRun.Failed || !File.ReadAllText(log).Contains("אין כזה")) throw new InvalidOperationException("The command line run did not report its error: " + (File.Exists(log) ? File.ReadAllText(log) : ""));
        if (ExternalRun.SaveToFile(["--report"], () => MainForm.Server(folder, store), TextWriter.Null) != ExternalRun.BadArguments) throw new InvalidOperationException("A bad command line was accepted");

        // דוח שני נפתח בלשונית משלו
        await core.ExecuteScriptAsync("reportTabs.active().eval(\"$('help').close()\"); reportTabs.open()");
        await Task.Delay(1500);
        if (await core.ExecuteScriptAsync("reportTabs.count() === 2 && !!reportTabs.active().reportTab") != "true") throw new InvalidOperationException("A second report did not open");
        await using (var file = File.Create(Path.Combine(output, "tabs.png"))) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);

        using var connections = new ConnectionsForm(store);
        connections.Show(form);
        await Task.Delay(500);
        using var picture = new Bitmap(connections.Width, connections.Height);
        connections.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
        picture.Save(Path.Combine(output, "connections.png"), ImageFormat.Png);
        connections.Close();
    }
}
