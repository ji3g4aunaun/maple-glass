using System.Drawing.Drawing2D;

namespace MapleGlass;

internal sealed class TimerEditorDialog : Form
{
    private readonly List<SkillTimerConfig> _timers;
    private readonly ListBox _listBox;
    private readonly RoundedInputBox _nameInput;
    private readonly RoundedInputBox _secondsInput;
    private readonly CheckBox _loopCheck;
    private readonly CheckBox _enabledCheck;
    private readonly SlimSlider _volumeSlider;
    private readonly Label _volumeValueLabel;
    private readonly Font _monoFont = new("Consolas", 8.5f);
    private bool _updatingFields;

    public List<SkillTimerConfig> ResultTimers => _timers;
    public int ResultSoundVolume => _volumeSlider.Value;

    public TimerEditorDialog(IEnumerable<SkillTimerConfig> current, int soundVolume)
    {
        _timers = current.Select(t => new SkillTimerConfig
        {
            Name = t.Name,
            DurationSeconds = t.DurationSeconds,
            AutoLoop = t.AutoLoop,
            Enabled = t.Enabled
        }).ToList();

        Text = "技能計時與音效設定";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        TopMost = true;
        DoubleBuffered = true;
        ClientSize = new Size(496, 356);
        BackColor = UiTheme.BgBase;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Microsoft JhengHei UI", 9f);

        // Left: dark framed list of timers
        var listFrame = new Panel
        {
            Location = new Point(16, 16),
            Size = new Size(204, 276),
            BackColor = UiTheme.BorderSubtle,
            Padding = new Padding(1)
        };

        _listBox = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgSurface,
            ForeColor = UiTheme.TextPrimary,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 32,
            IntegralHeight = false
        };
        _listBox.DrawItem += DrawTimerListItem;
        _listBox.SelectedIndexChanged += (_, _) => LoadSelectedToFields();
        listFrame.Controls.Add(_listBox);

        // Right: elevated dark card
        var cardFrame = new Panel
        {
            Location = new Point(232, 16),
            Size = new Size(248, 276),
            BackColor = UiTheme.BorderSubtle,
            Padding = new Padding(1)
        };
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgSurface,
            Padding = new Padding(14)
        };
        cardFrame.Controls.Add(card);

        var lblName = MakeFieldLabel("技能名稱", 14, 12);
        _nameInput = new RoundedInputBox("例如：噴泉、大爆發")
        {
            Location = new Point(14, 32),
            Size = new Size(218, 28)
        };
        _nameInput.InnerBox.TextChanged += (_, _) => SaveFieldsToSelected();

        var lblSec = MakeFieldLabel("倒數秒數 (5 ~ 86400)", 14, 68);
        _secondsInput = new RoundedInputBox("60")
        {
            Location = new Point(14, 88),
            Size = new Size(218, 28)
        };
        _secondsInput.InnerBox.TextChanged += (_, _) => SaveFieldsToSelected();

        // Quick MapleStory duration presets
        var quickRow = new FlowLayoutPanel
        {
            Location = new Point(14, 122),
            Size = new Size(220, 26),
            WrapContents = false,
            BackColor = Color.Transparent
        };
        (string label, int sec)[] presets = [("60s", 60), ("90s", 90), ("180s", 180), ("30m", 1800)];
        foreach ((string label, int sec) in presets)
        {
            var chip = MakePill(label, 50, 22, UiTheme.BgControl, UiTheme.BorderSubtle);
            chip.Font = new Font("Microsoft JhengHei UI", 8f);
            chip.ForeColor = UiTheme.TextSecondary;
            chip.Margin = new Padding(0, 0, 5, 0);
            chip.Click += (_, _) => _secondsInput.InnerBox.Text = sec.ToString();
            quickRow.Controls.Add(chip);
        }

        _loopCheck = new CheckBox
        {
            Text = "到期自動循環",
            Location = new Point(14, 154),
            AutoSize = true,
            ForeColor = UiTheme.TextPrimary,
            FlatStyle = FlatStyle.Standard
        };
        _loopCheck.CheckedChanged += (_, _) => SaveFieldsToSelected();

        _enabledCheck = new CheckBox
        {
            Text = "顯示於計時列",
            Location = new Point(126, 154),
            AutoSize = true,
            ForeColor = UiTheme.TextPrimary,
            FlatStyle = FlatStyle.Standard
        };
        _enabledCheck.CheckedChanged += (_, _) => SaveFieldsToSelected();

        var sep = new Panel
        {
            Location = new Point(14, 188),
            Size = new Size(218, 1),
            BackColor = UiTheme.BorderSubtle
        };

        int initVol = AppSettings.ClampVolume(soundVolume);
        var lblVol = MakeFieldLabel("提示音音量", 14, 200);
        _volumeValueLabel = new Label
        {
            Text = $"{initVol}%",
            Location = new Point(176, 200),
            Size = new Size(56, 18),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = UiTheme.TextPrimary,
            Font = new Font("Consolas", 9f, FontStyle.Bold)
        };

        _volumeSlider = new SlimSlider
        {
            Location = new Point(10, 226),
            Size = new Size(162, 26),
            Minimum = 0,
            Maximum = 100,
            Value = initVol,
            FillColor = UiTheme.AccentGreen
        };
        _volumeSlider.ValueChanged += (_, _) => _volumeValueLabel.Text = $"{_volumeSlider.Value}%";
        _volumeSlider.ValueCommitted += (_, _) =>
        {
            if (_volumeSlider.Value > 0)
                ChimePlayer.PlayAsync(_volumeSlider.Value);
        };

        var btnTestSound = MakePill("試聽", 52, 26, UiTheme.BgControl, UiTheme.BorderSubtle);
        btnTestSound.Location = new Point(180, 226);
        btnTestSound.Click += (_, _) => ChimePlayer.PlayAsync(_volumeSlider.Value);

        card.Controls.AddRange([
            lblName, _nameInput, lblSec, _secondsInput, quickRow,
            _loopCheck, _enabledCheck, sep, lblVol, _volumeValueLabel, _volumeSlider, btnTestSound
        ]);

        // Bottom actions
        var btnAdd = MakePill("+ 新增", 68, 30, UiTheme.BgControl, UiTheme.BorderSubtle);
        btnAdd.Location = new Point(16, 308);
        btnAdd.Click += (_, _) =>
        {
            _timers.Add(new SkillTimerConfig { Name = "新技能", DurationSeconds = 60, AutoLoop = true, Enabled = true });
            RefreshList(_timers.Count - 1);
            _nameInput.InnerBox.Focus();
            _nameInput.InnerBox.SelectAll();
        };

        var btnDel = MakePill("刪除", 58, 30, UiTheme.BgControl, UiTheme.BorderSubtle);
        btnDel.Location = new Point(90, 308);
        btnDel.HoverColor = UiTheme.AccentRedSoft;
        btnDel.Click += (_, _) =>
        {
            int idx = _listBox.SelectedIndex;
            if (idx >= 0 && idx < _timers.Count)
            {
                _timers.RemoveAt(idx);
                RefreshList(Math.Min(idx, _timers.Count - 1));
            }
        };

        var btnPreset = MakePill("預設", 58, 30, UiTheme.BgControl, UiTheme.BorderSubtle);
        btnPreset.Location = new Point(154, 308);
        btnPreset.Click += (_, _) =>
        {
            _timers.Clear();
            _timers.AddRange(AppSettings.CreateDefaultTimers());
            RefreshList(0);
        };

        var btnCancel = MakePill("取消", 68, 30, UiTheme.BgControl, UiTheme.BorderSubtle);
        btnCancel.Location = new Point(336, 308);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        var btnOk = MakePill("儲存", 70, 30, UiTheme.Accent, Color.Transparent);
        btnOk.HoverColor = Color.FromArgb(75, 145, 250);
        btnOk.PressColor = Color.FromArgb(45, 110, 220);
        btnOk.Location = new Point(410, 308);
        btnOk.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };

        Controls.AddRange([listFrame, cardFrame, btnAdd, btnDel, btnPreset, btnCancel, btnOk]);
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        };

        RefreshList(_timers.Count > 0 ? 0 : -1);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.ApplyModernWindowFrame(Handle, rounded: true);
    }

    private void DrawTimerListItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _timers.Count)
            return;

        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        SkillTimerConfig t = _timers[e.Index];

        using (var bg = new SolidBrush(selected ? UiTheme.AccentSoft : UiTheme.BgSurface))
            g.FillRectangle(bg, e.Bounds);

        if (selected)
        {
            using var bar = new SolidBrush(UiTheme.Accent);
            g.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4, 3, e.Bounds.Height - 8);
        }

        Color nameColor = t.Enabled ? UiTheme.TextPrimary : UiTheme.TextMuted;
        Color metaColor = selected ? UiTheme.TextPrimary : UiTheme.TextSecondary;
        string meta = $"{t.DurationSeconds}s {(t.AutoLoop ? "↻" : "1x")}";

        var nameRect = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 74, e.Bounds.Height);
        var metaRect = new Rectangle(e.Bounds.Right - 66, e.Bounds.Y, 58, e.Bounds.Height);

        TextRenderer.DrawText(g, t.Name, Font, nameRect, nameColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, meta, _monoFont, metaRect, metaColor,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _monoFont.Dispose();
        base.Dispose(disposing);
    }

    private static Label MakeFieldLabel(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = UiTheme.TextSecondary,
        Font = new Font("Microsoft JhengHei UI", 8.5f)
    };

    private static PillButton MakePill(string text, int w, int h, Color fill, Color border) => new()
    {
        Text = text,
        Size = new Size(w, h),
        FillColor = fill,
        BorderColor = border,
        CornerRadius = 6,
        Font = new Font("Microsoft JhengHei UI", 8.5f)
    };

    private void RefreshList(int selectIndex)
    {
        _updatingFields = true;
        _listBox.Items.Clear();
        foreach (SkillTimerConfig t in _timers)
            _listBox.Items.Add(t.Name);

        if (selectIndex >= 0 && selectIndex < _listBox.Items.Count)
            _listBox.SelectedIndex = selectIndex;
        _updatingFields = false;
        LoadSelectedToFields();
    }

    private void LoadSelectedToFields()
    {
        int idx = _listBox.SelectedIndex;
        bool has = idx >= 0 && idx < _timers.Count;
        _nameInput.Enabled = has;
        _secondsInput.Enabled = has;
        _loopCheck.Enabled = has;
        _enabledCheck.Enabled = has;
        if (!has)
            return;

        _updatingFields = true;
        SkillTimerConfig t = _timers[idx];
        _nameInput.InnerBox.Text = t.Name;
        _secondsInput.InnerBox.Text = t.DurationSeconds.ToString();
        _loopCheck.Checked = t.AutoLoop;
        _enabledCheck.Checked = t.Enabled;
        _updatingFields = false;
    }

    private void SaveFieldsToSelected()
    {
        if (_updatingFields)
            return;

        int idx = _listBox.SelectedIndex;
        if (idx < 0 || idx >= _timers.Count)
            return;

        SkillTimerConfig t = _timers[idx];
        t.Name = string.IsNullOrWhiteSpace(_nameInput.InnerBox.Text) ? "技能" : _nameInput.InnerBox.Text.Trim();
        if (int.TryParse(_secondsInput.InnerBox.Text.Trim(), out int sec))
            t.DurationSeconds = Math.Clamp(sec, 5, 86400);
        t.AutoLoop = _loopCheck.Checked;
        t.Enabled = _enabledCheck.Checked;

        _listBox.Invalidate();
    }
}
