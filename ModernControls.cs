using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Drawing.Drawing2D;

namespace MapleGlass;

internal static class UiTheme
{
    // Pure flat dark surface hierarchy — zero gradients.
    public static readonly Color BgBase = Color.FromArgb(14, 17, 22);       // #0E1116 outer chrome
    public static readonly Color BgSurface = Color.FromArgb(20, 24, 31);    // #14181F nav / elevated card
    public static readonly Color BgControl = Color.FromArgb(28, 33, 43);    // #1C212B button fill
    public static readonly Color BgHover = Color.FromArgb(39, 46, 59);      // #272E3B hover fill
    public static readonly Color BgPressed = Color.FromArgb(48, 57, 73);    // #303949 pressed fill
    public static readonly Color BgInput = Color.FromArgb(13, 16, 21);      // #0D1015 input interior

    public static readonly Color BorderSubtle = Color.FromArgb(38, 45, 58); // #262D3A 1px hairlines
    public static readonly Color BorderFrame = Color.FromArgb(46, 54, 70);  // #2E3646 default window rim

    public static readonly Color TextPrimary = Color.FromArgb(232, 237, 244);   // #E8EDF4
    public static readonly Color TextSecondary = Color.FromArgb(144, 155, 172); // #909BAC
    public static readonly Color TextMuted = Color.FromArgb(100, 110, 126);     // #646E7E

    public static readonly Color Accent = Color.FromArgb(59, 130, 246);         // #3B82F6 primary blue
    public static readonly Color AccentSoft = Color.FromArgb(26, 44, 74);       // #1A2C4A active pill fill
    public static readonly Color AccentCyan = Color.FromArgb(34, 211, 238);     // #22D3EE click-through lock
    public static readonly Color AccentCyanSoft = Color.FromArgb(17, 50, 61);
    public static readonly Color AccentGreen = Color.FromArgb(52, 211, 153);    // #34D399 running timer
    public static readonly Color AccentGreenSoft = Color.FromArgb(17, 45, 37);
    public static readonly Color AccentGreenBorder = Color.FromArgb(29, 78, 63);
    public static readonly Color AccentAmber = Color.FromArgb(251, 191, 36);    // #FBBF24 warning <=5s
    public static readonly Color AccentAmberSoft = Color.FromArgb(56, 40, 14);
    public static readonly Color AccentAmberBorder = Color.FromArgb(146, 94, 18);
    public static readonly Color AccentRed = Color.FromArgb(239, 68, 68);       // #EF4444 expired / danger
    public static readonly Color AccentRedSoft = Color.FromArgb(66, 22, 26);

    public static readonly Color DotYouTube = Color.FromArgb(239, 68, 68);
    public static readonly Color DotBahamut = Color.FromArgb(6, 182, 212);
    public static readonly Color DotNetflix = Color.FromArgb(229, 9, 20);
    public static readonly Color DotEbook = Color.FromArgb(245, 158, 11);

    // Shared process-lifetime fonts & menu renderer eliminate repeated GDI HFONT allocations/leaks.
    public static readonly Font FontUi = new("Microsoft JhengHei UI", 8.5f);
    public static readonly Font FontUiBold = new("Microsoft JhengHei UI", 8.5f, FontStyle.Bold);
    public static readonly Font FontDialog = new("Microsoft JhengHei UI", 9f);
    public static readonly Font FontSmall = new("Microsoft JhengHei UI", 8.2f);
    public static readonly Font FontSmallBold = new("Microsoft JhengHei UI", 8.2f, FontStyle.Bold);
    public static readonly Font FontBadge = new("Microsoft JhengHei UI", 8f, FontStyle.Bold);
    public static readonly Font FontNavArrow = new("Segoe UI", 11f);
    public static readonly Font FontMono = new("Consolas", 8.5f);
    public static readonly Font FontMonoBold = new("Consolas", 9f, FontStyle.Bold);
    public static readonly DarkMenuRenderer MenuRenderer = new();

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int r = Math.Max(1, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2));
        int d = r * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Panel MakeHairlineHorizontal() => new()
    {
        Dock = DockStyle.Top,
        Height = 1,
        BackColor = BorderSubtle
    };

    public static Panel MakeHairlineVertical(int height = 16) => new()
    {
        Size = new Size(1, height),
        BackColor = BorderSubtle,
        Margin = new Padding(5, 5, 5, 0)
    };
}

internal sealed class PillButton : Control
{
    private bool _hovered;
    private bool _pressed;
    private GraphicsPath? _cachedPath;
    private int _cachedW, _cachedH, _cachedR;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = UiTheme.BgControl;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color HoverColor { get; set; } = UiTheme.BgHover;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color PressColor { get; set; } = UiTheme.BgPressed;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = Color.Transparent;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? DotColor { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CornerRadius { get; set; } = 6;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AutoWidth { get; set; }

    public PillButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        ForeColor = UiTheme.TextPrimary;
        BackColor = Color.Transparent;
        Height = 24;
        TabStop = false;
    }

    [AllowNull]
    public override string Text
    {
        get => base.Text;
        set
        {
            string normalized = value ?? string.Empty;
            if (base.Text == normalized) return;
            base.Text = normalized;
            if (AutoWidth) UpdateAutoWidth();
            Invalidate();
        }
    }

    public void UpdateAutoWidth()
    {
        Size measured = TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, Height), TextFormatFlags.NoPadding);
        int dotExtra = DotColor.HasValue ? 12 : 0;
        int target = Math.Max(MinimumSize.Width, measured.Width + 18 + dotExtra);
        if (Width != target)
            Width = target;
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (AutoWidth) UpdateAutoWidth();
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_pressed) { _pressed = false; Invalidate(); }
        base.OnMouseUp(e);
    }

    private GraphicsPath GetBorderPath()
    {
        if (_cachedPath is null || _cachedW != Width || _cachedH != Height || _cachedR != CornerRadius)
        {
            _cachedPath?.Dispose();
            _cachedPath = UiTheme.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius);
            _cachedW = Width;
            _cachedH = Height;
            _cachedR = CornerRadius;
        }
        return _cachedPath;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color bg = _pressed ? PressColor : (_hovered ? HoverColor : FillColor);
        GraphicsPath path = GetBorderPath();

        if (bg.A > 0)
        {
            using var brush = new SolidBrush(bg);
            g.FillPath(brush, path);
        }
        if (BorderColor.A > 0)
        {
            using var pen = new Pen(BorderColor, 1f);
            g.DrawPath(pen, path);
        }

        Rectangle textRect = new(0, 0, Width, Height);
        if (DotColor.HasValue)
        {
            const int dotSize = 6;
            int dotX = 9;
            int dotY = (Height - dotSize) / 2;
            using var dotBrush = new SolidBrush(DotColor.Value);
            g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
            textRect = new Rectangle(dotX + dotSize + 3, 0, Width - (dotX + dotSize + 5), Height);
        }

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            textRect,
            Enabled ? ForeColor : UiTheme.TextMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cachedPath?.Dispose();
            _cachedPath = null;
        }
        base.Dispose(disposing);
    }
}

internal sealed class SlimSlider : Control
{
    private int _minimum;
    private int _maximum = 100;
    private int _value = 50;
    private bool _dragging;
    private bool _hovered;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color TrackColor { get; set; } = UiTheme.BorderSubtle;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = UiTheme.Accent;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ThumbColor { get; set; } = UiTheme.TextPrimary;

    public event EventHandler? ValueChanged;
    public event EventHandler? ValueCommitted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum
    {
        get => _minimum;
        set { _minimum = value; if (_value < value) Value = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum
    {
        get => _maximum;
        set { _maximum = Math.Max(value, _minimum + 1); if (_value > _maximum) Value = _maximum; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (_value == clamped) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public SlimSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        Size = new Size(70, 24);
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            Capture = true;
            SetValueFromX(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
            SetValueFromX(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            Invalidate();
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int step = Math.Sign(e.Delta) * 5;
        if (step != 0)
        {
            Value += step;
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        }
        base.OnMouseWheel(e);
    }

    private void SetValueFromX(int x)
    {
        const int pad = 7;
        int usable = Math.Max(1, Width - pad * 2);
        double ratio = Math.Clamp((double)(x - pad) / usable, 0.0, 1.0);
        Value = _minimum + (int)Math.Round(ratio * (_maximum - _minimum));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        const int pad = 7;
        const int trackH = 4;
        int trackW = Math.Max(4, Width - pad * 2);
        int trackY = (Height - trackH) / 2;

        double ratio = (double)(_value - _minimum) / Math.Max(1, _maximum - _minimum);
        int fillW = (int)Math.Round(trackW * ratio);
        int thumbX = pad + fillW;

        using (GraphicsPath trackPath = UiTheme.RoundedRect(new Rectangle(pad, trackY, trackW, trackH), 2))
        using (var trackBrush = new SolidBrush(TrackColor))
            g.FillPath(trackBrush, trackPath);

        if (fillW >= 3)
        {
            using GraphicsPath fillPath = UiTheme.RoundedRect(new Rectangle(pad, trackY, fillW, trackH), 2);
            using var fillBrush = new SolidBrush(FillColor);
            g.FillPath(fillBrush, fillPath);
        }

        int thumbD = (_hovered || _dragging) ? 12 : 10;
        var thumbRect = new Rectangle(thumbX - thumbD / 2, (Height - thumbD) / 2, thumbD, thumbD);
        using (var thumbBrush = new SolidBrush(ThumbColor))
            g.FillEllipse(thumbBrush, thumbRect);
        using (var thumbRing = new Pen(UiTheme.BgBase, 1.5f))
            g.DrawEllipse(thumbRing, thumbRect);
    }
}

internal sealed class RoundedInputBox : Panel
{
    public TextBox InnerBox { get; }
    private bool _focused;
    private GraphicsPath? _cachedPath;
    private int _cachedW, _cachedH;

    public RoundedInputBox(string placeholder)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.BgSurface;
        Padding = new Padding(9, 4, 9, 4);
        Height = 26;

        InnerBox = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.BgInput,
            ForeColor = UiTheme.TextPrimary,
            PlaceholderText = placeholder
        };
        InnerBox.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        InnerBox.LostFocus += (_, _) => { _focused = false; Invalidate(); };

        Controls.Add(InnerBox);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (_cachedPath is null || _cachedW != Width || _cachedH != Height)
        {
            _cachedPath?.Dispose();
            _cachedPath = UiTheme.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 6);
            _cachedW = Width;
            _cachedH = Height;
        }

        using (var bg = new SolidBrush(UiTheme.BgInput))
            g.FillPath(bg, _cachedPath);
        using (var border = new Pen(_focused ? UiTheme.Accent : UiTheme.BorderSubtle, 1f))
            g.DrawPath(border, _cachedPath);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cachedPath?.Dispose();
            _cachedPath = null;
        }
        base.Dispose(disposing);
    }
}

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable()) { }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? UiTheme.TextPrimary : UiTheme.TextMuted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(UiTheme.BorderSubtle);
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => UiTheme.BgSurface;
        public override Color MenuBorder => UiTheme.BorderSubtle;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => UiTheme.BgHover;
        public override Color ImageMarginGradientBegin => UiTheme.BgSurface;
        public override Color ImageMarginGradientMiddle => UiTheme.BgSurface;
        public override Color ImageMarginGradientEnd => UiTheme.BgSurface;
    }
}
