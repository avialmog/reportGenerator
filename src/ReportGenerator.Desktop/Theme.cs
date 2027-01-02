using System.Drawing;
using System.Runtime.InteropServices;

namespace ReportGenerator.Desktop;

/// <summary>הצבעים של התפריט. אותם צבעים כמו בממשק עצמו (app.css), כדי שהתפריט והדף ייראו כיחידה אחת.</summary>
internal sealed record Theme(bool Dark, Color Ink, Color Muted, Color Line, Color Card, Color Hover, Color Main, Color Page)
{
    public static readonly Theme Light = new(false, Hex(0x1c2b33), Hex(0x5b6b74), Hex(0xd5dde1), Color.White, Hex(0xe2eeee), Hex(0x155e63), Hex(0xeef2f3));
    public static readonly Theme Night = new(true, Hex(0xe4ecee), Hex(0x9fb0b7), Hex(0x3a4a52), Hex(0x1b262b), Hex(0x23393d), Hex(0x6fc7c7), Hex(0x11181b));

    private static Color Hex(int rgb) => Color.FromArgb(unchecked((int)0xff000000) | rgb);

    public void Apply(Form form, MenuStrip menu)
    {
        form.BackColor = Page;
        (menu.Renderer, menu.BackColor, menu.ForeColor) = (new MenuRenderer(this), Card, Ink);
        menu.Invalidate(true);
        var dark = Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); // שורת הכותרת של החלון. גרסאות ישנות של Windows מתעלמות מזה.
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
