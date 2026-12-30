using System.Drawing;

namespace ReportGenerator.Desktop;

/// <summary>הכתובת של שרת משותף. כשהיא ריקה התוכנה עובדת לבד, מול החיבורים שהוגדרו במחשב הזה.</summary>
internal sealed class ServerForm : Form
{
    private readonly TextBox _address = new() { Dock = DockStyle.Top, RightToLeft = RightToLeft.No };

    public string Address => _address.Text.Trim();

    public ServerForm(string address)
    {
        Text = "שרת משותף";
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(520, 190);
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        Padding = new Padding(14);
        _address.Text = address;

        var text = new Label { Dock = DockStyle.Top, Height = 84, Text = "בשרת משותף מנהל קובע משתמשים והרשאות, והדוחות משותפים לכולם. כותבים את הכתובת שקיבלתם, למשל https://reports.example.com.\nשדה ריק: עבודה מקומית, כמו עד עכשיו." };
        var ok = new Button { Text = "שמירה והפעלה מחדש", AutoSize = true };
        var cancel = new Button { Text = "ביטול", AutoSize = true, DialogResult = DialogResult.Cancel };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bottom.Controls.AddRange([ok, cancel]);
        Controls.Add(_address);
        Controls.Add(text);
        Controls.Add(bottom);
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            if (Address.Length > 0 && !IsValid(Address)) { Program.ShowError(this, "הכתובת צריכה להתחיל ב-https:// או ב-http://."); return; }
            if (Address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !new Uri(Address).IsLoopback && !Program.Confirm(this, "בכתובת http הסיסמה והנתונים עוברים ברשת בלי הצפנה. להמשיך?")) return;
            DialogResult = DialogResult.OK;
        };
    }

    public static bool IsValid(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);
}
