using System.Drawing;
using System.Runtime.InteropServices;

namespace ReportGenerator.Desktop;

/// <summary>הצבעים של התפריט. אותם צבעים כמו בממשק עצמו (app.css), כדי שהתפריט והדף ייראו כיחידה אחת.</summary>
internal sealed record Theme(bool Dark, Color Ink, Color Muted, Color Line, Color Card, Color Hover, Color Main, Color Page, Color Bad)
{
    /// <summary>עד שהדף נטען, ובפעם הראשונה</summary>
    public static readonly Theme Light = Parse("light|#1c2b33|#5b6b74|#d5dde1|#ffffff|#e2eeee|#155e63|#eef2f3|#8c2318")!;
    /// <summary>קורא מהדף את הצבעים של המראה שנבחר, וכך ערכה חדשה ב-app.css חלה גם על החלון. עובד גם מול שרת משותף ישן.</summary>
    public const string Read = "(() => { const s = getComputedStyle(document.documentElement); return [document.documentElement.dataset.theme, ...['ink', 'muted', 'line', 'card', 'soft', 'main', 'bg', 'badInk'].map(n => s.getPropertyValue('--' + n).trim())].join('|'); })()";
    public static Theme Current { get; private set; } = Light;

    /// <summary>null כשהטקסט אינו רשימה של צבעים</summary>
    public static Theme? Parse(string text)
    {
        var parts = text.Trim().Split('|'); if (parts.Length != 9 || parts[0] is not ("light" or "dark")) return null;
        var c = new Color[8];
        for (var i = 0; i < 8; i++)
        {
            var hex = parts[i + 1].TrimStart('#'); if (hex.Length == 3) hex = string.Concat(hex.Select(x => $"{x}{x}"));
            if (hex.Length != 6 || !int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb)) return null;
            c[i] = Color.FromArgb(unchecked((int)0xff000000) | rgb);
        }
        return new(parts[0] == "dark", c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7]);
    }

    public void Apply(Form form, MenuStrip menu)
    {
        Current = this; form.BackColor = Page;
        (menu.Renderer, menu.BackColor, menu.ForeColor) = (new MenuRenderer(this), Card, Ink);
        menu.Invalidate(true);
        TitleBar(form);
    }

    /// <summary>שורת הכותרת של החלון. גרסאות ישנות של Windows מתעלמות מזה.</summary>
    private void TitleBar(Form form) { var dark = Dark ? 1 : 0; _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); }

    /// <summary>חלון הגדרות שנפתח מעל התוכנה</summary>
    public void Apply(Form dialog) { (dialog.BackColor, dialog.ForeColor) = (Card, Ink); foreach (Control c in dialog.Controls) Paint(c); TitleBar(dialog); }

    private void Paint(Control c)
    {
        if (c is TextBoxBase or ListBox or ComboBox) (c.BackColor, c.ForeColor) = (Page, Ink);
        switch (c)
        {
            case TextBox t: t.BorderStyle = BorderStyle.FixedSingle; break;
            case ListBox l: l.BorderStyle = BorderStyle.FixedSingle; break;
            case ComboBox b:
                b.FlatStyle = FlatStyle.Flat; if (b.DropDownStyle != ComboBoxStyle.DropDownList) break;
                b.DrawMode = DrawMode.OwnerDrawFixed; // ברשימה לבחירה בלבד Windows מתעלם מצבע הרקע
                b.DrawItem += (_, e) =>
                {
                    var chosen = e.State.HasFlag(DrawItemState.Selected) && !e.State.HasFlag(DrawItemState.ComboBoxEdit);
                    using var back = new SolidBrush(chosen ? Hover : Page); e.Graphics.FillRectangle(back, e.Bounds);
                    if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, b.GetItemText(b.Items[e.Index]), b.Font, e.Bounds, Ink, TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.VerticalCenter);
                };
                break;
            case Button b: (b.FlatStyle, b.BackColor, b.ForeColor, b.FlatAppearance.BorderColor, b.FlatAppearance.MouseOverBackColor) = (FlatStyle.Flat, Card, Ink, Line, Hover); break;
        }
        foreach (Control inside in c.Controls) Paint(inside);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private sealed class MenuRenderer(Theme theme) : ToolStripProfessionalRenderer(new Colors(theme))
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) =>
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.Item.Enabled ? theme.Ink : Color.FromArgb(150, theme.Muted), e.TextFormat);

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = theme.Ink; base.OnRenderArrow(e); }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) =>
            TextRenderer.DrawText(e.Graphics, "✓", e.Item.Font, e.ImageRectangle, theme.Main, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private sealed class Colors : ProfessionalColorTable
    {
        private readonly Theme _t;
        public Colors(Theme theme) { _t = theme; UseSystemColors = false; }
        public override Color MenuStripGradientBegin => _t.Card;
        public override Color MenuStripGradientEnd => _t.Card;
        public override Color ToolStripBorder => _t.Line;
        public override Color ToolStripDropDownBackground => _t.Card;
        public override Color ImageMarginGradientBegin => _t.Card;
        public override Color ImageMarginGradientMiddle => _t.Card;
        public override Color ImageMarginGradientEnd => _t.Card;
        public override Color MenuBorder => _t.Line;
        public override Color MenuItemBorder => _t.Main;
        public override Color MenuItemSelected => _t.Hover;
        public override Color MenuItemSelectedGradientBegin => _t.Hover;
        public override Color MenuItemSelectedGradientEnd => _t.Hover;
        public override Color MenuItemPressedGradientBegin => _t.Hover;
        public override Color MenuItemPressedGradientMiddle => _t.Hover;
        public override Color MenuItemPressedGradientEnd => _t.Hover;
        public override Color SeparatorDark => _t.Line;
        public override Color SeparatorLight => _t.Card;
    }
}
