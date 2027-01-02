using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ReportGenerator.Runner
{
    internal sealed class SourceForm : Form
    {
        private readonly RadioButton _local = new RadioButton { Text = "התוכנה הראשית במחשב הזה", AutoSize = true }, _remote = new RadioButton { Text = "שרת משותף", AutoSize = true };
        private readonly TextBox _program = new TextBox { Width = 400, RightToLeft = RightToLeft.No }, _server = new TextBox { Width = 400, RightToLeft = RightToLeft.No }, _key = new TextBox { Width = 400, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true };
        public Source Result { get; private set; }

        public SourceForm(Source source)
        {
            Result = source; Text = "מקור הדוחות"; RightToLeft = RightToLeft.Yes; RightToLeftLayout = true; StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = ShowInTaskbar = false; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Font = new Font("Segoe UI", 10f);
            _program.Text = source.Program; _server.Text = source.Server; _key.Text = source.Key; (source.Remote ? _remote : _local).Checked = true;
            var browse = new Button { Text = "בחירה…", AutoSize = true }; browse.Click += (_, __) => { using (var d = new OpenFileDialog { Filter = "ReportGenerator.exe|*.exe", FileName = _program.Text }) if (d.ShowDialog(this) == DialogResult.OK) _program.Text = d.FileName; };
            var ok = new Button { Text = "שמירה", AutoSize = true }; var cancel = new Button { Text = "ביטול", AutoSize = true, DialogResult = DialogResult.Cancel };
            var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(14) }; var row = new FlowLayoutPanel { AutoSize = true }; row.Controls.AddRange(new Control[] { ok, cancel });
            body.Controls.AddRange(new Control[] { _local, new Label { Text = "הקובץ ReportGenerator.exe", AutoSize = true }, _program, browse, _remote, new Label { Text = "כתובת השרת", AutoSize = true }, _server, new Label { Text = "מפתח API. מקבלים אותו ממנהל השרת", AutoSize = true }, _key, row });
            Controls.Add(body); AcceptButton = ok; CancelButton = cancel;
            void Show() { _program.Enabled = browse.Enabled = _local.Checked; _server.Enabled = _key.Enabled = _remote.Checked; }
            _local.CheckedChanged += (_, __) => Show(); Show();
            ok.Click += (_, __) =>
            {
                if (_local.Checked && !File.Exists(_program.Text.Trim())) { Program.Error(this, "הקובץ לא נמצא."); return; }
                if (_remote.Checked)
                {
                    if (!Uri.TryCreate(_server.Text.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) { Program.Error(this, "הכתובת צריכה להתחיל ב-https:// או ב-http://."); return; }
                    if (_key.Text.Trim().Length == 0) { Program.Error(this, "חסר מפתח API."); return; }
                    if (u.Scheme == Uri.UriSchemeHttp && !u.IsLoopback && !Program.Confirm(this, "בכתובת http המפתח והנתונים עוברים ברשת בלי הצפנה. להמשיך?")) return;
                }
                Result = new Source { Program = _program.Text.Trim(), Server = _remote.Checked ? _server.Text.Trim() : "", Key = _remote.Checked ? _key.Text.Trim() : "" }; DialogResult = DialogResult.OK;
            };
        }
    }
}
