namespace MapleGlass;

internal sealed class HotkeySettingsDialog : Form
{
    private const int ProbeHotkeyId = 9001;

    private readonly Dictionary<string, string> _bindings;
    private readonly Dictionary<string, PillButton> _captureButtons = [];
    private readonly Dictionary<string, Label> _statusLabels = [];
    private readonly Font _keyFont = new("Consolas", 9f, FontStyle.Bold);
    private readonly Font _smallFont = new("Microsoft JhengHei UI", 8.2f);
    private readonly Label _hintLabel;
    private string? _capturingActionId;

    public Dictionary<string, string> ResultBindings => new(_bindings, StringComparer.OrdinalIgnoreCase);

    public HotkeySettingsDialog(
        IReadOnlyDictionary<string, string> currentBindings,
        IReadOnlyDictionary<string, string> activeStatusHints)
    {
        _bindings = HotkeyCatalog.CreateDefaults();
        foreach (HotkeyActionDef action in HotkeyCatalog.Actions)
        {
            if (currentBindings.TryGetValue(action.Id, out string? saved) && !string.IsNullOrWhiteSpace(saved))
                _bindings[action.Id] = saved;
        }

        Text = "全域快捷鍵設定";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        ClientSize = new Size(548, 354);
        BackColor = UiTheme.BgBase;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Microsoft JhengHei UI", 9f);

        var cardFrame = new Panel
        {
            Location = new Point(16, 14),
            Size = new Size(516, 252),
            BackColor = UiTheme.BorderSubtle,
            Padding = new Padding(1)
        };
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgSurface,
            Padding = new Padding(12, 8, 12, 8)
        };
        cardFrame.Controls.Add(card);

        int y = 10;
        foreach (HotkeyActionDef action in HotkeyCatalog.Actions)
        {
            string id = action.Id;

            var lblName = new Label
            {
                Text = action.DisplayName,
                Location = new Point(12, y + 4),
                Size = new Size(146, 22),
                ForeColor = UiTheme.TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft
            };

            var btnCapture = new PillButton
            {
                Text = FormatDisplay(_bindings[id]),
                Location = new Point(164, y + 1),
                Size = new Size(156, 28),
                CornerRadius = 6,
                FillColor = UiTheme.BgInput,
                HoverColor = UiTheme.BgHover,
                BorderColor = UiTheme.BorderSubtle,
                ForeColor = UiTheme.TextPrimary,
                Font = _keyFont
            };
            btnCapture.Click += (_, _) => BeginCapture(id);

            var btnClear = new PillButton
            {
                Text = "停用",
                Location = new Point(326, y + 1),
                Size = new Size(46, 28),
                CornerRadius = 6,
                FillColor = UiTheme.BgControl,
                HoverColor = UiTheme.BgHover,
                BorderColor = UiTheme.BorderSubtle,
                ForeColor = UiTheme.TextSecondary,
                Font = _smallFont
            };
            btnClear.Click += (_, _) => SetBinding(id, "None", "已停用", UiTheme.TextMuted);

            string initialStatus = activeStatusHints.TryGetValue(id, out string? h) ? h : "";
            var lblStatus = new Label
            {
                Text = initialStatus,
                Location = new Point(378, y + 4),
                Size = new Size(130, 22),
                AutoEllipsis = true,
                ForeColor = initialStatus.Contains("備援") ? UiTheme.AccentAmber
                    : initialStatus.Contains("衝突") ? UiTheme.AccentRed
                    : initialStatus.Contains("停用") ? UiTheme.TextMuted
                    : UiTheme.AccentGreen,
                Font = _smallFont,
                TextAlign = ContentAlignment.MiddleLeft
            };

            card.Controls.AddRange([lblName, btnCapture, btnClear, lblStatus]);
            _captureButtons[id] = btnCapture;
            _statusLabels[id] = lblStatus;
            y += 38;
        }

        _hintLabel = new Label
        {
            Text = "點任一按鍵框後直接按下新組合鍵（須含 Ctrl/Alt/Shift 或使用 F1~F12，Esc 取消）。",
            Location = new Point(16, 274),
            Size = new Size(516, 24),
            ForeColor = UiTheme.TextSecondary,
            Font = new Font("Microsoft JhengHei UI", 8.3f)
        };

        var btnReset = new PillButton
        {
            Text = "恢復預設",
            Location = new Point(16, 308),
            Size = new Size(78, 30),
            CornerRadius = 6,
            FillColor = UiTheme.BgControl,
            BorderColor = UiTheme.BorderSubtle
        };
        btnReset.Click += (_, _) => ResetAllToDefaults();

        var btnCancel = new PillButton
        {
            Text = "取消",
            Location = new Point(384, 308),
            Size = new Size(68, 30),
            CornerRadius = 6,
            FillColor = UiTheme.BgControl,
            BorderColor = UiTheme.BorderSubtle
        };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        var btnOk = new PillButton
        {
            Text = "儲存套用",
            Location = new Point(458, 308),
            Size = new Size(74, 30),
            CornerRadius = 6,
            FillColor = UiTheme.Accent,
            HoverColor = Color.FromArgb(75, 145, 250),
            PressColor = Color.FromArgb(45, 110, 220),
            BorderColor = Color.Transparent
        };
        btnOk.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };

        Controls.AddRange([cardFrame, _hintLabel, btnReset, btnCancel, btnOk]);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.ApplyModernWindowFrame(Handle, rounded: true);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        if (_capturingActionId is null)
        {
            if (code == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        string targetId = _capturingActionId;
        if (code == Keys.Escape)
        {
            CancelCapture();
            return true;
        }

        HotkeySpec spec = HotkeySpec.FromKeyData(keyData);
        if (spec.IsEmpty)
            return true; // Swallow bare modifiers or unsafe single letters while capturing.

        string formatted = spec.ToDisplayString();

        // Reject duplicate within our own app first.
        string? duplicateOwner = HotkeyCatalog.Actions
            .FirstOrDefault(a => a.Id != targetId &&
                _bindings.TryGetValue(a.Id, out string? other) &&
                other.Equals(formatted, StringComparison.OrdinalIgnoreCase))
            ?.DisplayName;

        if (duplicateOwner is not null)
        {
            SetHint($"「{formatted}」已指派給「{duplicateOwner}」，請改按其他組合。", UiTheme.AccentAmber);
            return true;
        }

        // Live-probe Windows RegisterHotKey so user gets instant conflict feedback on their actual PC.
        if (!ProbeOsAvailability(spec))
        {
            SetHint($"「{formatted}」已被電腦上其他軟體佔用，請改按其他組合！", UiTheme.AccentRed);
            return true;
        }

        _capturingActionId = null;
        SetBinding(targetId, formatted, "✓ 可用", UiTheme.AccentGreen);
        SetHint($"已設定為 {formatted}（實測可正常註冊）。", UiTheme.AccentGreen);
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _keyFont.Dispose();
            _smallFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private void BeginCapture(string actionId)
    {
        CancelCapture();
        _capturingActionId = actionId;
        PillButton btn = _captureButtons[actionId];
        btn.Text = "請按下新快捷鍵...";
        btn.FillColor = UiTheme.AccentSoft;
        btn.BorderColor = UiTheme.Accent;
        btn.ForeColor = UiTheme.TextPrimary;
        btn.Invalidate();
        SetHint("請直接按下想設定的組合鍵（按 Esc 取消）...", UiTheme.AccentCyan);
    }

    private void CancelCapture()
    {
        if (_capturingActionId is null)
            return;

        string prev = _capturingActionId;
        _capturingActionId = null;
        RefreshButtonVisual(prev);
        SetHint("點任一按鍵框後直接按下新組合鍵（須含 Ctrl/Alt/Shift 或使用 F1~F12，Esc 取消）。", UiTheme.TextSecondary);
    }

    private void SetBinding(string actionId, string binding, string status, Color statusColor)
    {
        if (_capturingActionId == actionId)
            _capturingActionId = null;

        _bindings[actionId] = binding;
        RefreshButtonVisual(actionId);
        _statusLabels[actionId].Text = status;
        _statusLabels[actionId].ForeColor = statusColor;
    }

    private void RefreshButtonVisual(string actionId)
    {
        PillButton btn = _captureButtons[actionId];
        string raw = _bindings[actionId];
        bool disabled = raw.Equals("None", StringComparison.OrdinalIgnoreCase);
        btn.Text = FormatDisplay(raw);
        btn.FillColor = UiTheme.BgInput;
        btn.BorderColor = UiTheme.BorderSubtle;
        btn.ForeColor = disabled ? UiTheme.TextMuted : UiTheme.TextPrimary;
        btn.Invalidate();
    }

    private void ResetAllToDefaults()
    {
        CancelCapture();
        foreach (HotkeyActionDef action in HotkeyCatalog.Actions)
        {
            bool ok = HotkeySpec.TryParse(action.DefaultBinding, out HotkeySpec spec) && ProbeOsAvailability(spec);
            SetBinding(
                action.Id,
                action.DefaultBinding,
                ok ? "✓ 可用" : "將自動備援",
                ok ? UiTheme.AccentGreen : UiTheme.AccentAmber);
        }
        SetHint("已恢復預設快捷鍵（點「儲存套用」生效）。", UiTheme.TextSecondary);
    }

    private bool ProbeOsAvailability(HotkeySpec spec)
    {
        if (spec.IsEmpty)
            return true;

        bool ok = Win32.RegisterHotKey(Handle, ProbeHotkeyId, spec.Modifiers | Win32.MOD_NOREPEAT, (uint)spec.Key);
        if (ok)
            Win32.UnregisterHotKey(Handle, ProbeHotkeyId);
        return ok;
    }

    private void SetHint(string text, Color color)
    {
        _hintLabel.Text = text;
        _hintLabel.ForeColor = color;
    }

    private static string FormatDisplay(string raw) =>
        HotkeySpec.TryParse(raw, out HotkeySpec spec) ? spec.ToDisplayString() : raw;
}
