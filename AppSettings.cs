using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapleGlass;

public sealed class SkillTimerConfig
{
    public string Name { get; set; } = "技能";
    public int DurationSeconds { get; set; } = 60;
    public bool AutoLoop { get; set; } = true;
    public bool Enabled { get; set; } = true;
}

public sealed class RecentBookEntry
{
    public string Title { get; set; } = "";
    public string FilePath { get; set; } = "";
}

public sealed class BookmarkEntry
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<EbookChapterDto>))]
internal sealed partial class AppJsonContext : JsonSerializerContext;

internal sealed record EbookChapterDto(string title, string path);

public sealed class AppSettings
{
    public const double MinOpacity = 0.15;
    public const double MaxOpacity = 1.0;

    public int? X { get; set; }
    public int? Y { get; set; }
    public int Width { get; set; } = 560;
    public int Height { get; set; } = 360;
    public double Opacity { get; set; } = 0.72;
    public string LastUrl { get; set; } = "https://www.youtube.com";
    public bool MiniMode { get; set; }
    public bool ShowTimerBar { get; set; } = true;
    public bool SoundEnabled { get; set; } = true;
    public int SoundVolume { get; set; } = 70;
    public bool KeepFullscreenInWindow { get; set; } = true;
    public List<SkillTimerConfig> Timers { get; set; } = CreateDefaultTimers();
    public List<RecentBookEntry> RecentBooks { get; set; } = [];
    public List<BookmarkEntry> Bookmarks { get; set; } = [];
    public Dictionary<string, string> Hotkeys { get; set; } = HotkeyCatalog.CreateDefaults();

    private static readonly HashSet<string> OAuthPopupHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounts.google.com",
        "accounts.youtube.com",
        "appleid.apple.com",
        "access.line.me",
        "login.live.com",
        "login.microsoftonline.com",
        "www.facebook.com",
        "user.gamer.com.tw",
        "id.gamer.com.tw",
        "auth.gamer.com.tw",
        "id.twitch.tv",
        "passport.twitch.tv",
        "cart.books.com.tw",
        "login.books.com.tw",
        "member.eslite.com",
        "auth.eslite.com"
    };

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MapleGlass");

    private static string LegacySettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebSuperPlayer", "settings.json");

    public static string DefaultSettingsPath => Path.Combine(AppDataDirectory, "settings.json");

    public static string WebView2UserDataDir => Path.Combine(AppDataDirectory, "WebView2");

    public static List<SkillTimerConfig> CreateDefaultTimers() =>
    [
        new SkillTimerConfig { Name = "噴泉/放置", DurationSeconds = 60, AutoLoop = true, Enabled = true },
        new SkillTimerConfig { Name = "小爆發", DurationSeconds = 90, AutoLoop = true, Enabled = true },
        new SkillTimerConfig { Name = "大爆發", DurationSeconds = 180, AutoLoop = true, Enabled = true },
        new SkillTimerConfig { Name = "經驗/加倍", DurationSeconds = 1800, AutoLoop = false, Enabled = true }
    ];

    public static double ClampOpacity(double value) =>
        Math.Clamp(Math.Round(value, 2), MinOpacity, MaxOpacity);

    public static int ClampVolume(int value) => Math.Clamp(value, 0, 100);

    public static AppSettings Load(string? path = null)
    {
        string target = path ?? DefaultSettingsPath;
        if (path is null && !File.Exists(target) && File.Exists(LegacySettingsPath))
            target = LegacySettingsPath;
        try
        {
            if (File.Exists(target))
            {
                using FileStream fs = File.OpenRead(target);
                AppSettings? loaded = JsonSerializer.Deserialize(fs, AppJsonContext.Default.AppSettings);
                if (loaded is not null)
                {
                    loaded.Sanitize();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if the file is unreadable or corrupt.
        }

        var defaults = new AppSettings();
        defaults.Sanitize();
        return defaults;
    }

    public void Save(string? path = null)
    {
        Sanitize();
        string target = path ?? DefaultSettingsPath;
        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = target + ".tmp";
        using (FileStream fs = File.Create(tempPath))
            JsonSerializer.Serialize(fs, this, AppJsonContext.Default.AppSettings);
        File.Move(tempPath, target, overwrite: true);
    }

    public void Sanitize()
    {
        Width = Math.Clamp(Width, 260, 2560);
        Height = Math.Clamp(Height, 160, 1440);
        Opacity = ClampOpacity(Opacity);
        SoundVolume = ClampVolume(SoundVolume);
        if (string.IsNullOrWhiteSpace(LastUrl))
            LastUrl = "https://www.youtube.com";
        Timers ??= CreateDefaultTimers();
        RecentBooks ??= [];
        RecentBooks = RecentBooks
            .Where(b => !string.IsNullOrWhiteSpace(b.FilePath))
            .Take(8)
            .ToList();

        Bookmarks ??= [];
        Bookmarks = Bookmarks
            .Where(b => !string.IsNullOrWhiteSpace(b.Url))
            .Select(b => new BookmarkEntry
            {
                Title = string.IsNullOrWhiteSpace(b.Title) ? DeriveTitleFromUrl(b.Url) : b.Title.Trim(),
                Url = b.Url.Trim()
            })
            .Take(50)
            .ToList();

        Dictionary<string, string> sanitizedHotkeys = HotkeyCatalog.CreateDefaults();
        if (Hotkeys is not null)
        {
            foreach (HotkeyActionDef action in HotkeyCatalog.Actions)
            {
                if (Hotkeys.TryGetValue(action.Id, out string? raw) && HotkeySpec.TryParse(raw, out HotkeySpec parsed))
                    sanitizedHotkeys[action.Id] = parsed.IsEmpty ? "None" : parsed.ToDisplayString();
            }
        }
        Hotkeys = sanitizedHotkeys;
        foreach (SkillTimerConfig t in Timers)
        {
            t.Name = string.IsNullOrWhiteSpace(t.Name) ? "技能" : t.Name.Trim();
            t.DurationSeconds = Math.Clamp(t.DurationSeconds, 5, 86400);
        }
    }

    public static string? NormalizeUrl(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return null;

        string trimmed = rawInput.Trim().Trim('"');
        if (trimmed.Length == 0)
            return null;

        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
            return new Uri(trimmed).AbsoluteUri;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? abs) &&
            (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps || abs.Scheme == Uri.UriSchemeFile))
            return abs.AbsoluteUri;

        bool looksLikeHost = !trimmed.Contains(' ') &&
            (trimmed.Contains('.') || trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase));
        if (looksLikeHost && Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out Uri? withHttps))
            return withHttps.AbsoluteUri;

        return "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(trimmed);
    }

    public static bool IsOAuthPopupUri(string? uriString)
    {
        if (!Uri.TryCreate(uriString, UriKind.Absolute, out Uri? uri))
            return false;
        return OAuthPopupHosts.Contains(uri.Host);
    }

    public void RecordRecentBook(string title, string filePath)
    {
        string full = Path.GetFullPath(filePath);
        RecentBooks.RemoveAll(b => b.FilePath.Equals(full, StringComparison.OrdinalIgnoreCase));
        RecentBooks.Insert(0, new RecentBookEntry { Title = title, FilePath = full });
        if (RecentBooks.Count > 8)
            RecentBooks.RemoveRange(8, RecentBooks.Count - 8);
    }

    public static bool IsBookmarkableUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;
        return !uri.Host.Equals(EbookReader.VirtualHostName, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsBookmarked(string? url)
    {
        string? key = CanonicalBookmarkKey(url);
        if (key is null) return false;
        for (int i = 0; i < Bookmarks.Count; i++)
            if (string.Equals(CanonicalBookmarkKey(Bookmarks[i].Url), key, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public bool ToggleBookmark(string? title, string? url)
    {
        if (!IsBookmarkableUrl(url))
            return false;

        string cleanUrl = url!.Trim();
        string? key = CanonicalBookmarkKey(cleanUrl);
        int idx = Bookmarks.FindIndex(b => string.Equals(CanonicalBookmarkKey(b.Url), key, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            Bookmarks.RemoveAt(idx);
            return false;
        }

        UpsertBookmark(title, cleanUrl);
        return true;
    }

    public void UpsertBookmark(string? title, string url)
    {
        if (!IsBookmarkableUrl(url))
            return;

        string cleanUrl = url.Trim();
        string cleanTitle = string.IsNullOrWhiteSpace(title) ? DeriveTitleFromUrl(cleanUrl) : title.Trim();
        string? key = CanonicalBookmarkKey(cleanUrl);
        Bookmarks.RemoveAll(b => string.Equals(CanonicalBookmarkKey(b.Url), key, StringComparison.OrdinalIgnoreCase));
        Bookmarks.Insert(0, new BookmarkEntry { Title = cleanTitle, Url = cleanUrl });
        if (Bookmarks.Count > 50)
            Bookmarks.RemoveRange(50, Bookmarks.Count - 50);
    }

    public bool RemoveBookmark(string? url)
    {
        string? key = CanonicalBookmarkKey(url);
        if (key is null) return false;
        return Bookmarks.RemoveAll(b => string.Equals(CanonicalBookmarkKey(b.Url), key, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    private static string? CanonicalBookmarkKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return url.Trim().TrimEnd('/');
    }

    public static string DeriveTitleFromUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        return url;
    }
}
