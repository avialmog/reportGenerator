using System.Drawing;
using ReportGenerator.Core;
using ReportGenerator.Web;

namespace ReportGenerator.Desktop;

/// <summary>הגדרת החיבורים למסדי הנתונים. דבר לא נשמר עד שלוחצים על שמירה.</summary>
internal sealed class ConnectionsForm : Form
{
    private readonly ConnectionStore _store;
    private readonly List<SavedConnection> _items;
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _name = new(), _server = new(), _user = new(), _password = new() { UseSystemPasswordChar = true };
    private readonly ComboBox _database = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _login = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _trust = new() { Text = "לקבל תעודה של השרת בלי לבדוק אותה (לשרת מקומי בלבד)", AutoSize = true };
    private readonly CheckBox _default = new() { Text = "מסד ברירת המחדל", AutoSize = true };
    private readonly Button _test = new() { Text = "בדיקת חיבור", AutoSize = true };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(420, 0) };
    private readonly TableLayoutPanel _fields = new() { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(10, 0, 10, 0) };
    private int _current = -1;
    private bool _filling;

    public ConnectionsForm(ConnectionStore store)
    {
        _store = store;
        _items = store.Load();
        Text = "מסדי נתונים";
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 440);
        MinimumSize = new Size(640, 420);
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        _login.Items.AddRange(["המשתמש של Windows", "שם משתמש וסיסמה של SQL Server"]);

        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Row("שם החיבור", _name); Row("שרת", _server); Row("כניסה", _login); Row("שם משתמש", _user); Row("סיסמה", _password); Row("מסד נתונים", _database);
        Row("", _trust); Row("", _default); Row("", _test); Row("", _status);
        _server.RightToLeft = _user.RightToLeft = _password.RightToLeft = _database.RightToLeft = RightToLeft.No; // שמות באנגלית

        var add = new Button { Text = "הוספה", AutoSize = true };
        var remove = new Button { Text = "מחיקה", AutoSize = true };
        var listButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        listButtons.Controls.AddRange([add, remove]);
        var side = new Panel { Dock = DockStyle.Left, Width = 210, Padding = new Padding(10, 0, 0, 0) };
        side.Controls.Add(_list);
        side.Controls.Add(listButtons);

        var ok = new Button { Text = "שמירה", AutoSize = true };
        var cancel = new Button { Text = "ביטול", AutoSize = true, DialogResult = DialogResult.Cancel };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10) };
        bottom.Controls.AddRange([ok, cancel]);
        Controls.Add(_fields);
        Controls.Add(side);
        Controls.Add(bottom);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        CancelButton = cancel;

        add.Click += (_, _) => { Store(); _items.Add(new SavedConnection(FreeName(), "localhost", "", TrustServerCertificate: true, IsDefault: _items.Count == 0)); Fill(_items.Count - 1); _name.Focus(); _name.SelectAll(); };
        remove.Click += (_, _) =>
        {
            if (_current < 0 || !Program.Confirm(this, $"למחוק את החיבור {_items[_current].Name}? הדוחות השמורים לא יימחקו.")) return;
            var at = _current; _current = -1;
            _items.RemoveAt(at);
            Fill(Math.Min(at, _items.Count - 1));
        };
        _list.SelectedIndexChanged += (_, _) => { if (_filling || _list.SelectedIndex == _current) return; var next = _list.SelectedIndex; Store(); Fill(next); };
        _login.SelectedIndexChanged += (_, _) => _user.Enabled = _password.Enabled = _login.SelectedIndex == 1;
        _test.Click += async (_, _) => await TestAsync();
        ok.Click += (_, _) =>
        {
            Store();
            try { _store.Save(_items); DialogResult = DialogResult.OK; }
            catch (Exception e) when (e is ReportException or IOException or UnauthorizedAccessException) { Program.ShowError(this, e.Message); }
        };

        if (_items.Count == 0) _items.Add(new SavedConnection("ראשי", "localhost", "", TrustServerCertificate: true, IsDefault: true));
        Fill(0);
    }

    private void Row(string label, Control control)
    {
        var row = _fields.RowCount++;
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) }, 0, row);
        if (control is TextBox or ComboBox) control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _fields.Controls.Add(control, 1, row);
    }

    private string FreeName()
    {
        var n = _items.Count + 1;
        while (_items.Any(i => i.Name == $"חיבור {n}")) n++;
        return $"חיבור {n}";
    }

    /// <summary>מעתיק את השדות אל הפריט הנוכחי. סיסמה ריקה משאירה את הקודמת.</summary>
    private void Store()
    {
        if (_current < 0) return;
        var c = _items[_current];
        var isDefault = _default.Checked;
        if (isDefault) for (var i = 0; i < _items.Count; i++) _items[i] = _items[i] with { IsDefault = false };
        _items[_current] = c with
        {
            Name = _name.Text.Trim(), Server = _server.Text.Trim(), Database = _database.Text.Trim(), WindowsAuthentication = _login.SelectedIndex == 0, IsDefault = isDefault,
            User = _login.SelectedIndex == 0 ? null : _user.Text.Trim(), TrustServerCertificate = _trust.Checked,
            ProtectedPassword = _login.SelectedIndex == 0 ? null : _password.Text.Length > 0 ? _store.Protect(_password.Text) : c.ProtectedPassword,
        };
    }

    private void Fill(int index)
    {
        _filling = true;
        _current = index;
        _list.Items.Clear();
        _list.Items.AddRange(_items.Select(i => (object)(i.IsDefault ? i.Name + " (ברירת מחדל)" : i.Name)).ToArray());
        _list.SelectedIndex = index;
        _fields.Enabled = index >= 0;
        var c = index >= 0 ? _items[index] : new SavedConnection("", "", "");
        (_name.Text, _server.Text, _user.Text, _password.Text) = (c.Name, c.Server, c.User ?? "", "");
        _password.PlaceholderText = c.ProtectedPassword is null ? "" : "הסיסמה שמורה";
        _database.Items.Clear();
        _database.Text = c.Database;
        _login.SelectedIndex = c.WindowsAuthentication ? 0 : 1;
        (_trust.Checked, _default.Checked, _status.Text) = (c.TrustServerCertificate, c.IsDefault, "");
        _filling = false;
    }

    private async Task TestAsync()
    {
        Store();
        _test.Enabled = false;
        _status.ForeColor = Theme.Current.Muted;
        _status.Text = "מתחבר…";
        try
        {
            var tested = _current;
            var names = await SqlServerDatabase.TestAsync(_store.ConnectionString(_items[_current]), CancellationToken.None);
            if (IsDisposed || tested != _current) return;
            var chosen = _database.Text;
            _database.Items.Clear();
            _database.Items.AddRange(names.Select(n => (object)n).ToArray());
            _database.Text = chosen;
            _status.ForeColor = Theme.Current.Main;
            _status.Text = chosen.Length > 0 ? "החיבור תקין." : "החיבור תקין. עכשיו אפשר לבחור מסד נתונים מהרשימה.";
        }
        catch (Exception e)
        {
            if (IsDisposed) return;
            _status.ForeColor = Theme.Current.Bad;
            _status.Text = e.Message;
        }
        finally { if (!IsDisposed) _test.Enabled = true; }
    }
}
