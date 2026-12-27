using System.IO.Compression;
using System.Text;

namespace MapleGlass;

internal static class Program
{
    private const string MutexName = "Local\\MapleGlass_SingleInstance_v1";
    public static readonly uint WakeMessage = Win32.RegisterWindowMessage("MapleGlass_WakeAndUnlock");
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--self-check", StringComparison.OrdinalIgnoreCase))
            return RunSelfCheck();
        if (args.Length > 0 && args[0].Equals("--verify-webview", StringComparison.OrdinalIgnoreCase))
            return RunWebViewCheck();

        if (!AcquireSingleInstanceMutex())
        {
            // Wake and unlock the already-running instance instead of starting a duplicate that fails hotkeys.
            Win32.PostMessage(Win32.HWND_BROADCAST, WakeMessage, IntPtr.Zero, IntPtr.Zero);
            return 0;
        }

        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new OverlayForm());
            return 0;
        }
        finally
        {
            ReleaseSingleInstanceMutex();
        }
    }

    public static bool AcquireSingleInstanceMutex()
    {
        _singleInstanceMutex ??= new Mutex(initiallyOwned: false, MutexName);
        try
        {
            return _singleInstanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    public static void ReleaseSingleInstanceMutex()
    {
        if (_singleInstanceMutex is null)
            return;
        try { _singleInstanceMutex.ReleaseMutex(); } catch { }
        _singleInstanceMutex.Dispose();
        _singleInstanceMutex = null;
    }

    private static int RunSelfCheck()
    {
        try
        {
            // 1. Opacity & volume clamping
            Assert(AppSettings.ClampOpacity(0.01) == AppSettings.MinOpacity, "min opacity clamp");
            Assert(AppSettings.ClampOpacity(1.50) == AppSettings.MaxOpacity, "max opacity clamp");
            Assert(AppSettings.ClampOpacity(0.654) == 0.65, "mid opacity rounding");
            Assert(AppSettings.ClampVolume(-10) == 0 && AppSettings.ClampVolume(120) == 100, "volume clamp");

            // 2. URL normalization & OAuth popup detection
            Assert(AppSettings.NormalizeUrl("  ") is null, "blank URL returns null");
            Assert(AppSettings.NormalizeUrl("ani.gamer.com.tw") == "https://ani.gamer.com.tw/", "bare domain adds https");
            Assert(AppSettings.NormalizeUrl("https://www.netflix.com/browse") == "https://www.netflix.com/browse", "full URL kept");
            Assert(AppSettings.NormalizeUrl("楓之谷 BGM")!.StartsWith("https://www.youtube.com/results?search_query="), "keyword searches YouTube");
            Assert(AppSettings.IsOAuthPopupUri("https://accounts.google.com/o/oauth2/auth"), "Google OAuth stays popup");
            Assert(AppSettings.IsOAuthPopupUri("https://access.line.me/oauth2/v2.1/authorize"), "LINE OAuth stays popup");
            Assert(!AppSettings.IsOAuthPopupUri("https://www.youtube.com/watch?v=abc"), "YouTube watch absorbed in window");

            // 3. Settings JSON save/load roundtrip & corrupt fallback
            string tempDir = Path.Combine(Path.GetTempPath(), "MapleGlass_SelfCheck_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var saved = new AppSettings
                {
                    Opacity = 0.55,
                    SoundVolume = 35,
                    LastUrl = "https://ani.gamer.com.tw/",
                    MiniMode = true,
                    Timers = [new SkillTimerConfig { Name = "測試噴泉", DurationSeconds = 60, AutoLoop = true, Enabled = true }],
                    Bookmarks = [new BookmarkEntry { Title = "巴哈場外", Url = "https://forum.gamer.com.tw/" }]
                };
                saved.Save(settingsPath);
                AppSettings reloaded = AppSettings.Load(settingsPath);
                Assert(reloaded.Opacity == 0.55, "reloaded opacity");
                Assert(reloaded.SoundVolume == 35, "reloaded soundVolume");
                Assert(reloaded.LastUrl == "https://ani.gamer.com.tw/", "reloaded url");
                Assert(reloaded.MiniMode, "reloaded miniMode");
                Assert(reloaded.Timers.Count == 1 && reloaded.Timers[0].Name == "測試噴泉", "reloaded timers");
                Assert(reloaded.Bookmarks.Count == 1 && reloaded.Bookmarks[0].Title == "巴哈場外", "reloaded bookmarks");

                File.WriteAllText(settingsPath, "{not valid json");
                AppSettings fallback = AppSettings.Load(settingsPath);
                Assert(fallback.Timers.Count == 4 && fallback.Opacity == 0.72, "corrupt JSON falls back to defaults");
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }

            // 4. SkillTimerEngine countdown, pre-warning, expiry, auto-loop, one-shot
            var engine = new SkillTimerEngine(
            [
                new SkillTimerConfig { Name = "噴泉", DurationSeconds = 10, AutoLoop = true, Enabled = true },
                new SkillTimerConfig { Name = "加倍", DurationSeconds = 10, AutoLoop = false, Enabled = true },
                new SkillTimerConfig { Name = "停用", DurationSeconds = 10, AutoLoop = true, Enabled = false }
            ]);
            Assert(engine.States.Count == 2, "disabled timers excluded");
            Assert(engine.ToggleAll(), "ToggleAll starts timers");
            Assert(engine.Tick(6.0).Count == 0, "no expiry at 4s remaining");
            Assert(engine.IsAnyWarning && !engine.IsAnyAlerting, "pre-warning active at <=5s");

            IReadOnlyList<string> expired = engine.Tick(4.0);
            Assert(expired.Count == 2 && expired.Contains("噴泉") && expired.Contains("加倍"), "both expired at 10s");
            Assert(engine.IsAnyAlerting, "alerting active after expiry");
            Assert(engine.States[0].IsRunning && engine.States[0].RemainingSeconds == 10, "auto-loop timer reset & kept running");
            Assert(!engine.States[1].IsRunning && engine.States[1].RemainingSeconds == 0, "one-shot timer stopped at 0");

            engine.Tick(5.5);
            Assert(!engine.IsAnyAlerting, "alert clears after 5s window");
            Assert(SkillTimerEngine.FormatTime(0) == "00:00", "format 0");
            Assert(SkillTimerEngine.FormatTime(0.2) == "00:01", "format fractional ceiling");
            Assert(SkillTimerEngine.FormatTime(3661) == "1:01:01", "format >= 1 hour");

            // 5. WAV chime buffer & volume scaling sanity check
            byte[] wavLoud = ChimePlayer.BuildDoubleChimeWav(100);
            byte[] wavQuiet = ChimePlayer.BuildDoubleChimeWav(25);
            byte[] wavMute = ChimePlayer.BuildDoubleChimeWav(0);
            Assert(wavLoud.Length > 44 && wavLoud[0] == 'R' && wavLoud[1] == 'I' && wavLoud[2] == 'F' && wavLoud[3] == 'F', "valid RIFF WAV header");
            int peakLoud = PeakPcmAmplitude(wavLoud);
            int peakQuiet = PeakPcmAmplitude(wavQuiet);
            int peakMute = PeakPcmAmplitude(wavMute);
            Assert(peakLoud > peakQuiet * 3 && peakQuiet > 0 && peakMute == 0, "volume scaling affects PCM amplitude");

            // 6. Real Win32 WS_EX_LAYERED / WS_EX_TRANSPARENT style roundtrip on a native HWND
            using (var probe = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false })
            {
                IntPtr hwnd = probe.Handle;
                Win32.SetOverlayStyle(hwnd, clickThrough: true, opacity: 0.50);
                nint locked = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
                Assert((locked & Win32.WS_EX_LAYERED) != 0, "WS_EX_LAYERED set");
                Assert((locked & Win32.WS_EX_TRANSPARENT) != 0, "WS_EX_TRANSPARENT set when locked");
                Assert((locked & Win32.WS_EX_NOACTIVATE) != 0, "WS_EX_NOACTIVATE set when locked");

                Win32.SetOverlayStyle(hwnd, clickThrough: false, opacity: 0.85);
                nint unlocked = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
                Assert((unlocked & Win32.WS_EX_LAYERED) != 0, "WS_EX_LAYERED retained when unlocked");
                Assert((unlocked & Win32.WS_EX_TRANSPARENT) == 0, "WS_EX_TRANSPARENT cleared when unlocked");
                Assert((unlocked & Win32.WS_EX_NOACTIVATE) == 0, "WS_EX_NOACTIVATE cleared when unlocked");
            }

            // 7. EbookReader EPUB & TXT parsing + Zip-Slip rejection
            VerifyEbookReader();

            // 8. LockBadgeForm stays clickable (non-transparent) & non-activating
            using (var badge = new LockBadgeForm())
            {
                nint badgeEx = Win32.GetWindowLongPtr(badge.Handle, Win32.GWL_EXSTYLE);
                Assert((badgeEx & Win32.WS_EX_NOACTIVATE) != 0, "LockBadgeForm is WS_EX_NOACTIVATE");
                Assert((badgeEx & Win32.WS_EX_TOOLWINDOW) != 0, "LockBadgeForm is WS_EX_TOOLWINDOW");
                Assert((badgeEx & Win32.WS_EX_TRANSPARENT) == 0, "LockBadgeForm stays clickable");
            }

            // 9. Embedded custom app icon loads cleanly
            using (Icon icon = OverlayForm.CreateAppIcon())
                Assert(icon.Width >= 16 && icon.Height >= 16, "embedded app.ico loaded");

            // 10. HotkeySpec parsing, safety guard, formatting, and settings roundtrip
            Assert(HotkeySpec.TryParse("Ctrl+Alt+L", out HotkeySpec hk1) && hk1.ToDisplayString() == "Ctrl+Alt+L", "parse Ctrl+Alt+L");
            Assert(HotkeySpec.TryParse("Ctrl+Shift+[", out HotkeySpec hk2) && hk2.ToDisplayString() == "Ctrl+Shift+[", "parse bracket key");
            Assert(HotkeySpec.TryParse("F9", out HotkeySpec hkF9) && hkF9.ToDisplayString() == "F9", "bare function key allowed");
            Assert(!HotkeySpec.TryParse("A", out _), "bare letter rejected as unsafe global hotkey");
            Assert(HotkeySpec.TryParse("None", out HotkeySpec hkNone) && hkNone.IsEmpty, "None disables binding");
            Assert(HotkeySpec.FromKeyData(Keys.Control | Keys.Alt | Keys.L).ToDisplayString() == "Ctrl+Alt+L", "FromKeyData capture");

            // 10b. Bookmarks add / duplicate / trailing-slash / toggle / persist roundtrip
            var bmSettings = new AppSettings();
            Assert(!AppSettings.IsBookmarkableUrl("https://ebook.local/__reader.html"), "internal ebook host not bookmarkable");
            Assert(bmSettings.ToggleBookmark("Twitch 實況", "https://www.twitch.tv/"), "add bookmark returns true");
            Assert(bmSettings.IsBookmarked("https://www.twitch.tv"), "trailing-slash normalized match");
            bmSettings.UpsertBookmark("Twitch 改名", "https://www.twitch.tv");
            Assert(bmSettings.Bookmarks.Count == 1 && bmSettings.Bookmarks[0].Title == "Twitch 改名", "upsert deduplicates");
            Assert(!bmSettings.ToggleBookmark("Twitch", "https://www.twitch.tv/"), "toggle removes existing bookmark");
            Assert(!bmSettings.IsBookmarked("https://www.twitch.tv/"), "removed bookmark no longer matched");

            // 11. Full UI form & dialog construction smoke check (verifies TrimMode=full safety)
            using (var main = new OverlayForm())
                Assert(main.MinimumSize.Width >= 400, "OverlayForm constructed under trimming");
            using (var dlg1 = new TimerEditorDialog(AppSettings.CreateDefaultTimers(), 70))
                Assert(dlg1.ResultTimers.Count == 4, "TimerEditorDialog constructed");
            using (var dlg2 = new HotkeySettingsDialog(HotkeyCatalog.CreateDefaults(), new Dictionary<string, string>()))
                Assert(dlg2.ResultBindings.Count == HotkeyCatalog.Actions.Count, "HotkeySettingsDialog constructed");

            Console.WriteLine("SELF-CHECK PASSED");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SELF-CHECK FAILED: {ex.Message}");
            return 1;
        }
    }

    private static int RunWebViewCheck()
    {
        string tempUdf = Path.Combine(Path.GetTempPath(), "MapleGlass_WvCheck_" + Guid.NewGuid().ToString("N"));
        try
        {
            ApplicationConfiguration.Initialize();
            using var form = new OverlayForm();
            _ = form.Handle; // exercises Win32 DWM, hotkeys, overlay style, and full child control hierarchy
            var opts = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--enable-encrypted-media --enable-widevine --disable-background-networking"
            };
            var env = Microsoft.Web.WebView2.Core.CoreWebView2Environment
                .CreateAsync(null, tempUdf, opts)
                .GetAwaiter()
                .GetResult();
            Assert(env is not null && !string.IsNullOrEmpty(env.BrowserVersionString), "WebView2 environment created");
            Console.WriteLine($"WEBVIEW_OK version={env!.BrowserVersionString}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WEBVIEW_FAILED: {ex}");
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(tempUdf)) Directory.Delete(tempUdf, true); } catch { }
        }
    }

    private static void VerifyEbookReader()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "MapleGlass_EbookCheck_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string cacheDir = Path.Combine(tempRoot, "cache");

            // A. Synthetic TXT novel chapter splitting & HTML escaping
            string txtPath = Path.Combine(tempRoot, "novel.txt");
            File.WriteAllText(txtPath, "第一章 初始村\n你好 <script>alert(1)</script>\n\n第二章 楓葉丘\n冒險開始", Encoding.UTF8);
            OpenedEbook txtBook = EbookReader.OpenBook(txtPath, cacheDir);
            Assert(txtBook.Chapters.Count == 2, "TXT split into 2 chapters");
            Assert(txtBook.Chapters[0].Title == "第一章 初始村", "TXT chapter 1 heading");
            Assert(!Directory.Exists(cacheDir), "TXT reader writes zero disk cache");
            Assert(txtBook.TryReadResource(txtBook.EntryRelativePath, out byte[] txtShell, out _) && txtShell.Length > 500, "TXT reader shell served");
            Assert(txtBook.TryReadResource(txtBook.Chapters[0].RelativePath, out byte[] ch1Bytes, out _), "TXT chapter 1 served");
            string ch1Html = Encoding.UTF8.GetString(ch1Bytes);
            Assert(!ch1Html.Contains("<script>") && ch1Html.Contains("&lt;script&gt;"), "TXT HTML escaped");

            // B. Synthetic valid EPUB parsing (container.xml + content.opf + toc.ncx)
            string epubPath = Path.Combine(tempRoot, "sample.epub");
            using (ZipArchive zip = ZipFile.Open(epubPath, ZipArchiveMode.Create))
            {
                AddZipText(zip, "META-INF/container.xml",
                    """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
                AddZipText(zip, "OEBPS/content.opf",
                    """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>楓谷測試書</dc:title></metadata><manifest><item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/><item id="c1" href="ch1.xhtml" media-type="application/xhtml+xml"/><item id="c2" href="ch2.xhtml" media-type="application/xhtml+xml"/></manifest><spine toc="ncx"><itemref idref="c1"/><itemref idref="c2"/></spine></package>""");
                AddZipText(zip, "OEBPS/toc.ncx",
                    """<?xml version="1.0"?><ncx xmlns="http://www.daisy.org/z3986/2005/ncx/"><navMap><navPoint id="n1"><navLabel><text>序章</text></navLabel><content src="ch1.xhtml"/></navPoint><navPoint id="n2"><navLabel><text>終章</text></navLabel><content src="ch2.xhtml"/></navPoint></navMap></ncx>""");
                AddZipText(zip, "OEBPS/ch1.xhtml", "<html><body><p>Hello 1</p></body></html>");
                AddZipText(zip, "OEBPS/ch2.xhtml", "<html><body><p>Hello 2</p></body></html>");
            }
            OpenedEbook epubBook = EbookReader.OpenBook(epubPath, cacheDir);
            Assert(epubBook.Title == "楓谷測試書", "EPUB title extracted");
            Assert(epubBook.Chapters.Count == 2 && epubBook.Chapters[0].Title == "序章", "EPUB TOC & spine parsed");
            Assert(!Directory.Exists(cacheDir), "EPUB reader writes zero disk cache");
            Assert(epubBook.TryReadResource(epubBook.Chapters[0].RelativePath, out byte[] epubCh1, out string mime) &&
                   mime.StartsWith("text/html") && Encoding.UTF8.GetString(epubCh1).Contains("Hello 1"),
                   "EPUB chapter served directly from archive");
            Assert(!epubBook.TryReadResource("../secret.txt", out _, out _), "EPUB resource traversal rejected");

            // C. Zip-Slip traversal rejected
            string evilEpub = Path.Combine(tempRoot, "evil.epub");
            using (ZipArchive zip = ZipFile.Open(evilEpub, ZipArchiveMode.Create))
                AddZipText(zip, "../escape.txt", "bad");
            bool rejected = false;
            try { EbookReader.OpenBook(evilEpub, cacheDir); }
            catch (InvalidDataException) { rejected = true; }
            Assert(rejected, "Zip-Slip EPUB rejected");

            // D. DRM-encrypted EPUB detected with clear NotSupportedException (and .acsm recognized)
            Assert(EbookReader.IsAcsmFile(@"D:\EBOOK\sample.acsm"), "ACSM extension detected");
            string drmEpub = Path.Combine(tempRoot, "drm.epub");
            using (ZipArchive zip = ZipFile.Open(drmEpub, ZipArchiveMode.Create))
            {
                AddZipText(zip, "META-INF/container.xml",
                    """<?xml version="1.0"?><container version="1.0"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>""");
                AddZipText(zip, "META-INF/encryption.xml",
                    """<encryption><EncryptedData><EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes128-cbc"/></EncryptedData></encryption>""");
            }
            bool drmDetected = false;
            try { EbookReader.OpenBook(drmEpub, cacheDir); }
            catch (NotSupportedException) { drmDetected = true; }
            Assert(drmDetected, "DRM-encrypted EPUB cleanly reported");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void AddZipText(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static int PeakPcmAmplitude(byte[] wav)
    {
        int peak = 0;
        for (int i = 44; i + 1 < wav.Length; i += 2)
        {
            int sample = Math.Abs((int)BitConverter.ToInt16(wav, i));
            if (sample > peak) peak = sample;
        }
        return peak;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
