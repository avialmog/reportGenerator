using System.Diagnostics;
using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using ReportGenerator.Web;

namespace ReportGenerator.Desktop;

/// <summary>החלון הראשי: תפריט של Windows ומתחתיו ממשק הדוחות, שמגיע משרת פנימי שרץ בתוך התוכנה.</summary>
internal sealed class MainForm : Form
{
    private readonly string _folder;
    private readonly ConnectionStore _connections;
    private readonly bool _interactive;
    private readonly string _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill };
    private readonly MenuStrip _menu = new() { RightToLeft = RightToLeft.Yes, Dock = DockStyle.Top, Font = new Font("Segoe UI", 10) };
    private readonly TaskCompletionSource _ready = new();
    private WebApplication? _server;
    private bool _closing;
    private string ServerFile => Path.Combine(_folder, "server.txt");
    private string ThemeFile => Path.Combine(_folder, "theme.txt"); // המראה האחרון, כדי שהחלון לא יהבהב בפתיחה
    private string _remote = "";
    private readonly ExternalRun? _start;

    /// <summary>מסתיים כשהממשק נטען, או נכשל עם השגיאה.</summary>
    public Task Ready => _ready.Task;
    public WebView2 View => _view;
    public MenuStrip MainMenu => _menu;

    public MainForm(string folder, ConnectionStore connections, bool interactive = true, ExternalRun? start = null)
    {
        _start = start;
        (_folder, _connections, _interactive) = (folder, connections, interactive);
        Text = Program.Title;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(1400, 900);
        MinimumSize = new Size(700, 500);
        StartPosition = FormStartPosition.CenterScreen;

        // רק התפריט מימין לשמאל. היפוך של כל החלון היה הופך גם את ציור הדף, שכבר מסודר מימין לשמאל בעצמו.
        _menu.Items.Add(Menu("קובץ", Item("דוח חדש", "Ctrl+Alt+N", "new"), Item("פתיחה והעלאה…", "Ctrl+O", "open"), Item("שמירה", "Ctrl+S", "save"),
            new ToolStripSeparator(), Item("הדפסה…", "Ctrl+P", "printReport"), Item("ייצוא…", "Ctrl+E", "export"), new ToolStripSeparator(), Item("יציאה", "Alt+F4", Close)));
        _menu.Items.Add(Menu("דוח", Item("הרצה", "F5", "run"), Item("הרצה עם בחירת פלט…", null, "runTo"), new ToolStripSeparator(), Item("שילוב שאילתות…", null, "combine"), Item("מכתבים…", null, "letters"),
            new ToolStripSeparator(), Item("לוחות…", null, "dashboards"), Item("תזמון…", null, "schedules"), Item("הפעלה מבחוץ…", null, "api"), new ToolStripSeparator(), Item("קריאה מחדש של מבנה המסד", null, "refresh")));
        _menu.Items.Add(Menu("חיבורים", Item("מסדי נתונים…", null, EditConnections), Item("שרת משותף…", null, EditServer), Item("משתמשים…", null, "users")));
        _menu.Items.Add(Menu("תצוגה", Look("בהיר", "light"), Look("תכלת", "sky"), Look("ירוק", "forest"), Look("חול", "sand"), Look("סגול", "lilac"), Look("אדום כרמין", "carmine"), Look("ירוק ערפל", "mist"), Look("סגנון Windows 11", "win"), new ToolStripSeparator(),
            Look("כהה", "dark"), Look("כחול לילה", "night"), Look("חום כהה", "coffee"), Look("ירח כהה", "moon"), Look("סגול כהה", "violet"), Look("סגנון Windows 11 כהה", "windark"), Look("ניגודיות גבוהה", "contrast"),
            new ToolStripSeparator(), Menu("ערכות מוכרות", Look("Solarized Light", "solarlight"), Look("Catppuccin Latte", "latte"), Look("Rosé Pine Dawn", "dawn"), Look("Gruvbox Light", "grovelight"), new ToolStripSeparator(),
                Look("Dracula", "dracula"), Look("Nord", "nord"), Look("Solarized Dark", "solardark"), Look("Gruvbox Dark", "grovedark"), Look("Catppuccin Mocha", "mocha"), Look("Tokyo Night", "tokyo"), Look("One Dark", "onedark")), new ToolStripSeparator(), Look("לפי Windows", "system")));
        _menu.Items.Add(Menu("עזרה", Item("מדריך למשתמש", "F1", "helpButton"), new ToolStripSeparator(), Item("פתיחת תיקיית הדוחות", null, OpenReportsFolder), Item("אודות", null, () => MessageBox.Show(this, $"{Program.Title}\n{Application.ProductVersion.Split('+')[0]}", Program.Title))));
        foreach (var top in _menu.Items.OfType<ToolStripMenuItem>().SelectMany(t => t.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.HasDropDownItems).Append(t))) top.DropDownOpening += async (_, _) => await UpdateAsync(top);
        UseTheme((File.Exists(ThemeFile) ? Theme.Parse(File.ReadAllText(ThemeFile)) : null) ?? Theme.Light);
        Controls.Add(_view);
        Controls.Add(_menu);
        MainMenuStrip = _menu;
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            // בשרת משותף אין שרת פנימי, והתוכנה היא חלון אל הכתובת שלו
            if (_interactive && File.Exists(ServerFile) && File.ReadAllText(ServerFile).Trim() is { Length: > 0 } remote && ServerForm.IsValid(remote)) _remote = remote;
            if (_remote.Length == 0) await StartLocalServer();

            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_folder, "WebView2"));
            await _view.EnsureCoreWebView2Async(environment);
            SetUp(_view.CoreWebView2);
            // הדף יודע שיש תפריט של Windows, ולכן לא מציג את אותן פקודות שוב. בדפדפן הן נשארות בדף.
            await _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.windowsMenu = true;");
            _view.CoreWebView2.Navigate(_remote.Length > 0 ? _remote + (_start is null ? "" : $"{(_remote.EndsWith('/') ? "" : "/")}?{_start.Query()}") : $"{_server!.Urls.First()}/?window={_key}{(_start is null ? "" : "&" + _start.Query())}");
            await Ready;

            if (_problems.Count > 0 && _interactive) Program.ShowError(this, string.Join("\n", _problems));
            if (_interactive && _server is not null && _connections.Load().Count == 0 && _server.Configuration.GetSection("ConnectionStrings").GetChildren().All(c => string.IsNullOrWhiteSpace(c.Value))) EditConnections();
        }
        catch (Exception x)
        {
            _ready.TrySetException(x);
            if (!_interactive) return;
            Program.ShowError(this, x is WebView2RuntimeNotFoundException
                ? "כדי להפעיל את התוכנה צריך להתקין את Microsoft Edge WebView2 Runtime. מורידים אותו מהאתר של Microsoft:\nhttps://developer.microsoft.com/microsoft-edge/webview2"
                : _remote.Length > 0 ? $"אין תקשורת עם השרת המשותף {_remote}.\n{x.Message}" : "התוכנה לא הצליחה להיפתח.\n" + x.Message);
            if (_remote.Length > 0) { EditServer(); return; }
            _closing = true;
            Close();
        }
    }

    private IReadOnlyList<string> _problems = [];

    /// <summary>השרת הפנימי עם החיבורים של המשתמש, בלי להפעיל אותו. משמש לשמירת דוח לקובץ בלי חלון.</summary>
    public static WebApplication Server(string folder, ConnectionStore connections)
    {
        if (File.Exists(Path.Combine(folder, "server.txt")) && File.ReadAllText(Path.Combine(folder, "server.txt")).Trim().Length > 0) throw new ReportGenerator.Core.ReportException("התוכנה מחוברת לשרת משותף, והדוחות נמצאים בו. כדי לקבל קובץ מתוכנה אחרת פונים ל-API של השרת.");
        var server = ReportServer.Build(new WebApplicationOptions { ContentRootPath = folder, ApplicationName = typeof(ReportServer).Assembly.GetName().Name }, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        if (connections.Apply(server.Configuration, []) is { Count: > 0 } problems) throw new ReportGenerator.Core.ReportException(string.Join("\n", problems));
        return server;
    }

    private async Task StartLocalServer()
    {
        _server = ReportServer.Build(new WebApplicationOptions { ContentRootPath = _folder, ApplicationName = typeof(ReportServer).Assembly.GetName().Name }, _key);
        _problems = _connections.Apply(_server.Configuration, []);
        _server.Urls.Clear();
        _server.Urls.Add("http://127.0.0.1:0"); // פורט פנוי כלשהו, רק במחשב הזה
        await _server.StartAsync();
    }

    private void SetUp(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false; // F5 מריץ את הדוח ולא טוען מחדש את הדף
        core.DownloadStarting += ChooseFile;
        core.DocumentTitleChanged += (_, _) => Text = core.DocumentTitle;
        core.WebMessageReceived += (_, m) => { string text; try { text = m.TryGetWebMessageAsString(); } catch (ArgumentException) { return; } if (text.StartsWith("theme")) _ = PageThemeAsync(); };
        core.NavigationCompleted += async (_, n) =>
        {
            if (n.IsSuccess) await PageThemeAsync(); // שרת משותף ישן לא שולח הודעה
            if (n.IsSuccess) _ready.TrySetResult(); else _ready.TrySetException(new InvalidOperationException($"הממשק לא נטען ({n.WebErrorStatus})."));
        };
    }

    private void EditServer()
    {
        using var form = new ServerForm(_remote); Theme.Current.Apply(form);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(ServerFile, form.Address);
        Application.Restart();
    }

    private void EditConnections()
    {
        if (_server is null) { Program.ShowError(this, "בשרת משותף מנהל השרת מגדיר את מסדי הנתונים."); return; }
        var before = _connections.Load().Select(c => c.Name).ToList();
        using var form = new ConnectionsForm(_connections); Theme.Current.Apply(form);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var problems = _connections.Apply(_server.Configuration, before.Except(_connections.Load().Select(c => c.Name), StringComparer.OrdinalIgnoreCase));
        if (problems.Count > 0) Program.ShowError(this, string.Join("\n", problems));
        Click("refresh");
    }

    private void OpenReportsFolder()
    {
        var path = Path.Combine(_folder, _server?.Configuration["Reports:Folder"] ?? "App_Data/reports");
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>במקום חלון ההורדות של הדפדפן, חלון שמירה רגיל של Windows.</summary>
    private void ChooseFile(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true;
        var deferral = e.GetDeferral();
        // חלון שנפתח מתוך האירוע עצמו היה תוקע את הממשק, ולכן הוא נפתח מיד אחריו
        BeginInvoke(() =>
        {
            using (deferral)
            {
                var extension = Path.GetExtension(e.ResultFilePath);
                using var dialog = new SaveFileDialog { FileName = Path.GetFileName(e.ResultFilePath), DefaultExt = extension, Filter = $"{extension}|*{extension}|כל הקבצים|*.*", OverwritePrompt = true };
                if (dialog.ShowDialog(this) == DialogResult.OK) e.ResultFilePath = dialog.FileName; else e.Cancel = true;
            }
        });
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        // כש-Windows נכבה לא מעכבים אותו
        if (_closing || e.Cancel || e.CloseReason == CloseReason.WindowsShutDown) return;
        e.Cancel = true;
        try
        {
            if (_interactive && _view.CoreWebView2 is { } core)
            {
                var state = await core.ExecuteScriptAsync("typeof closingState === 'function' ? closingState() : ''");
                if (state == "\"running\"" && !Program.Confirm(this, "דוח עדיין רץ. סגירת התוכנה תעצור אותו. לסגור?")) return;
                if (state == "\"unsaved\"" && !Program.Confirm(this, "יש שינויים שלא נשמרו. לסגור בלי לשמור?")) return;
            }
        }
        catch (InvalidOperationException) { } // הדף כבר לא פעיל, ואין מה לשאול
        _closing = true;
        Enabled = false;
        if (_server is not null)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _server.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        }
        Close();
    }

    // הכפתור נמצא בדוח הפתוח. שרת משותף בגרסה ישנה מכיר רק את הכפתורים של הדף הראשי.
    private const string Find = "const find = id => window.reportTabs?.active()?.document.getElementById(id) || document.getElementById(id);";

    /// <summary>פקודות התפריט לוחצות על הכפתורים של הממשק, כך שיש להן התנהגות אחת.</summary>
    private async void Click(string button)
    {
        if (_view.CoreWebView2 is not { } core) return;
        _view.Focus(); await core.ExecuteScriptAsync($"(() => {{ {Find} find('{button}')?.click(); }})()");
    }

    private async void SetTheme(string choice)
    {
        if (_view.CoreWebView2 is { } core) await core.ExecuteScriptAsync($"setTheme('{choice}')");
    }

    private async Task PageThemeAsync()
    {
        if (_view.CoreWebView2 is not { } core || JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(Theme.Read)) is not { } text || Theme.Parse(text) is not { } theme || IsDisposed) return;
        UseTheme(theme);
        try { File.WriteAllText(ThemeFile, text); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void UseTheme(Theme theme) { theme.Apply(this, _menu); _view.DefaultBackgroundColor = theme.Page; }

    /// <summary>לפני שתפריט נפתח: פקודה שהכפתור שלה כבוי או מוסתר בדוח הפתוח כבויה או מוסתרת גם כאן.</summary>
    public async Task UpdateAsync(ToolStripMenuItem top)
    {
        var items = top.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Tag is string).ToList();
        if (items.Count == 0 || _view.CoreWebView2 is not { } core) return;
        var ids = JsonSerializer.Serialize(items.Select(i => (string)i.Tag!));
        var answer = await core.ExecuteScriptAsync($$"""(() => { {{Find}} const choice = typeof themeChoice === 'function' ? themeChoice() : ''; return {{ids}}.map(id => { if (id.startsWith('theme:')) return id === 'theme:' + choice ? 'on' : ''; const b = find(id); return !b || b.hidden ? 'none' : b.disabled ? 'off' : ''; }); })()""");
        if (JsonSerializer.Deserialize<string[]>(answer) is not { } states || states.Length != items.Count) return;
        foreach (var (item, state) in items.Zip(states)) (item.Available, item.Enabled, item.Checked) = (state != "none", state != "off", state == "on");
    }

    private static ToolStripMenuItem Menu(string text, params ToolStripItem[] items) => new(text, null, items);

    // הקיצורים עצמם מטופלים בדף, כי שם נמצא הסמן. כאן הם רק מוצגים.
    private static ToolStripMenuItem Item(string text, string? shortcut, Action action) => new(text, null, (_, _) => action()) { ShortcutKeyDisplayString = shortcut };
    private ToolStripMenuItem Item(string text, string? shortcut, string button) { var item = Item(text, shortcut, () => Click(button)); item.Tag = button; return item; }
    private ToolStripMenuItem Look(string text, string choice) { var item = Item(text, null, () => SetTheme(choice)); item.Tag = "theme:" + choice; return item; }
}
