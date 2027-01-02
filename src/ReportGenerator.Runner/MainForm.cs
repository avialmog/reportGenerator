using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ReportGenerator.Runner
{
    /// <summary>רשימת הדוחות מימין, ומשמאל הפרמטרים, כפתור הרצה והתוצאה. אין כאן עריכה של דוחות.</summary>
    internal sealed class MainForm : Form
    {
        private sealed class ReportItem { public string Id = "", Name = ""; public Dictionary<string, object?> Data = new Dictionary<string, object?>(); public override string ToString() => Name; }

        private readonly TextBox _search = new TextBox { Dock = DockStyle.Top, AccessibleName = "חיפוש דוח" };
        private readonly ListBox _list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "דוחות" };
        private readonly FlowLayoutPanel _parameters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(0, 260), AutoScroll = true, Padding = new Padding(6) };
        private readonly Button _run = new Button { Text = "הרצה", AutoSize = true, Enabled = false }, _stop = new Button { Text = "ביטול", AutoSize = true, Enabled = false }, _excel = new Button { Text = "שמירה ל-Excel…", AutoSize = true, Enabled = false }, _source = new Button { Text = "מקור הדוחות…", AutoSize = true }, _reset = new Button { Text = "ערכי ברירת המחדל", AutoSize = true, Enabled = false };
        private readonly CheckBox _all = new CheckBox { Text = "כל השורות", AutoSize = true, Margin = new Padding(8, 8, 8, 3) };
        private readonly TabControl _results = new TabControl { Dock = DockStyle.Fill, RightToLeftLayout = true };
        private readonly Label _title = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 34, Font = new Font("Segoe UI", 13f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
        private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly List<ParameterBox> _boxes = new List<ParameterBox>();
        private List<ReportItem> _reports = new List<ReportItem>();
        private Engine? _engine; private Source _from; private ReportItem? _current; private string? _first; private CancellationTokenSource? _running; private Dictionary<string, object>? _sent; private int _choosing;

        public MainForm(Source source, string? first = null)
        {
            _from = source; _first = first; Text = Program.Title; Font = new Font("Segoe UI", 10f); Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            RightToLeft = RightToLeft.Yes; RightToLeftLayout = true; ClientSize = new Size(1150, 720); MinimumSize = new Size(700, 450); StartPosition = FormStartPosition.CenterScreen; KeyPreview = true;
            var side = new Panel { Dock = DockStyle.Left, Width = 270, Padding = new Padding(8) }; side.Controls.Add(_list); side.Controls.Add(_search); side.Controls.Add(new Label { Text = "דוחות שמורים", Dock = DockStyle.Top, Height = 26 });
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(3) }; buttons.Controls.AddRange(new Control[] { _run, _stop, _all, _excel, _reset, _source });
            var status = new StatusStrip { RightToLeft = RightToLeft.Yes }; status.Items.Add(_status);
            var main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) }; main.Controls.Add(_results); main.Controls.Add(buttons); main.Controls.Add(_parameters); main.Controls.Add(_title);
            Controls.Add(main); Controls.Add(side); Controls.Add(status);
            _search.TextChanged += (_, __) => Fill(); _list.SelectedIndexChanged += async (_, __) => await Guard(ChooseAsync);
            _run.Click += async (_, __) => await Guard(RunAsync); _stop.Click += (_, __) => _running?.Cancel(); _excel.Click += async (_, __) => await Guard(ExcelAsync); _reset.Click += (_, __) => { foreach (var b in _boxes) b.Value = b.Default; };
            _source.Click += async (_, __) => { using (var f = new SourceForm(_from)) { if (f.ShowDialog(this) != DialogResult.OK) return; _from = f.Result; } await Guard(async () => { _from.Save(); await ConnectAsync(); }); };
            KeyDown += async (_, e) => { if (e.KeyCode == Keys.F5) { e.Handled = true; if (_run.Enabled) await Guard(RunAsync); } else if (e.KeyCode == Keys.Escape) _running?.Cancel(); };
            Shown += async (_, __) => await Guard(ConnectAsync); FormClosed += (_, __) => { _running?.Cancel(); _engine?.Dispose(); };
        }

        /// <summary>בבדיקה האוטומטית אין מי שיסגור את ההודעה.</summary>
        public bool Quiet; public string LastError = "";
        private async Task Guard(Func<Task> action)
        {
            try { LastError = ""; await action(); }
            catch (OperationCanceledException) { _status.Text = "ההרצה בוטלה."; }
            catch (Exception e) when (e is RunnerException || e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is System.ComponentModel.Win32Exception) { LastError = e.Message; _status.Text = "שגיאה"; if (!Quiet && !IsDisposed) Program.Error(this, e.Message); }
        }

        public async Task ConnectAsync()
        {
            _status.Text = _from.Remote ? "מתחבר לשרת…" : "מפעיל את המנוע של הדוחות…"; _source.Enabled = false; UseWaitCursor = true; _reports.Clear(); Fill();
            try
            {
                _engine?.Dispose(); var engine = new Engine(); _engine = engine; await engine.ConnectAsync(_from);
                _reports = Json.List(await engine.SendAsync(HttpMethod.Get, "reports")).Select(Json.Object).Select(d => new ReportItem { Id = Json.Text(d, "id"), Name = Json.Text(d, "name"), Data = d }).ToList();
            }
            finally { UseWaitCursor = false; _source.Enabled = true; }
            Fill(); _status.Text = _reports.Count == 0 ? "אין דוחות שמורים. בונים ושומרים אותם בתוכנה הראשית." : _reports.Count == 1 ? "דוח אחד" : $"{_reports.Count} דוחות";
            if (_first is null) return;
            var wanted = _reports.FirstOrDefault(r => r.Id.Equals(_first, StringComparison.OrdinalIgnoreCase) || r.Name.Equals(_first, StringComparison.CurrentCultureIgnoreCase)); var name = _first; _first = null;
            if (wanted is null) throw new RunnerException($"אין דוח שמור בשם {name}."); _list.SelectedItem = wanted;
        }

        private void Fill()
        {
            var word = _search.Text.Trim(); _list.BeginUpdate(); _list.Items.Clear();
            _list.Items.AddRange(_reports.Where(r => r.Name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray<object>()); if (_current != null && _list.Items.Contains(_current)) _list.SelectedItem = _current; _list.EndUpdate();
        }

        private async Task ChooseAsync()
        {
            if (!(_list.SelectedItem is ReportItem r) || ReferenceEquals(r, _current) || _engine is null) return;
            var mine = ++_choosing; _running?.Cancel(); _current = r; _run.Enabled = _excel.Enabled = _reset.Enabled = false; _sent = null; ClearResults(); _parameters.Controls.Clear(); _boxes.Clear(); _title.Text = r.Name; _status.Text = "קורא את הפרמטרים…";
            var boxes = new List<ParameterBox>();
            foreach (var p in Json.List(Json.Get(r.Data, "parameters")).Select(Json.Object))
            {
                IReadOnlyList<Choice>? choices = null;
                if (Json.Flag(p, "hasChoices")) choices = Json.List(await _engine.SendAsync(HttpMethod.Get, $"reports/{r.Id}/choices/{Uri.EscapeDataString(Json.Text(p, "name"))}")).Select(Json.Object).Select(c => new Choice { Value = Json.Text(c, "value"), Text = Json.Text(c, "label") is { Length: > 0 } t ? t : Json.Text(c, "value") }).ToList();
                if (mine != _choosing) return; boxes.Add(new ParameterBox(p, choices));
            }
            // הערכים מההרצה האחרונה, אם נשמרים במסד. בלעדיהם נשארת ברירת המחדל.
            if (boxes.Count > 0) try { var saved = Json.Object(Json.Get(Json.Object(await _engine.SendAsync(HttpMethod.Get, ValuesPath(r))), "values")); foreach (var b in boxes) foreach (var s in saved) if (s.Key.Equals(b.Name, StringComparison.OrdinalIgnoreCase)) b.Value = s.Value?.ToString() ?? ""; } catch (RunnerException) { }
            if (mine != _choosing) return;
            _boxes.AddRange(boxes); _parameters.SuspendLayout();
            foreach (var b in boxes)
            {
                var cell = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(6, 2, 6, 6) };
                cell.Controls.Add(new Label { Text = b.Label + (b.Required ? " *" : ""), AutoSize = true }); cell.Controls.Add(b.Input); _parameters.Controls.Add(cell);
            }
            _parameters.ResumeLayout(); _run.Enabled = true; _reset.Enabled = boxes.Count > 0; _status.Text = boxes.Count == 0 ? "אין פרמטרים. לוחצים על הרצה." : "ממלאים ערכים ולוחצים על הרצה.";
        }
        private static string ValuesPath(ReportItem r) => $"reports/{r.Id}/values?user={Uri.EscapeDataString(Environment.UserName)}";

        public async Task RunAsync()
        {
            if (_current is null || _engine is null || _running != null) return;
            if (_boxes.FirstOrDefault(b => b.Required && b.Value.Length == 0) is { } missing) { missing.Input.Focus(); throw new RunnerException($"יש להזין ערך עבור {missing.Label}."); }
            var report = _current; var values = _boxes.ToDictionary(b => b.Name, b => (object)b.Value); var body = new Dictionary<string, object> { ["parameters"] = values };
            var clock = System.Diagnostics.Stopwatch.StartNew(); var stop = _running = new CancellationTokenSource(); _run.Enabled = _excel.Enabled = false; _stop.Enabled = true; ClearResults();
            var timer = new System.Windows.Forms.Timer { Interval = 500 }; timer.Tick += (_, __) => _status.Text = $"הדוח רץ, {clock.Elapsed.TotalSeconds:0} שניות…"; timer.Start(); _status.Text = "הדוח רץ…";
            try
            {
                var answer = Json.Object(await _engine.SendAsync(HttpMethod.Post, $"reports/{report.Id}/run?format=table{(_all.Checked ? "&rows=all" : "")}", body, stop.Token));
                if (!ReferenceEquals(report, _current)) return;
                timer.Stop(); _sent = body; _excel.Enabled = true; Show(answer, clock.Elapsed);
                var changed = _boxes.Where(b => b.Value != b.Default).ToDictionary(b => b.Name, b => (object)b.Value);
                if (_boxes.Count > 0) try { await _engine.SendAsync(HttpMethod.Put, ValuesPath(report), changed); } catch (RunnerException e) { _status.Text += " " + e.Message; }
            }
            finally { timer.Dispose(); _running = null; stop.Dispose(); _stop.Enabled = false; _run.Enabled = _boxes.Count > 0 || _current != null; }
        }

        private void ClearResults() { foreach (TabPage p in _results.TabPages.Cast<TabPage>().ToList()) p.Dispose(); _results.TabPages.Clear(); }

        public void Show(Dictionary<string, object?> answer, TimeSpan time)
        {
            ClearResults(); var results = Json.List(Json.Get(answer, "results")).Select(Json.Object).ToList(); var notes = new List<string>(); var total = 0;
            foreach (var r in results)
            {
                var rows = Json.List(Json.Get(r, "rows")).Select(x => new GridRow(Json.Object(x))).ToList(); var count = rows.Count(x => x.Detail); total += count; var cut = Json.Flag(r, "truncated") || Json.Get(r, "shortened") is int n && n > 0;
                var page = new TabPage($"{(Json.Text(r, "name") is { Length: > 0 } name ? name : "תוצאה")} ({count:N0}{(cut ? "+" : "")})") { RightToLeft = RightToLeft.Yes };
                page.Controls.Add(new ResultGrid(Json.List(Json.Get(r, "columns")).Select(Json.Object).ToList(), rows)); _results.TabPages.Add(page);
                if (cut) notes.Add(_all.Checked ? "הדוח ארוך ממה שאפשר להציג. ב-Excel נשמרות כל השורות." : "מוצגת תחילת הדוח. מסמנים \"כל השורות\" ומריצים שוב כדי לראות הכול."); notes.AddRange(Json.List(Json.Get(r, "warnings")).Select(w => w?.ToString() ?? ""));
            }
            _status.Text = string.Join(" ", new[] { $"{total:N0} רשומות, {time.TotalSeconds:0.0} שניות." }.Concat(notes.Distinct()));
        }

        private async Task ExcelAsync()
        {
            if (_current is null || _engine is null || _sent is null || _running != null) return; var report = _current;
            using (var save = new SaveFileDialog { Filter = "Excel|*.xlsx", DefaultExt = "xlsx", FileName = string.Concat(report.Name.Split(Path.GetInvalidFileNameChars())) })
            {
                if (save.ShowDialog(this) != DialogResult.OK) return;
                var stop = _running = new CancellationTokenSource(); _run.Enabled = _excel.Enabled = false; _stop.Enabled = true; _status.Text = "שומר ל-Excel…";
                try { File.WriteAllBytes(save.FileName, await _engine.DownloadAsync($"reports/{report.Id}/run?format=xlsx", _sent, stop.Token)); _status.Text = $"נשמר: {save.FileName}"; }
                finally { _running = null; stop.Dispose(); _stop.Enabled = false; _run.Enabled = true; _excel.Enabled = ReferenceEquals(report, _current); }
            }
        }
        public int ReportCount => _list.Items.Count; public int ParameterCount => _boxes.Count; public void Choose(int i) => _list.SelectedIndex = i; public bool CanRun => _run.Enabled;
    }

    internal sealed class GridRow
    {
        public readonly string[] Cells; public readonly bool Detail, Header;
        public GridRow(Dictionary<string, object?> d)
        {
            var kind = Json.Text(d, "kind"); Detail = kind == "detail"; Header = kind == "groupHeader"; Cells = Json.List(Json.Get(d, "cells")).Select(c => c?.ToString() ?? "").ToArray();
            if (Json.Text(d, "text") is { Length: > 0 } text && Cells.Length > 0) Cells[0] = Cells[0].Length == 0 ? text : $"{text} {Cells[0]}";
        }
    }

    /// <summary>הטבלה מצוירת רק מהשורות שרואים, ולכן גם דוח ארוך נפתח מיד.</summary>
    internal sealed class ResultGrid : DataGridView
    {
        public ResultGrid(List<Dictionary<string, object?>> columns, List<GridRow> rows)
        {
            Dock = DockStyle.Fill; VirtualMode = true; ReadOnly = true; AllowUserToAddRows = AllowUserToDeleteRows = false; AllowUserToOrderColumns = true; RowHeadersVisible = false; BackgroundColor = SystemColors.Window; BorderStyle = BorderStyle.None; SelectionMode = DataGridViewSelectionMode.CellSelect; ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText; DoubleBuffered = true;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            foreach (var c in columns)
            {
                var number = Json.Text(c, "kind") is "integer" or "decimal"; var index = Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Json.Text(c, "header"), SortMode = DataGridViewColumnSortMode.NotSortable });
                // בטבלה מימין לשמאל, "שמאל" של הרכיב הוא תחילת השורה
                Columns[index].DefaultCellStyle.Alignment = number ? DataGridViewContentAlignment.MiddleRight : DataGridViewContentAlignment.MiddleLeft;
            }
            RowCount = rows.Count; var bold = new Font("Segoe UI", 10f, FontStyle.Bold);
            CellValueNeeded += (_, e) => { var r = rows[e.RowIndex]; e.Value = e.ColumnIndex < r.Cells.Length ? r.Cells[e.ColumnIndex] : ""; };
            CellFormatting += (_, e) => { var r = rows[e.RowIndex]; if (r.Detail) return; e.CellStyle.Font = bold; e.CellStyle.BackColor = r.Header ? Color.FromArgb(226, 238, 238) : Color.FromArgb(240, 245, 245); e.CellStyle.Alignment = e.ColumnIndex == 0 ? DataGridViewContentAlignment.MiddleLeft : e.CellStyle.Alignment; };
            // הרוחב נקבע לפי תחילת הדוח. מדידה של כל השורות הייתה איטית.
            using (var g = CreateGraphics()) for (var i = 0; i < Columns.Count; i++) { var widest = rows.Where(r => r.Detail).Take(200).Select(r => i < r.Cells.Length ? r.Cells[i] : "").Concat(new[] { Columns[i].HeaderText }).OrderByDescending(t => t.Length).First(); Columns[i].Width = Math.Min(420, Math.Max(70, (int)g.MeasureString(widest, bold).Width + 24)); }
        }
    }
}
