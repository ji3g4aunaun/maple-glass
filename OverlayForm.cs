using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MapleGlass;

internal sealed class OverlayForm : Form
{
    private const int BorderThickness = 3;
    private const int ResizeGrabMargin = 7;

    private const int HotkeyToggleLock = 101;
    private const int HotkeyToggleHide = 102;
    private const int HotkeyToggleMini = 103;
    private const int HotkeyOpacityDown = 104;
    private const int HotkeyOpacityUp = 105;
    private const int HotkeyToggleTimers = 106;

    private readonly AppSettings _settings;
    private readonly SkillTimerEngine _timerEngine;

    private readonly Panel _headerContainer;
    private readonly Panel _titleRow;
    private readonly Panel _navRow;
    private readonly Panel _timerBar;
    private readonly FlowLayoutPanel _timerPillsPanel;
    private readonly WebView2 _webView;
    private readonly RoundedInputBox _urlInput;
    private readonly SlimSlider _opacitySlider;
    private readonly Label _opacityLabel;
    private readonly Label _titleLabel;
    private readonly PillButton _btnLock;
    private readonly PillButton _btnMini;
    private readonly PillButton _btnTimers;
    private readonly PillButton _btnHide;
    private readonly PillButton _btnStar;
    private readonly PillButton _btnBookmarks;
    private readonly PillButton _btnToggleAllTimers;
    private readonly PillButton _btnSound;
    private readonly SlimSlider _volumeSlider;

    private readonly NotifyIcon _trayIcon;
    private readonly ToolTip _toolTip;
    private readonly System.Windows.Forms.Timer _tickTimer;
    private readonly LockBadgeForm _lockBadge;
    private readonly bool _isElevated = Win32.IsRunningAsAdministrator();
    private readonly List<PillButton> _pillButtons = [];
    private int[] _lastPillSeconds = [];
    private byte[] _lastPillStates = [];
    private bool? _lastAllRunning;
    private OpenedEbook? _currentEbook;

    private bool _clickThrough;
    private bool _isHidden;
    private bool _shownLockTip;
    private bool _inWebFullscreen;
    private bool _miniBeforeFullscreen;
    private bool _inModalDialog;
    private bool _flashPhase;
    private int _topmostElapsedMs;
    private long _lastTickStamp = Stopwatch.GetTimestamp();
    private Color _currentBorderColor = UiTheme.BorderFrame;
    private readonly Dictionary<int, string> _activeHotkeys = new();
    private readonly Dictionary<string, string> _hotkeyStatusHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _failedHotkeys = [];

    public OverlayForm()
    {
        _settings = AppSettings.Load();
        _timerEngine = new SkillTimerEngine(_settings.Timers);

        Text = "MapleGlass";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        MinimumSize = new Size(500, 220);
        Padding = new Padding(BorderThickness);
        BackColor = _currentBorderColor;
        ForeColor = UiTheme.TextPrimary;
        Font = UiTheme.FontUi;
        KeyPreview = true;
        Icon = CreateAppIcon();

        RestoreWindowBounds();
        Opacity = _settings.Opacity;

        _toolTip = new ToolTip { InitialDelay = 250, AutoPopDelay = 5000 };

        // --- Header Container (2 crisp flat rows + 1px hairlines; hidden in Mini Mode) ---
        _headerContainer = new Panel
        {
            Dock = DockStyle.Top,
            Height = 70,
            BackColor = UiTheme.BgBase
        };

        // Row 1: Minimalist drag titlebar + Opacity slider + Mode pills + Window controls
        _titleRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = 34,
            BackColor = UiTheme.BgBase,
            Padding = new Padding(10, 4, 6, 4),
            AllowDrop = true
        };
        _titleRow.MouseDown += HandleDragMouseDown;
        _titleRow.DoubleClick += (_, _) => ToggleMiniMode();
        _titleRow.DragEnter += HandleFileDragEnter;
        _titleRow.DragDrop += HandleFileDragDrop;

        _titleLabel = new Label
        {
            Text = _isElevated ? "MapleGlass · 管理員" : "MapleGlass",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = UiTheme.TextSecondary,
            Font = UiTheme.FontUiBold,
            Cursor = Cursors.SizeAll,
            AutoEllipsis = true
        };
        _titleLabel.MouseDown += HandleDragMouseDown;
        _titleLabel.DoubleClick += (_, _) => ToggleMiniMode();

        var rightControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        var lblOpacityIcon = new Label
        {
            Text = "◐",
            Width = 18,
            Height = 25,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = UiTheme.TextMuted,
            Margin = new Padding(0, 0, 0, 0)
        };
        _toolTip.SetToolTip(lblOpacityIcon, "視窗透明度");

        _opacitySlider = new SlimSlider
        {
            Minimum = 15,
            Maximum = 100,
            Value = (int)Math.Round(_settings.Opacity * 100),
            Size = new Size(64, 25),
            Margin = new Padding(0, 0, 0, 0),
            FillColor = UiTheme.Accent
        };
        _opacitySlider.ValueChanged += (_, _) => ApplyOpacity(_opacitySlider.Value / 100.0);
        _toolTip.SetToolTip(_opacitySlider, "調整視窗透明度（滾輪可微調 / Ctrl+Shift+[ ]）");

        _opacityLabel = new Label
        {
            Text = $"{_opacitySlider.Value}%",
            Width = 34,
            Height = 25,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = UiTheme.TextSecondary,
            Font = UiTheme.FontMono,
            Margin = new Padding(0, 0, 2, 0)
        };

        _btnLock = MakeToolbarPill("穿透", 46, "切換滑鼠穿透鎖定 (Ctrl+Alt+L)");
        _btnLock.Click += (_, _) => ToggleClickThrough();

        _btnMini = MakeToolbarPill("純畫面", 52, "隱藏工具列，只留影片與計時列 (Ctrl+Shift+M)");
        _btnMini.Click += (_, _) => ToggleMiniMode();

        _btnTimers = MakeToolbarPill("計時", 44, "顯示 / 隱藏底部技能倒數列");
        _btnTimers.Click += (_, _) => ToggleTimerBar();

        var btnHotkeys = MakeGhostPill("⌨", 26, "自訂全域快捷鍵（含即時衝突偵測）");
        btnHotkeys.Click += (_, _) => OpenHotkeySettings();

        _btnHide = MakeGhostPill("─", 26, "隱藏至系統匣 (Ctrl+Shift+H)");
        _btnHide.Click += (_, _) => ToggleHidden();

        var btnClose = MakeGhostPill("✕", 26, "關閉程式");
        btnClose.HoverColor = UiTheme.AccentRed;
        btnClose.PressColor = Color.FromArgb(200, 45, 45);
        btnClose.Margin = Padding.Empty;
        btnClose.Click += (_, _) => Close();

        rightControls.Controls.AddRange([
            lblOpacityIcon, _opacitySlider, _opacityLabel,
            UiTheme.MakeHairlineVertical(15),
            _btnLock, _btnMini, _btnTimers, btnHotkeys,
            UiTheme.MakeHairlineVertical(15),
            _btnHide, btnClose
        ]);

        _titleRow.Controls.Add(_titleLabel);
        _titleRow.Controls.Add(rightControls);

        // Row 2: Clean navigation + subtle colored-dot site shortcuts + rounded URL input
        _navRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = 34,
            BackColor = UiTheme.BgSurface,
            Padding = new Padding(6, 4, 8, 4),
            AllowDrop = true
        };
        _navRow.DragEnter += HandleFileDragEnter;
        _navRow.DragDrop += HandleFileDragDrop;

        var leftNav = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        var btnBack = MakeGhostPill("‹", 24, "上一頁");
        btnBack.Font = UiTheme.FontNavArrow;
        btnBack.Click += (_, _) => { if (_webView?.CoreWebView2?.CanGoBack == true) _webView.CoreWebView2.GoBack(); };

        var btnReload = MakeGhostPill("↻", 24, "重新整理");
        btnReload.Click += (_, _) => _webView?.CoreWebView2?.Reload();

        var btnYt = MakeSitePill("YT", 42, UiTheme.DotYouTube, "開啟 YouTube");
        btnYt.Click += (_, _) => NavigateTo("https://www.youtube.com");

        var btnAni = MakeSitePill("動畫瘋", 62, UiTheme.DotBahamut, "開啟巴哈姆特動畫瘋");
        btnAni.Click += (_, _) => NavigateTo("https://ani.gamer.com.tw");

        var btnNf = MakeSitePill("Netflix", 62, UiTheme.DotNetflix, "開啟 Netflix");
        btnNf.Click += (_, _) => NavigateTo("https://www.netflix.com");

        var btnBook = MakeSitePill("書庫", 52, UiTheme.DotEbook, "開啟本機電子書或線上書櫃（博客來 / 誠品）");
        btnBook.Click += (_, _) => ShowBookMenu(btnBook);

        leftNav.Controls.AddRange([
            btnBack, btnReload, UiTheme.MakeHairlineVertical(14), btnYt, btnAni, btnNf, btnBook
        ]);

        _urlInput = new RoundedInputBox("貼上網址、拖放影片或電子書 (EPUB/PDF/TXT)，或搜 YouTube...")
        {
            Dock = DockStyle.Fill
        };
        _urlInput.InnerBox.Text = _settings.LastUrl;
        _urlInput.InnerBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                NavigateTo(_urlInput.InnerBox.Text);
            }
        };
        _urlInput.InnerBox.Click += (_, _) => _urlInput.InnerBox.SelectAll();

        var urlWrap = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(6, 0, 4, 0),
            BackColor = Color.Transparent
        };
        urlWrap.Controls.Add(_urlInput);

        var rightNav = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        _btnStar = MakeGhostPill("☆", 26, "左鍵一鍵加入／移除書籤，右鍵自訂名稱加入");
        _btnStar.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                PromptCustomBookmark();
            else if (e.Button == MouseButtons.Left)
                ToggleCurrentPageBookmark();
        };

        _btnBookmarks = MakeToolbarPill("書籤", 42, "開啟我的書籤清單");
        _btnBookmarks.Margin = Padding.Empty;
        _btnBookmarks.Click += (_, _) => ShowBookmarksMenu(_btnBookmarks);

        rightNav.Controls.AddRange([_btnStar, _btnBookmarks]);

        _navRow.Controls.Add(urlWrap);
        _navRow.Controls.Add(rightNav);
        _navRow.Controls.Add(leftNav);

        _headerContainer.Controls.Add(UiTheme.MakeHairlineHorizontal());
        _headerContainer.Controls.Add(_navRow);
        _headerContainer.Controls.Add(UiTheme.MakeHairlineHorizontal());
        _headerContainer.Controls.Add(_titleRow);

        // --- Bottom Skill Timer HUD Strip ---
        _timerBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 35,
            BackColor = UiTheme.BgBase,
            Padding = new Padding(6, 5, 6, 4)
        };
        _timerBar.MouseDown += HandleDragMouseDown;

        var timerTopLine = new Panel
        {
            Dock = DockStyle.Top,
            Height = 1,
            BackColor = UiTheme.BorderSubtle
        };

        var timerInner = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgBase,
            Padding = new Padding(6, 4, 6, 4)
        };
        timerInner.MouseDown += HandleDragMouseDown;

        var timerCtrlLeft = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.Transparent
        };

        _btnToggleAllTimers = MakeToolbarPill("▶", 28, "全部技能計時 開始 / 暫停 (Ctrl+Shift+T)");
        _btnToggleAllTimers.Click += (_, _) => ToggleAllTimers();

        _btnSound = MakeGhostPill("🔊", 26, "切換提示音靜音");
        _btnSound.Click += (_, _) =>
        {
            if (_settings.SoundEnabled && _settings.SoundVolume > 0)
            {
                _settings.SoundEnabled = false;
            }
            else
            {
                _settings.SoundEnabled = true;
                if (_settings.SoundVolume <= 0)
                    _settings.SoundVolume = 50;
            }
            SyncSoundControls();
            _settings.Save();
        };

        _volumeSlider = new SlimSlider
        {
            Minimum = 0,
            Maximum = 100,
            Value = _settings.SoundVolume,
            Size = new Size(56, 25),
            Margin = new Padding(0, 0, 3, 0),
            FillColor = UiTheme.AccentGreen
        };
        _volumeSlider.ValueChanged += (_, _) =>
        {
            _settings.SoundVolume = _volumeSlider.Value;
            _settings.SoundEnabled = _volumeSlider.Value > 0;
            SyncSoundControls();
        };
        _volumeSlider.ValueCommitted += (_, _) => CommitVolumeChange();

        var btnEditTimers = MakeGhostPill("⚙", 26, "設定技能計時器與提示音量");
        btnEditTimers.Click += (_, _) => OpenTimerEditor();

        timerCtrlLeft.Controls.AddRange([
            _btnToggleAllTimers, _btnSound, _volumeSlider, btnEditTimers, UiTheme.MakeHairlineVertical(15)
        ]);

        _timerPillsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            AutoScroll = false,
            BackColor = Color.Transparent,
            Padding = new Padding(2, 0, 0, 0)
        };
        _timerPillsPanel.MouseDown += HandleDragMouseDown;

        timerInner.Controls.Add(_timerPillsPanel);
        timerInner.Controls.Add(timerCtrlLeft);

        _timerBar.Padding = Padding.Empty;
        _timerBar.Controls.Add(timerInner);
        _timerBar.Controls.Add(timerTopLine);

        // --- Center WebView2 ---
        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = UiTheme.BgBase
        };

        Controls.Add(_webView);
        Controls.Add(_timerBar);
        Controls.Add(_headerContainer);

        // --- System Tray Icon ---
        _trayIcon = new NotifyIcon
        {
            Icon = Icon,
            Visible = true,
            Text = "MapleGlass (雙擊顯示/解鎖)"
        };
        _trayIcon.DoubleClick += (_, _) => RestoreAndUnlock();
        _trayIcon.ContextMenuStrip = BuildTrayMenu();

        _tickTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _tickTimer.Tick += OnTimerTick;
        UpdateTimerCadence();

        _lockBadge = new LockBadgeForm();
        _lockBadge.UnlockRequested += (_, _) =>
        {
            if (_clickThrough)
                ToggleClickThrough();
            if (_isHidden)
                ToggleHidden();
        };
        _lockBadge.HideToggleRequested += (_, _) => ToggleHidden();

        SyncSoundControls();
        SyncBookmarkStar();
        RebuildTimerPills();
        ApplyUiVisibility();

        Load += async (_, _) => await InitializeWebViewAsync();
        FormClosing += OnOverlayClosing;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.ApplyModernWindowFrame(Handle, rounded: true);
        Win32.ChangeWindowMessageFilterEx(Handle, Program.WakeMessage, Win32.MSGFLT_ALLOW, IntPtr.Zero);
        RegisterGlobalHotkeys();
        Win32.SetOverlayStyle(Handle, _clickThrough, _settings.Opacity);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Win32.SetOverlayStyle(Handle, _clickThrough, _settings.Opacity);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == (int)Program.WakeMessage)
        {
            RestoreAndUnlock();
            return;
        }

        if (m.Msg == Win32.WM_HOTKEY)
        {
            HandleGlobalHotkey(m.WParam.ToInt32());
            return;
        }

        if (m.Msg == Win32.WM_NCHITTEST && !_clickThrough)
        {
            Point pt = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
            int hit = HitTestResizeBorder(pt);
            if (hit != 0)
            {
                m.Result = (IntPtr)hit;
                return;
            }
        }

        base.WndProc(ref m);
    }

    private int HitTestResizeBorder(Point pt)
    {
        bool left = pt.X <= ResizeGrabMargin;
        bool right = pt.X >= ClientSize.Width - ResizeGrabMargin;
        bool top = pt.Y <= ResizeGrabMargin;
        bool bottom = pt.Y >= ClientSize.Height - ResizeGrabMargin;

        if (top && left) return Win32.HTTOPLEFT;
        if (top && right) return Win32.HTTOPRIGHT;
        if (bottom && left) return Win32.HTBOTTOMLEFT;
        if (bottom && right) return Win32.HTBOTTOMRIGHT;
        if (left) return Win32.HTLEFT;
        if (right) return Win32.HTRIGHT;
        if (top) return Win32.HTTOP;
        if (bottom) return Win32.HTBOTTOM;
        return 0;
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.WebView2UserDataDir);
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments =
                    "--enable-encrypted-media --enable-widevine --autoplay-policy=no-user-gesture-required " +
                    "--disable-background-networking --disable-sync --no-first-run --disable-default-apps " +
                    "--disable-extensions --disable-features=msEdgeSidebarV2,msHubApps,EdgeCollections,ShoppingList"
            };
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: AppSettings.WebView2UserDataDir,
                options: options);

            await _webView.EnsureCoreWebView2Async(env);

            CoreWebView2 core = _webView.CoreWebView2;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.IsSwipeNavigationEnabled = false;

            // Serve local EPUB / TXT / MD chapters on demand from memory/ZIP with zero disk cache writes.
            core.AddWebResourceRequestedFilter($"https://{EbookReader.VirtualHostName}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                OpenedEbook? book = _currentEbook;
                if (book is null || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out Uri? uri))
                    return;

                if (book.TryReadResource(uri.AbsolutePath, out byte[] data, out string mime))
                {
                    var ms = new MemoryStream(data, writable: false);
                    e.Response = core.Environment.CreateWebResourceResponse(ms, 200, "OK", $"Content-Type: {mime}");
                }
                else
                {
                    e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                }
            };

            core.SourceChanged += (_, _) =>
            {
                string url = core.Source;
                if (!string.IsNullOrWhiteSpace(url) &&
                    !url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) &&
                    !url.StartsWith($"https://{EbookReader.VirtualHostName}/", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_urlInput.InnerBox.Focused)
                        _urlInput.InnerBox.Text = url;
                    _settings.LastUrl = url;
                }
                SyncBookmarkStar();
            };

            core.NewWindowRequested += (_, e) =>
            {
                if (!AppSettings.IsOAuthPopupUri(e.Uri))
                {
                    e.Handled = true;
                    core.Navigate(e.Uri);
                }
            };

            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (!_settings.KeepFullscreenInWindow)
                    return;

                bool nowFull = core.ContainsFullScreenElement;
                if (nowFull && !_inWebFullscreen)
                {
                    _inWebFullscreen = true;
                    _miniBeforeFullscreen = _settings.MiniMode;
                    _settings.MiniMode = true;
                    ApplyUiVisibility();
                }
                else if (!nowFull && _inWebFullscreen)
                {
                    _inWebFullscreen = false;
                    _settings.MiniMode = _miniBeforeFullscreen;
                    ApplyUiVisibility();
                }
            };

            NavigateTo(_settings.LastUrl);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"WebView2 初始化失敗，請確認系統已安裝 Microsoft Edge WebView2 Runtime。\n\n詳細錯誤：{ex.Message}",
                "MapleGlass",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void NavigateTo(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return;

        string trimmed = rawInput.Trim().Trim('"');
        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
        {
            if (EbookReader.IsAcsmFile(trimmed))
            {
                ShowAcsmHelp(trimmed);
                return;
            }
            if (EbookReader.IsEbookFile(trimmed))
            {
                OpenEbookFile(trimmed);
                return;
            }
        }

        string? normalized = AppSettings.NormalizeUrl(rawInput);
        if (normalized is null)
            return;

        _urlInput.InnerBox.Text = normalized;
        _settings.LastUrl = normalized;
        if (_webView.CoreWebView2 is not null)
            _webView.CoreWebView2.Navigate(normalized);
        SyncBookmarkStar();
    }

    private string? GetCurrentWebUrl()
    {
        string? src = _webView.CoreWebView2?.Source;
        if (AppSettings.IsBookmarkableUrl(src))
            return src;

        string? normalized = AppSettings.NormalizeUrl(_urlInput.InnerBox.Text);
        return AppSettings.IsBookmarkableUrl(normalized) ? normalized : null;
    }

    private string GetCurrentPageTitle(string url)
    {
        string? docTitle = _webView.CoreWebView2?.DocumentTitle;
        return string.IsNullOrWhiteSpace(docTitle) ? AppSettings.DeriveTitleFromUrl(url) : docTitle.Trim();
    }

    private void SyncBookmarkStar()
    {
        string? url = GetCurrentWebUrl();
        bool saved = _settings.IsBookmarked(url);
        _btnStar.Text = saved ? "★" : "☆";
        _btnStar.ForeColor = saved ? UiTheme.AccentAmber : UiTheme.TextSecondary;
        _btnStar.Invalidate();
        _toolTip.SetToolTip(_btnStar, saved
            ? "已加入書籤（左鍵移除／右鍵編輯名稱）"
            : "加入書籤（左鍵一鍵收藏／右鍵自訂名稱）");
    }

    private void ToggleCurrentPageBookmark()
    {
        string? url = GetCurrentWebUrl();
        if (url is null)
            return;

        _settings.ToggleBookmark(GetCurrentPageTitle(url), url);
        _settings.Save();
        SyncBookmarkStar();
    }

    private void ShowBookmarksMenu(Control anchor)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = UiTheme.MenuRenderer,
            BackColor = UiTheme.BgSurface,
            ForeColor = UiTheme.TextPrimary,
            ShowImageMargin = false,
            Font = UiTheme.FontDialog
        };
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);

        string? curUrl = GetCurrentWebUrl();
        string addLabel = curUrl is not null && _settings.IsBookmarked(curUrl)
            ? "★ 編輯目前頁面書籤..."
            : "☆ 自訂名稱加入書籤...";
        menu.Items.Add(addLabel, null, (_, _) => PromptCustomBookmark());
        menu.Items.Add(new ToolStripSeparator());

        if (_settings.Bookmarks.Count == 0)
        {
            menu.Items.Add(new ToolStripMenuItem("尚未加入任何書籤（點網址列旁 ☆ 即可收藏）") { Enabled = false });
        }
        else
        {
            foreach (BookmarkEntry bm in _settings.Bookmarks.ToList())
            {
                string url = bm.Url;
                string title = bm.Title.Length > 32 ? bm.Title[..32] + "…" : bm.Title;
                menu.Items.Add($"★  {title}", null, (_, _) => NavigateTo(url));
            }

            menu.Items.Add(new ToolStripSeparator());
            var removeSub = new ToolStripMenuItem("移除書籤");
            if (removeSub.DropDown is ToolStripDropDownMenu subDrop)
                subDrop.ShowImageMargin = false;
            foreach (BookmarkEntry bm in _settings.Bookmarks.ToList())
            {
                string url = bm.Url;
                string title = bm.Title.Length > 28 ? bm.Title[..28] + "…" : bm.Title;
                removeSub.DropDownItems.Add($"✕  {title}", null, (_, _) =>
                {
                    _settings.RemoveBookmark(url);
                    _settings.Save();
                    SyncBookmarkStar();
                });
            }
            menu.Items.Add(removeSub);
        }

        menu.Show(anchor, new Point(anchor.Width - menu.PreferredSize.Width, anchor.Height + 2));
    }

    private void PromptCustomBookmark()
    {
        bool wasLocked = _clickThrough;
        if (wasLocked)
            ToggleClickThrough();

        string defaultUrl = GetCurrentWebUrl() ?? _settings.LastUrl;
        string defaultTitle = _settings.Bookmarks
            .FirstOrDefault(b => string.Equals(b.Url.TrimEnd('/'), defaultUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            ?.Title ?? GetCurrentPageTitle(defaultUrl);

        _inModalDialog = true;
        try
        {
            using var dlg = new BookmarkDialog(defaultTitle, defaultUrl);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                string? normalized = AppSettings.NormalizeUrl(dlg.BookmarkUrl);
                if (normalized is not null && AppSettings.IsBookmarkableUrl(normalized))
                {
                    _settings.UpsertBookmark(dlg.BookmarkTitle, normalized);
                    _settings.Save();
                    SyncBookmarkStar();
                }
            }
        }
        finally
        {
            _inModalDialog = false;
        }

        if (wasLocked)
            ToggleClickThrough();
    }

    private void ShowBookMenu(Control anchor)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = UiTheme.MenuRenderer,
            BackColor = UiTheme.BgSurface,
            ForeColor = UiTheme.TextPrimary,
            ShowImageMargin = false,
            Font = UiTheme.FontDialog
        };
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Items.Add("📂  開啟本機電子書 (EPUB / PDF / TXT / MD)...", null, (_, _) => PromptOpenEbookFile());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("🌐  博客來電子書櫃 (viewer.books.com.tw)", null, (_, _) => NavigateTo("https://viewer.books.com.tw/"));
        menu.Items.Add("🌐  誠品線上・我的電子書櫃 (eslite.com)", null, (_, _) => NavigateTo("https://www.eslite.com/"));

        if (_settings.RecentBooks.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            foreach (RecentBookEntry book in _settings.RecentBooks.ToList())
            {
                string path = book.FilePath;
                string label = string.IsNullOrWhiteSpace(book.Title) ? Path.GetFileName(path) : book.Title;
                menu.Items.Add($"📖  {label}", null, (_, _) => OpenEbookFile(path));
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("清除最近閱讀紀錄", null, (_, _) =>
            {
                _settings.RecentBooks.Clear();
                _settings.Save();
            });
        }

        menu.Show(anchor, new Point(0, anchor.Height + 2));
    }

    private void ShowAcsmHelp(string acsmPath)
    {
        DialogResult result = MessageBox.Show(
            "「.acsm」是 Adobe 數位版權下載憑證（不是電子書本體），無法直接在此開啟。\n\n" +
            "建議方式：\n" +
            "• 博客來 / 誠品 / Google Play 圖書等平台：點上方「書庫」直接開啟官方網頁閱讀器登入即可懸浮閱讀。\n" +
            "• 若要兌換下載本機檔：請以系統預設的 Adobe Digital Editions 開啟此 .acsm 檔。\n\n" +
            "要現在用系統預設程式開啟這個 .acsm 檔嗎？",
            "MapleGlass - ACSM 憑證提示",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (result == DialogResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = acsmPath, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"無法呼叫系統預設程式開啟（請確認已安裝 Adobe Digital Editions）：\n{ex.Message}",
                    "MapleGlass", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    private void PromptOpenEbookFile()
    {
        bool wasLocked = _clickThrough;
        if (wasLocked)
            ToggleClickThrough();

        _inModalDialog = true;
        try
        {
            using var dlg = new OpenFileDialog
            {
                Title = "選擇電子書檔案",
                Filter = "電子書檔案 (*.epub;*.pdf;*.txt;*.md)|*.epub;*.pdf;*.txt;*.md|所有檔案 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                OpenEbookFile(dlg.FileName);
        }
        finally
        {
            _inModalDialog = false;
        }

        if (wasLocked)
            ToggleClickThrough();
    }

    private void OpenEbookFile(string filePath)
    {
        if (_webView.CoreWebView2 is null)
            return;

        try
        {
            OpenedEbook book = EbookReader.OpenBook(filePath);
            _settings.RecordRecentBook(book.Title, filePath);
            _settings.LastUrl = Path.GetFullPath(filePath);
            _settings.Save();
            _urlInput.InnerBox.Text = filePath;

            if (book.Format == "pdf")
            {
                _currentEbook = null;
                _webView.CoreWebView2.Navigate(new Uri(Path.GetFullPath(filePath)).AbsoluteUri);
            }
            else
            {
                _currentEbook = book;
                // Cache-bust query ensures WebView2 reloads cleanly when switching between two books.
                _webView.CoreWebView2.Navigate($"https://{EbookReader.VirtualHostName}/{book.EntryRelativePath}?b={book.BookId}");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"無法開啟電子書：{ex.Message}",
                "電子書閱讀器",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void RegisterGlobalHotkeys()
    {
        UnregisterGlobalHotkeys();
        _failedHotkeys.Clear();
        _activeHotkeys.Clear();
        _hotkeyStatusHints.Clear();

        var usedCombos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (HotkeyActionDef action in HotkeyCatalog.Actions)
        {
            string configured = _settings.Hotkeys.TryGetValue(action.Id, out string? saved)
                ? saved
                : action.DefaultBinding;

            if (HotkeySpec.TryParse(configured, out HotkeySpec primary) && primary.IsEmpty)
            {
                _activeHotkeys[action.Win32Id] = "已停用";
                _hotkeyStatusHints[action.Id] = "已停用";
                continue;
            }

            // Build candidate list: user's chosen binding first, then curated fallbacks.
            var candidates = new List<(HotkeySpec Spec, bool IsFallback)>();
            if (!primary.IsEmpty)
                candidates.Add((primary, false));

            foreach (string fb in action.FallbackBindings)
            {
                if (HotkeySpec.TryParse(fb, out HotkeySpec fbSpec) && !fbSpec.IsEmpty)
                    candidates.Add((fbSpec, true));
            }

            bool bound = false;
            foreach (var (spec, isFallback) in candidates)
            {
                string display = spec.ToDisplayString();
                if (!usedCombos.Add(display))
                    continue;

                if (Win32.RegisterHotKey(Handle, action.Win32Id, spec.Modifiers | Win32.MOD_NOREPEAT, (uint)spec.Key))
                {
                    _activeHotkeys[action.Win32Id] = display;
                    _hotkeyStatusHints[action.Id] = isFallback ? $"備援:{display}" : "✓ 已啟用";
                    bound = true;
                    break;
                }

                usedCombos.Remove(display);
            }

            if (!bound)
            {
                _activeHotkeys[action.Win32Id] = "衝突";
                _hotkeyStatusHints[action.Id] = "衝突/未註冊";
                _failedHotkeys.Add(action.DisplayName);
            }
        }

        RefreshHotkeyLabels();

        if (_failedHotkeys.Count > 0)
        {
            _trayIcon.ShowBalloonTip(
                3500,
                "部分快捷鍵被其他程式佔用",
                $"無法註冊：{string.Join("、", _failedHotkeys)}。可點工具列 ⌨ 自訂其他快捷鍵！",
                ToolTipIcon.Warning);
        }
    }

    private void OpenHotkeySettings()
    {
        bool wasLocked = _clickThrough;
        if (wasLocked)
            ToggleClickThrough();

        // Release our own hotkeys while editing so live RegisterHotKey probes accurately reflect other apps.
        UnregisterGlobalHotkeys();
        _inModalDialog = true;
        try
        {
            using var dlg = new HotkeySettingsDialog(_settings.Hotkeys, _hotkeyStatusHints);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _settings.Hotkeys = dlg.ResultBindings;
                _settings.Save();
            }
        }
        finally
        {
            _inModalDialog = false;
            RegisterGlobalHotkeys();
        }

        if (wasLocked)
            ToggleClickThrough();
    }

    private string HotkeyLabel(int id) => _activeHotkeys.TryGetValue(id, out string? label) ? label : "未註冊";

    private void RefreshHotkeyLabels()
    {
        _toolTip.SetToolTip(_btnLock, $"切換滑鼠穿透鎖定 ({HotkeyLabel(HotkeyToggleLock)})");
        _toolTip.SetToolTip(_btnMini, $"隱藏工具列，只留內容與計時列 ({HotkeyLabel(HotkeyToggleMini)})");
        _toolTip.SetToolTip(_btnHide, $"隱藏至系統匣 ({HotkeyLabel(HotkeyToggleHide)})");
        _toolTip.SetToolTip(_opacitySlider, $"調整視窗透明度（滾輪微調 / {HotkeyLabel(HotkeyOpacityDown)} / {HotkeyLabel(HotkeyOpacityUp)}）");
        _toolTip.SetToolTip(_btnToggleAllTimers, $"全部技能計時 開始 / 暫停 ({HotkeyLabel(HotkeyToggleTimers)})");

        ContextMenuStrip? oldMenu = _trayIcon.ContextMenuStrip;
        _trayIcon.ContextMenuStrip = BuildTrayMenu();
        oldMenu?.Dispose();
    }

    private void UnregisterGlobalHotkeys()
    {
        int[] ids = [HotkeyToggleLock, HotkeyToggleHide, HotkeyToggleMini, HotkeyOpacityDown, HotkeyOpacityUp, HotkeyToggleTimers];
        foreach (int id in ids)
            Win32.UnregisterHotKey(Handle, id);
    }

    private void HandleGlobalHotkey(int id)
    {
        switch (id)
        {
            case HotkeyToggleLock: ToggleClickThrough(); break;
            case HotkeyToggleHide: ToggleHidden(); break;
            case HotkeyToggleMini: ToggleMiniMode(); break;
            case HotkeyOpacityDown: ApplyOpacity(_settings.Opacity - 0.10); break;
            case HotkeyOpacityUp: ApplyOpacity(_settings.Opacity + 0.10); break;
            case HotkeyToggleTimers: ToggleAllTimers(); break;
        }
    }

    private void ToggleClickThrough()
    {
        _clickThrough = !_clickThrough;
        Win32.SetOverlayStyle(Handle, _clickThrough, _settings.Opacity);

        _btnLock.FillColor = _clickThrough ? UiTheme.AccentCyanSoft : UiTheme.BgControl;
        _btnLock.BorderColor = _clickThrough ? UiTheme.AccentCyan : UiTheme.BorderSubtle;
        _btnLock.ForeColor = _clickThrough ? UiTheme.AccentCyan : UiTheme.TextPrimary;
        _btnLock.Text = _clickThrough ? "已鎖" : "穿透";
        _btnLock.Invalidate();

        string lockKey = HotkeyLabel(HotkeyToggleLock);
        _titleLabel.Text = _clickThrough
            ? $"穿透鎖定 · {lockKey} 解鎖"
            : (_isElevated ? "MapleGlass · 管理員" : "MapleGlass");
        _titleLabel.ForeColor = _clickThrough ? UiTheme.AccentCyan : UiTheme.TextSecondary;
        UpdateBorderColor();

        if (_clickThrough)
            _lockBadge.SyncToOverlay(Bounds, _isHidden, _settings.Opacity);
        else
            _lockBadge.HideBadge();

        if (_clickThrough && !_shownLockTip)
        {
            _shownLockTip = true;
            string hint = _isElevated
                ? $"點擊影片將直接穿透至遊戲。\n按 {lockKey}、點右上角「解鎖」微鈕或雙擊系統匣可解鎖。"
                : $"點擊影片將直接穿透至遊戲。\n點右上角「解鎖」微鈕可隨時解鎖（若要在楓谷內用 {lockKey}，請右鍵系統匣選「以系統管理員身分重啟」）。";
            _trayIcon.ShowBalloonTip(4000, "已開啟滑鼠穿透鎖定", hint, ToolTipIcon.Info);
        }
    }

    private void ToggleHidden()
    {
        _isHidden = !_isHidden;
        if (_isHidden)
        {
            Win32.ShowWindow(Handle, Win32.SW_HIDE);
            if (_webView.CoreWebView2 is not null)
                _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        }
        else
        {
            Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
            Win32.SetOverlayStyle(Handle, _clickThrough, _settings.Opacity);
            if (_webView.CoreWebView2 is not null)
                _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        }

        if (_clickThrough)
            _lockBadge.SyncToOverlay(Bounds, _isHidden, _settings.Opacity);
        UpdateTimerCadence();
    }

    private void ToggleMiniMode()
    {
        _inWebFullscreen = false;
        _settings.MiniMode = !_settings.MiniMode;
        ApplyUiVisibility();
    }

    private void ToggleTimerBar()
    {
        _settings.ShowTimerBar = !_settings.ShowTimerBar;
        ApplyUiVisibility();
    }

    private void ApplyUiVisibility()
    {
        _headerContainer.Visible = !_settings.MiniMode;
        _timerBar.Visible = _settings.ShowTimerBar;

        SetTogglePillStyle(_btnMini, _settings.MiniMode);
        SetTogglePillStyle(_btnTimers, _settings.ShowTimerBar);
    }

    private static void SetTogglePillStyle(PillButton btn, bool active)
    {
        btn.FillColor = active ? UiTheme.AccentSoft : UiTheme.BgControl;
        btn.BorderColor = active ? UiTheme.Accent : UiTheme.BorderSubtle;
        btn.ForeColor = active ? UiTheme.TextPrimary : UiTheme.TextSecondary;
        btn.Invalidate();
    }

    private void ApplyOpacity(double value)
    {
        double clamped = AppSettings.ClampOpacity(value);
        _settings.Opacity = clamped;
        int percent = (int)Math.Round(clamped * 100);
        if (_opacitySlider.Value != percent)
            _opacitySlider.Value = percent;
        _opacityLabel.Text = $"{percent}%";
        Opacity = clamped;
        if (IsHandleCreated)
            Win32.SetOverlayStyle(Handle, _clickThrough, clamped);
    }

    private void ToggleAllTimers()
    {
        _timerEngine.ToggleAll();
        _lastTickStamp = Stopwatch.GetTimestamp();
        UpdateTimerPillsVisual();
        UpdateTimerCadence();
    }

    private void SyncSoundControls()
    {
        int vol = AppSettings.ClampVolume(_settings.SoundVolume);
        bool audible = _settings.SoundEnabled && vol > 0;
        _btnSound.Text = audible ? "🔊" : "🔇";
        _btnSound.ForeColor = audible ? UiTheme.TextPrimary : UiTheme.TextMuted;
        _btnSound.Invalidate();

        _volumeSlider.FillColor = audible ? UiTheme.AccentGreen : UiTheme.TextMuted;
        if (_volumeSlider.Value != vol)
            _volumeSlider.Value = vol;
        _volumeSlider.Invalidate();
        _toolTip.SetToolTip(_volumeSlider, $"提示音音量：{vol}%（滾輪微調 / 放開試聽）");
    }

    private void CommitVolumeChange()
    {
        _settings.Save();
        if (_settings.SoundEnabled && _settings.SoundVolume > 0)
            ChimePlayer.PlayAsync(_settings.SoundVolume);
    }

    private void OpenTimerEditor()
    {
        bool wasLocked = _clickThrough;
        if (wasLocked)
            ToggleClickThrough();

        _inModalDialog = true;
        try
        {
            using var dlg = new TimerEditorDialog(_settings.Timers, _settings.SoundVolume);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _settings.Timers = dlg.ResultTimers;
                _settings.SoundVolume = AppSettings.ClampVolume(dlg.ResultSoundVolume);
                if (_settings.SoundVolume > 0)
                    _settings.SoundEnabled = true;
                SyncSoundControls();
                _settings.Save();
                _timerEngine.Reload(_settings.Timers);
                RebuildTimerPills();
            }
        }
        finally
        {
            _inModalDialog = false;
        }

        if (wasLocked)
            ToggleClickThrough();
    }

    private void RebuildTimerPills()
    {
        _timerPillsPanel.SuspendLayout();
        foreach (PillButton b in _pillButtons)
            b.Dispose();
        _pillButtons.Clear();
        _timerPillsPanel.Controls.Clear();

        for (int i = 0; i < _timerEngine.States.Count; i++)
        {
            int index = i;
            var pill = new PillButton
            {
                Height = 24,
                MinimumSize = new Size(76, 24),
                CornerRadius = 12,
                AutoWidth = true,
                Font = UiTheme.FontSmallBold,
                Margin = new Padding(0, 0, 6, 0),
                FillColor = UiTheme.BgSurface,
                HoverColor = UiTheme.BgHover,
                BorderColor = UiTheme.BorderSubtle,
                ForeColor = UiTheme.TextSecondary
            };
            pill.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right)
                    _timerEngine.TogglePause(index);
                else if (e.Button == MouseButtons.Left)
                    _timerEngine.StartOrReset(index);
                _lastTickStamp = Stopwatch.GetTimestamp();
                UpdateTimerPillsVisual();
                UpdateTimerCadence();
            };
            _toolTip.SetToolTip(pill, "左鍵：開始／重設倒數　右鍵：暫停／繼續");
            _pillButtons.Add(pill);
            _timerPillsPanel.Controls.Add(pill);
        }

        _lastPillSeconds = new int[_pillButtons.Count];
        _lastPillStates = new byte[_pillButtons.Count];
        Array.Fill(_lastPillSeconds, -1);
        Array.Fill(_lastPillStates, (byte)255);
        _lastAllRunning = null;

        _timerPillsPanel.ResumeLayout();
        UpdateTimerPillsVisual();
        UpdateTimerCadence();
    }

    private void UpdateTimerCadence()
    {
        // Adaptive cadence: 250ms while flashing alerts, 500ms while counting down, 2000ms idle keep-alive, stopped when hidden & idle.
        int targetInterval;
        if (_timerEngine.IsAnyAlerting)
            targetInterval = 250;
        else if (_timerEngine.IsAnyRunning)
            targetInterval = 500;
        else if (!_isHidden)
            targetInterval = 2000;
        else
        {
            if (_tickTimer.Enabled)
                _tickTimer.Stop();
            return;
        }

        if (_tickTimer.Interval != targetInterval)
            _tickTimer.Interval = targetInterval;
        if (!_tickTimer.Enabled)
        {
            _lastTickStamp = Stopwatch.GetTimestamp();
            _tickTimer.Start();
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        long nowStamp = Stopwatch.GetTimestamp();
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastTickStamp, nowStamp).TotalSeconds, 0.05, 5.0);
        _lastTickStamp = nowStamp;

        bool anyActive = _timerEngine.IsAnyRunning || _timerEngine.IsAnyAlerting;
        if (anyActive)
        {
            IReadOnlyList<string> expired = _timerEngine.Tick(dt);
            if (expired.Count > 0 && _settings.SoundEnabled && _settings.SoundVolume > 0)
                ChimePlayer.PlayAsync(_settings.SoundVolume);

            if (_timerEngine.IsAnyAlerting)
                _flashPhase = !_flashPhase;

            UpdateTimerPillsVisual();
            UpdateBorderColor();
            UpdateTimerCadence();
        }

        if (!_isHidden && !_inModalDialog)
        {
            _topmostElapsedMs += _tickTimer.Interval;
            if (_topmostElapsedMs >= 2000)
            {
                _topmostElapsedMs = 0;
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                if (_clickThrough)
                    _lockBadge.SyncToOverlay(Bounds, _isHidden, _settings.Opacity);
            }
        }
    }

    private void UpdateTimerPillsVisual()
    {
        bool running = _timerEngine.IsAnyRunning;
        if (_lastAllRunning != running)
        {
            _lastAllRunning = running;
            _btnToggleAllTimers.Text = running ? "⏸" : "▶";
            _btnToggleAllTimers.FillColor = running ? UiTheme.AccentGreenSoft : UiTheme.BgControl;
            _btnToggleAllTimers.BorderColor = running ? UiTheme.AccentGreenBorder : UiTheme.BorderSubtle;
            _btnToggleAllTimers.ForeColor = running ? UiTheme.AccentGreen : UiTheme.TextPrimary;
            _btnToggleAllTimers.Invalidate();
        }

        int count = Math.Min(_pillButtons.Count, _timerEngine.States.Count);
        for (int i = 0; i < count; i++)
        {
            SkillTimerState s = _timerEngine.States[i];
            int sec = s.DisplaySeconds;
            byte stateCode = s.AlertSecondsLeft > 0 ? (_flashPhase ? (byte)3 : (byte)4)
                : (s.IsRunning && s.RemainingSeconds <= SkillTimerEngine.PreWarningSeconds) ? (byte)2
                : s.IsRunning ? (byte)1
                : (byte)0;

            bool secChanged = _lastPillSeconds[i] != sec;
            bool stateChanged = _lastPillStates[i] != stateCode;
            if (!secChanged && !stateChanged)
                continue;

            _lastPillSeconds[i] = sec;
            _lastPillStates[i] = stateCode;
            PillButton pill = _pillButtons[i];

            if (stateChanged)
            {
                Color fill, border, fg;
                Color? dot = null;
                switch (stateCode)
                {
                    case 3:
                        fill = UiTheme.AccentRed; border = fill; fg = Color.White; break;
                    case 4:
                        fill = UiTheme.AccentAmber; border = fill; fg = Color.White; break;
                    case 2:
                        fill = UiTheme.AccentAmberSoft; border = UiTheme.AccentAmberBorder; fg = UiTheme.AccentAmber; dot = UiTheme.AccentAmber; break;
                    case 1:
                        fill = UiTheme.AccentGreenSoft; border = UiTheme.AccentGreenBorder; fg = UiTheme.AccentGreen; dot = UiTheme.AccentGreen; break;
                    default:
                        fill = UiTheme.BgSurface; border = UiTheme.BorderSubtle; fg = UiTheme.TextSecondary; break;
                }
                pill.FillColor = fill;
                pill.BorderColor = border;
                pill.ForeColor = fg;
                pill.DotColor = dot;
            }

            if (secChanged)
            {
                pill.Text = $"{s.Config.Name}  {SkillTimerEngine.FormatSeconds(sec)}";
            }
            else
            {
                pill.UpdateAutoWidth();
                pill.Invalidate();
            }
        }
    }

    private void UpdateBorderColor()
    {
        Color target;
        if (_timerEngine.IsAnyAlerting)
            target = _flashPhase ? UiTheme.AccentRed : UiTheme.AccentAmber;
        else if (_timerEngine.IsAnyWarning)
            target = UiTheme.AccentAmber;
        else if (_clickThrough)
            target = UiTheme.AccentCyan;
        else
            target = UiTheme.BorderFrame;

        if (_currentBorderColor != target)
        {
            _currentBorderColor = target;
            BackColor = target;
        }
    }

    private void RestoreAndUnlock()
    {
        if (_isHidden)
            ToggleHidden();
        if (_clickThrough)
            ToggleClickThrough();
        Activate();
    }

    private void ResetWindowToSafeDefault()
    {
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Width = 560;
        Height = 360;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        _settings.MiniMode = false;
        _inWebFullscreen = false;
        ApplyUiVisibility();
        ApplyOpacity(0.80);
        RestoreAndUnlock();
    }

    private void RestoreWindowBounds()
    {
        Size = new Size(_settings.Width, _settings.Height);
        if (_settings.X.HasValue && _settings.Y.HasValue)
        {
            var candidate = new Rectangle(_settings.X.Value, _settings.Y.Value, Width, Height);
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(candidate)))
            {
                Location = candidate.Location;
                return;
            }
        }

        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = UiTheme.MenuRenderer,
            BackColor = UiTheme.BgSurface,
            ForeColor = UiTheme.TextPrimary,
            ShowImageMargin = false,
            Font = UiTheme.FontDialog
        };
        menu.Items.Add($"顯示 / 隱藏 ({HotkeyLabel(HotkeyToggleHide)})", null, (_, _) => ToggleHidden());
        menu.Items.Add($"切換滑鼠穿透鎖定 ({HotkeyLabel(HotkeyToggleLock)})", null, (_, _) => ToggleClickThrough());
        menu.Items.Add($"切換純畫面模式 ({HotkeyLabel(HotkeyToggleMini)})", null, (_, _) => ToggleMiniMode());
        menu.Items.Add("顯示 / 隱藏技能計時列", null, (_, _) => ToggleTimerBar());
        menu.Items.Add($"全部技能計時 開始 / 暫停 ({HotkeyLabel(HotkeyToggleTimers)})", null, (_, _) => ToggleAllTimers());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("自訂快捷鍵設定...", null, (_, _) => OpenHotkeySettings());
        if (!_isElevated)
            menu.Items.Add("以系統管理員身分重啟（楓谷內啟用快捷鍵）", null, (_, _) => RestartAsAdmin());
        else
            menu.Items.Add(new ToolStripMenuItem("目前為系統管理員模式（楓谷內快捷鍵有效）") { Enabled = false });
        menu.Items.Add("重設視窗位置與透明度（救援用）", null, (_, _) => ResetWindowToSafeDefault());
        menu.Items.Add("快捷鍵說明", null, (_, _) => ShowHotkeyHelp());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("結束", null, (_, _) => Close());
        return menu;
    }

    private void RestartAsAdmin()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        _settings.Save();
        UnregisterGlobalHotkeys();
        Program.ReleaseSingleInstanceMutex();
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            });
            Close();
        }
        catch
        {
            // User declined UAC prompt; restore mutex and hotkeys so current session keeps working.
            Program.AcquireSingleInstanceMutex();
            RegisterGlobalHotkeys();
        }
    }

    private void ShowHotkeyHelp()
    {
        string priv = _isElevated
            ? "目前狀態：系統管理員模式（楓之谷內快捷鍵可直接生效）"
            : "目前狀態：一般權限（若要在管理員遊戲如楓之谷內按快捷鍵，請右鍵系統匣選「以系統管理員身分重啟」）";
        MessageBox.Show(
            "【目前生效的全域快捷鍵】\n" +
            $"• {HotkeyLabel(HotkeyToggleLock)} ：切換「滑鼠穿透鎖定」（鎖定後不搶焦點）\n" +
            $"• {HotkeyLabel(HotkeyToggleHide)} ：一鍵隱藏／顯示（跳測謊機急藏用）\n" +
            $"• {HotkeyLabel(HotkeyToggleMini)} ：切換純畫面模式（隱藏上方工具列）\n" +
            $"• {HotkeyLabel(HotkeyOpacityDown)} / {HotkeyLabel(HotkeyOpacityUp)} ：降低／提高透明度（每次 10%）\n" +
            $"• {HotkeyLabel(HotkeyToggleTimers)} ：全部技能計時 開始／暫停\n\n" +
            $"{priv}\n\n" +
            "【小技巧】\n" +
            "• 鎖定穿透後，影片右上角會顯示「解鎖 / 隱藏」微鈕，免快捷鍵也能一鍵操作。\n" +
            "• 在 YouTube / 動畫瘋 / Netflix 點影片「全螢幕」按鈕，會自動鋪滿懸浮小窗。\n" +
            "• 楓之谷請使用「視窗化」或「無邊框視窗化」模式。",
            "MapleGlass - 說明",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void HandleDragMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && !_clickThrough)
            Win32.BeginDrag(Handle);
    }

    private void HandleFileDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private void HandleFileDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            NavigateTo(files[0]);
    }

    private PillButton MakeToolbarPill(string text, int width, string tooltip)
    {
        var btn = new PillButton
        {
            Text = text,
            Size = new Size(width, 25),
            FillColor = UiTheme.BgControl,
            BorderColor = UiTheme.BorderSubtle,
            ForeColor = UiTheme.TextPrimary,
            Margin = new Padding(0, 0, 4, 0)
        };
        _toolTip.SetToolTip(btn, tooltip);
        return btn;
    }

    private PillButton MakeGhostPill(string text, int width, string tooltip)
    {
        var btn = new PillButton
        {
            Text = text,
            Size = new Size(width, 25),
            FillColor = Color.Transparent,
            HoverColor = UiTheme.BgHover,
            PressColor = UiTheme.BgPressed,
            BorderColor = Color.Transparent,
            ForeColor = UiTheme.TextSecondary,
            Margin = new Padding(0, 0, 3, 0)
        };
        _toolTip.SetToolTip(btn, tooltip);
        return btn;
    }

    private PillButton MakeSitePill(string text, int width, Color dotColor, string tooltip)
    {
        var btn = new PillButton
        {
            Text = text,
            Size = new Size(width, 25),
            FillColor = UiTheme.BgControl,
            HoverColor = UiTheme.BgHover,
            BorderColor = UiTheme.BorderSubtle,
            DotColor = dotColor,
            ForeColor = UiTheme.TextPrimary,
            Margin = new Padding(0, 0, 4, 0)
        };
        _toolTip.SetToolTip(btn, tooltip);
        return btn;
    }

    internal static Icon CreateAppIcon()
    {
        using Stream? stream = typeof(OverlayForm).Assembly.GetManifestResourceStream("MapleGlass.app.ico");
        if (stream is not null)
            return new Icon(stream);

        return SystemIcons.Application;
    }

    private void OnOverlayClosing(object? sender, FormClosingEventArgs e)
    {
        _tickTimer.Stop();
        UnregisterGlobalHotkeys();

        if (!_isHidden)
        {
            _settings.X = Location.X;
            _settings.Y = Location.Y;
            _settings.Width = Width;
            _settings.Height = Height;
        }
        if (_inWebFullscreen)
            _settings.MiniMode = _miniBeforeFullscreen;
        _settings.Save();

        _lockBadge.HideBadge();
        _lockBadge.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _toolTip.Dispose();
    }

    private sealed class BookmarkDialog : Form
    {
        private readonly RoundedInputBox _titleBox;
        private readonly RoundedInputBox _urlBox;

        public string BookmarkTitle => _titleBox.InnerBox.Text.Trim();
        public string BookmarkUrl => _urlBox.InnerBox.Text.Trim();

        public BookmarkDialog(string initialTitle, string initialUrl)
        {
            Text = "加入書籤";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ClientSize = new Size(380, 174);
            BackColor = UiTheme.BgBase;
            ForeColor = UiTheme.TextPrimary;
            Font = UiTheme.FontDialog;

            var lblTitle = new Label { Text = "書籤名稱", Location = new Point(16, 14), AutoSize = true, ForeColor = UiTheme.TextSecondary, Font = UiTheme.FontUi };
            _titleBox = new RoundedInputBox("例如：Twitch 實況、巴哈場外") { Location = new Point(16, 34), Size = new Size(348, 28), BackColor = UiTheme.BgBase };
            _titleBox.InnerBox.Text = initialTitle;

            var lblUrl = new Label { Text = "網址", Location = new Point(16, 70), AutoSize = true, ForeColor = UiTheme.TextSecondary, Font = UiTheme.FontUi };
            _urlBox = new RoundedInputBox("https://...") { Location = new Point(16, 90), Size = new Size(348, 28), BackColor = UiTheme.BgBase };
            _urlBox.InnerBox.Text = initialUrl;

            var btnCancel = new PillButton
            {
                Text = "取消",
                Location = new Point(220, 130),
                Size = new Size(68, 30),
                CornerRadius = 6,
                FillColor = UiTheme.BgControl,
                BorderColor = UiTheme.BorderSubtle
            };
            btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

            var btnOk = new PillButton
            {
                Text = "儲存",
                Location = new Point(294, 130),
                Size = new Size(70, 30),
                CornerRadius = 6,
                FillColor = UiTheme.Accent,
                HoverColor = Color.FromArgb(75, 145, 250),
                PressColor = Color.FromArgb(45, 110, 220),
                BorderColor = Color.Transparent
            };
            btnOk.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };

            Controls.AddRange([lblTitle, _titleBox, lblUrl, _urlBox, btnCancel, btnOk]);
            KeyPreview = true;
            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
                else if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Win32.ApplyModernWindowFrame(Handle, rounded: true);
        }
    }
}
