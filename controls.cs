// Colors and owner-drawn controls for the settings window.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

static class Theme
{
    public static readonly Color Back = Color.FromArgb(24, 26, 31);
    public static readonly Color Surface = Color.FromArgb(39, 42, 50);
    public static readonly Color Hover = Color.FromArgb(54, 58, 69);
    public static readonly Color Text = Color.FromArgb(232, 234, 238);
    public static readonly Color Muted = Color.FromArgb(150, 156, 168);
    public static readonly Color Disabled = Color.FromArgb(98, 103, 115);
    public static readonly Color Accent = Color.FromArgb(77, 163, 255);
    public static readonly Color AccentHover = Color.FromArgb(120, 186, 255);
    public static readonly Color Error = Color.FromArgb(255, 107, 107);

    // Clears a control to its parent's color and prepares smooth drawing. Returns pixels per 96-DPI unit.
    public static float Begin(Graphics g, Control control)
    {
        g.Clear(control.Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        return g.DpiX / 96;
    }

    public static void Fill(Graphics g, RectangleF r, float radius, Color color)
    {
        using (GraphicsPath path = Round(r, radius))
        using (SolidBrush brush = new SolidBrush(color))
            g.FillPath(brush, path);
    }

    public static void Outline(Graphics g, RectangleF r, float radius, Color color, float width)
    {
        r.Inflate(-width / 2, -width / 2);
        using (GraphicsPath path = Round(r, radius))
        using (Pen pen = new Pen(color, width))
            g.DrawPath(pen, path);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = radius * 2;
        GraphicsPath path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

sealed class MenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
    public override Color MenuBorder { get { return Theme.Hover; } }
    public override Color MenuItemBorder { get { return Theme.Hover; } }
    public override Color MenuItemSelected { get { return Theme.Hover; } }
}

// Rounded button; Active fills it with the accent color.
sealed class FlatButton : Button
{
    bool active, hover, pressed;

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }

    public bool Active
    {
        get { return active; }
        set
        {
            if (active == value)
                return;
            active = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        float unit = Theme.Begin(e.Graphics, this);
        bool lit = hover && !pressed;
        Color back = !Enabled ? Theme.Surface
            : active ? (lit ? Theme.AccentHover : Theme.Accent)
            : lit ? Theme.Hover : Theme.Surface;
        Theme.Fill(e.Graphics, ClientRectangle, 7 * unit, back);
        if (Focused && ShowFocusCues)
            Theme.Outline(e.Graphics, ClientRectangle, 7 * unit, Theme.Text, 2 * unit);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
            !Enabled ? Theme.Disabled : active ? Theme.Back : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
}

// Read-only card with a small caption above a large value.
sealed class StatCard : Control
{
    readonly string caption;
    readonly Font large = new Font("Segoe UI Semibold", 19f), small = new Font("Segoe UI Semibold", 13f);

    public StatCard(string caption)
    {
        this.caption = caption;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = caption;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleName = caption + ": " + Text;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        float unit = Theme.Begin(e.Graphics, this);
        Theme.Fill(e.Graphics, ClientRectangle, 10 * unit, Theme.Surface);
        int pad = (int)(14 * unit), split = (int)(32 * unit);
        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(e.Graphics, caption, Font,
            new Rectangle(pad, (int)(8 * unit), Width - 2 * pad, split - (int)(8 * unit)), Theme.Muted, flags);
        TextRenderer.DrawText(e.Graphics, Text, Text.Length > 10 ? small : large,
            new Rectangle(pad, split, Width - 2 * pad, Height - split - (int)(6 * unit)), Theme.Text, flags);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            large.Dispose();
            small.Dispose();
        }
        base.Dispose(disposing);
    }
}

// Rounded frame around a text box for a DPI such as 800, or 800x1600 for separate X and Y.
sealed class DpiBox : Panel
{
    public readonly TextBox Input = new TextBox();

    public DpiBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.IBeam;
        Input.BorderStyle = BorderStyle.None;
        Input.TextAlign = HorizontalAlignment.Center;
        Input.MaxLength = 11;
        Input.BackColor = Theme.Surface;
        Input.ForeColor = Theme.Text;
        Input.KeyPress += delegate(object s, KeyPressEventArgs e)
        {
            e.Handled = !char.IsControl(e.KeyChar) && (e.KeyChar < '0' || e.KeyChar > '9')
                && e.KeyChar != 'x' && e.KeyChar != 'X';
        };
        Input.Enter += delegate { Input.SelectAll(); Invalidate(); };
        Input.Leave += delegate { Invalidate(); };
        Controls.Add(Input);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Input.Focus();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = Height / 6;
        Input.SetBounds(pad, (Height - Input.Height) / 2, Width - 2 * pad, Input.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        float unit = Theme.Begin(e.Graphics, this);
        Theme.Fill(e.Graphics, ClientRectangle, 7 * unit, Theme.Surface);
        Theme.Outline(e.Graphics, ClientRectangle, 7 * unit,
            Input.Focused ? Theme.Accent : Theme.Hover, (Input.Focused ? 2 : 1) * unit);
    }
}

// Check box drawn as a label with an on/off switch at the right edge.
sealed class ToggleSwitch : CheckBox
{
    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        float unit = Theme.Begin(e.Graphics, this);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        float height = 20 * unit, width = 38 * unit, inset = 3 * unit, knob = height - 2 * inset;
        RectangleF track = new RectangleF(Width - width - 2 * unit, (Height - height) / 2, width, height);
        Theme.Fill(e.Graphics, track, height / 2, Checked ? Theme.Accent : Theme.Hover);
        float x = Checked ? track.Right - inset - knob : track.Left + inset;
        using (SolidBrush brush = new SolidBrush(Checked ? Theme.Back : Theme.Muted))
            e.Graphics.FillEllipse(brush, x, track.Top + inset, knob, knob);
        if (Focused && ShowFocusCues)
        {
            track.Inflate(2 * unit, 2 * unit);
            Theme.Outline(e.Graphics, track, track.Height / 2, Theme.Text, 1.5f * unit);
        }
    }
}
