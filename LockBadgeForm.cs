namespace MapleGlass;

/// <summary>
/// Tiny always-on-top, non-activating clickable control pill shown while the main overlay
/// is click-through locked, so users can always unlock or hide in one click even when an
/// elevated game (UIPI) blocks global hotkeys.
/// </summary>
internal sealed class LockBadgeForm : Form
{
    private readonly PillButton _btnUnlock;
    private readonly PillButton _btnHideToggle;
    private bool _overlayHidden;

    public event EventHandler? UnlockRequested;
    public event EventHandler? HideToggleRequested;

    public LockBadgeForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = UiTheme.BorderSubtle;
        Padding = new Padding(1);
        ClientSize = new Size(116, 28);
        Font = new Font("Microsoft JhengHei UI", 8f, FontStyle.Bold);

        var inner = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgBase,
            Padding = new Padding(4, 3, 4, 3)
        };

        _btnUnlock = new PillButton
        {
            Text = "解鎖",
            Location = new Point(4, 3),
            Size = new Size(52, 20),
            CornerRadius = 5,
            FillColor = UiTheme.AccentCyanSoft,
            HoverColor = Color.FromArgb(24, 72, 88),
            BorderColor = UiTheme.AccentCyan,
            ForeColor = UiTheme.AccentCyan,
            Font = Font
        };
        _btnUnlock.Click += (_, _) => UnlockRequested?.Invoke(this, EventArgs.Empty);

        _btnHideToggle = new PillButton
        {
            Text = "隱藏",
            Location = new Point(60, 3),
            Size = new Size(50, 20),
            CornerRadius = 5,
            FillColor = UiTheme.BgControl,
            HoverColor = UiTheme.BgHover,
            BorderColor = UiTheme.BorderSubtle,
            ForeColor = UiTheme.TextPrimary,
            Font = Font
        };
        _btnHideToggle.Click += (_, _) => HideToggleRequested?.Invoke(this, EventArgs.Empty);

        inner.Controls.Add(_btnUnlock);
        inner.Controls.Add(_btnHideToggle);
        Controls.Add(inner);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.ApplyModernWindowFrame(Handle, rounded: true);
    }

    public void SyncToOverlay(Rectangle overlayBounds, bool overlayHidden, double overlayOpacity)
    {
        _overlayHidden = overlayHidden;
        _btnHideToggle.Text = _overlayHidden ? "顯示" : "隱藏";
        _btnHideToggle.FillColor = _overlayHidden ? UiTheme.AccentSoft : UiTheme.BgControl;
        _btnHideToggle.BorderColor = _overlayHidden ? UiTheme.Accent : UiTheme.BorderSubtle;
        _btnHideToggle.Invalidate();

        // Dock cleanly right above the top-right edge; fall back to inside top-right if near screen top.
        Screen screen = Screen.FromRectangle(overlayBounds);
        int x = Math.Clamp(overlayBounds.Right - Width, screen.WorkingArea.Left, screen.WorkingArea.Right - Width);
        int aboveY = overlayBounds.Top - Height - 4;
        int y = aboveY >= screen.WorkingArea.Top ? aboveY : overlayBounds.Top + 6;
        Location = new Point(x, y);
        Opacity = Math.Clamp(Math.Max(0.75, overlayOpacity), 0.75, 0.96);

        if (!Visible)
            Show();

        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    public void HideBadge()
    {
        if (Visible)
            Hide();
    }
}
