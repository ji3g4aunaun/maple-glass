using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MapleGlass;

public sealed record EbookChapter(string Title, string RelativePath);

public sealed record OpenedEbook(
    string BookId,
    string Title,
    string Format,
    string ServeFolder,
    string EntryRelativePath,
    IReadOnlyList<EbookChapter> Chapters);

public static partial class EbookReader
{
    public const string VirtualHostName = "ebook.local";

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".epub", ".pdf", ".txt", ".md"
    };

    [GeneratedRegex(@"^(第[零一二三四五六七八九十百千萬兩0-9]{1,8}[章回節卷部篇集].{0,40}|Chapter\s+\d+.{0,40}|#{1,3}\s+.{1,60})$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeadingRegex();

    public static bool IsEbookFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string ext = Path.GetExtension(path.Trim().Trim('"'));
        return SupportedExtensions.Contains(ext);
    }

    public static bool IsPdfFile(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetExtension(path.Trim().Trim('"')).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static string DefaultCacheRoot =>
        Path.Combine(AppSettings.AppDataDirectory, "Ebooks");

    public static OpenedEbook OpenBook(string filePath, string? cacheRoot = null)
    {
        string fullPath = Path.GetFullPath(filePath.Trim().Trim('"'));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("找不到電子書檔案。", fullPath);

        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
            throw new NotSupportedException($"不支援的電子書格式：{ext}");

        string root = cacheRoot ?? DefaultCacheRoot;
        string bookId = ComputeBookId(fullPath);

        return ext switch
        {
            ".epub" => OpenEpub(fullPath, bookId, root),
            ".txt" or ".md" => OpenTextOrMarkdown(fullPath, bookId, ext, root),
            ".pdf" => new OpenedEbook(
                bookId,
                Path.GetFileNameWithoutExtension(fullPath),
                "pdf",
                Path.GetDirectoryName(fullPath) ?? root,
                Path.GetFileName(fullPath),
                []),
            _ => throw new NotSupportedException($"不支援的電子書格式：{ext}")
        };
    }

    private static OpenedEbook OpenEpub(string epubPath, string bookId, string cacheRoot)
    {
        string bookDir = Path.Combine(cacheRoot, bookId);
        if (Directory.Exists(bookDir))
            Directory.Delete(bookDir, recursive: true);
        Directory.CreateDirectory(bookDir);

        string bookDirFull = Path.GetFullPath(bookDir);
        if (!bookDirFull.EndsWith(Path.DirectorySeparatorChar))
            bookDirFull += Path.DirectorySeparatorChar;

        using (ZipArchive archive = ZipFile.OpenRead(epubPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string destPath = Path.GetFullPath(Path.Combine(bookDirFull, entry.FullName));
                // Guard against Zip-Slip path traversal in untrusted EPUB archives.
                if (!destPath.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"EPUB 內含非法路徑：{entry.FullName}");

                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);

                entry.ExtractToFile(destPath, overwrite: true);
            }
        }

        string containerPath = Path.Combine(bookDir, "META-INF", "container.xml");
        if (!File.Exists(containerPath))
            throw new InvalidDataException("EPUB 缺少 META-INF/container.xml。");

        XDocument containerDoc = XDocument.Load(containerPath);
        string? opfRel = containerDoc
            .Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "rootfile")
            ?.Attribute("full-path")?.Value;

        if (string.IsNullOrWhiteSpace(opfRel))
            throw new InvalidDataException("無法從 container.xml 找到 OPF 路徑。");

        string opfPath = Path.GetFullPath(Path.Combine(bookDirFull, opfRel));
        if (!opfPath.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(opfPath))
            throw new InvalidDataException("OPF 檔案路徑無效或不存在。");

        string opfDir = Path.GetDirectoryName(opfPath) ?? bookDir;
        XDocument opfDoc = XDocument.Load(opfPath);

        string title = opfDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim()
            ?? Path.GetFileNameWithoutExtension(epubPath);
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(epubPath);

        Dictionary<string, (string Href, string MediaType, string Properties)> manifest = new(StringComparer.OrdinalIgnoreCase);
        foreach (XElement item in opfDoc.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            string? id = item.Attribute("id")?.Value;
            string? href = item.Attribute("href")?.Value;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(href))
                continue;
            manifest[id] = (
                Uri.UnescapeDataString(href),
                item.Attribute("media-type")?.Value ?? "",
                item.Attribute("properties")?.Value ?? "");
        }

        Dictionary<string, string> tocLabels = ExtractTocLabels(bookDirFull, opfDir, manifest);

        List<EbookChapter> chapters = [];
        int idx = 0;
        foreach (XElement itemRef in opfDoc.Descendants().Where(e => e.Name.LocalName == "itemref"))
        {
            string? idref = itemRef.Attribute("idref")?.Value;
            if (string.IsNullOrWhiteSpace(idref) || !manifest.TryGetValue(idref, out var item))
                continue;

            string absChapter = Path.GetFullPath(Path.Combine(opfDir, item.Href));
            if (!absChapter.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(absChapter))
                continue;

            string relFromRoot = Path.GetRelativePath(bookDir, absChapter).Replace('\\', '/');
            idx++;
            string label = tocLabels.TryGetValue(relFromRoot, out string? tocTitle)
                ? tocTitle
                : $"第 {idx} 節";
            chapters.Add(new EbookChapter(label, relFromRoot));
        }

        if (chapters.Count == 0)
            throw new InvalidDataException("EPUB 中沒有可閱讀的章節內容。");

        WriteReaderShell(bookDir, bookId, title, chapters);
        return new OpenedEbook(bookId, title, "epub", bookDir, "__reader.html", chapters);
    }

    private static Dictionary<string, string> ExtractTocLabels(
        string bookDirFull,
        string opfDir,
        Dictionary<string, (string Href, string MediaType, string Properties)> manifest)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Try EPUB 3 nav document first, then EPUB 2 NCX.
        var navItem = manifest.Values.FirstOrDefault(m =>
            m.Properties.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("nav", StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(navItem.Href))
        {
            string navPath = Path.GetFullPath(Path.Combine(opfDir, navItem.Href));
            if (navPath.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase) && File.Exists(navPath))
            {
                try
                {
                    XDocument navDoc = XDocument.Load(navPath);
                    string navDir = Path.GetDirectoryName(navPath) ?? opfDir;
                    foreach (XElement a in navDoc.Descendants().Where(e => e.Name.LocalName == "a"))
                    {
                        string? href = a.Attribute("href")?.Value;
                        string text = a.Value.Trim();
                        if (string.IsNullOrWhiteSpace(href) || string.IsNullOrWhiteSpace(text))
                            continue;
                        string cleanHref = Uri.UnescapeDataString(href.Split('#')[0]);
                        if (string.IsNullOrWhiteSpace(cleanHref))
                            continue;
                        string abs = Path.GetFullPath(Path.Combine(navDir, cleanHref));
                        if (abs.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase))
                        {
                            string rel = Path.GetRelativePath(bookDirFull, abs).Replace('\\', '/');
                            labels.TryAdd(rel, text);
                        }
                    }
                }
                catch { /* ignore malformed nav */ }
            }
        }

        var ncxItem = manifest.Values.FirstOrDefault(m =>
            m.MediaType.Contains("dtbncx", StringComparison.OrdinalIgnoreCase) ||
            m.Href.EndsWith(".ncx", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(ncxItem.Href))
        {
            string ncxPath = Path.GetFullPath(Path.Combine(opfDir, ncxItem.Href));
            if (ncxPath.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase) && File.Exists(ncxPath))
            {
                try
                {
                    XDocument ncxDoc = XDocument.Load(ncxPath);
                    string ncxDir = Path.GetDirectoryName(ncxPath) ?? opfDir;
                    foreach (XElement navPoint in ncxDoc.Descendants().Where(e => e.Name.LocalName == "navPoint"))
                    {
                        string? text = navPoint.Descendants().FirstOrDefault(e => e.Name.LocalName == "text")?.Value?.Trim();
                        string? src = navPoint.Elements().FirstOrDefault(e => e.Name.LocalName == "content")?.Attribute("src")?.Value;
                        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(src))
                            continue;
                        string cleanSrc = Uri.UnescapeDataString(src.Split('#')[0]);
                        string abs = Path.GetFullPath(Path.Combine(ncxDir, cleanSrc));
                        if (abs.StartsWith(bookDirFull, StringComparison.OrdinalIgnoreCase))
                        {
                            string rel = Path.GetRelativePath(bookDirFull, abs).Replace('\\', '/');
                            labels.TryAdd(rel, text);
                        }
                    }
                }
                catch { /* ignore malformed ncx */ }
            }
        }

        return labels;
    }

    private static OpenedEbook OpenTextOrMarkdown(string filePath, string bookId, string ext, string cacheRoot)
    {
        string bookDir = Path.Combine(cacheRoot, bookId);
        if (Directory.Exists(bookDir))
            Directory.Delete(bookDir, recursive: true);
        Directory.CreateDirectory(bookDir);

        string title = Path.GetFileNameWithoutExtension(filePath);
        string content = ReadTextWithSmartEncoding(filePath);
        List<(string Heading, List<string> Lines)> sections = SplitIntoChapters(content, title);

        List<EbookChapter> chapters = [];
        for (int i = 0; i < sections.Count; i++)
        {
            string rel = $"ch_{i + 1:D4}.html";
            string html = BuildChapterHtml(sections[i].Heading, sections[i].Lines, isMarkdown: ext == ".md");
            File.WriteAllText(Path.Combine(bookDir, rel), html, Encoding.UTF8);
            chapters.Add(new EbookChapter(sections[i].Heading, rel));
        }

        WriteReaderShell(bookDir, bookId, title, chapters);
        return new OpenedEbook(bookId, title, ext.TrimStart('.'), bookDir, "__reader.html", chapters);
    }

    private static string ReadTextWithSmartEncoding(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Fallback for legacy non-UTF8 text files without crashing.
            return Encoding.Default.GetString(bytes);
        }
    }

    public static List<(string Heading, List<string> Lines)> SplitIntoChapters(string text, string defaultTitle)
    {
        string[] rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sections = new List<(string Heading, List<string> Lines)>();
        string currentHeading = defaultTitle;
        var currentLines = new List<string>();
        bool foundExplicitHeading = false;

        foreach (string line in rawLines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0 && ChapterHeadingRegex().IsMatch(trimmed))
            {
                if (currentLines.Any(l => !string.IsNullOrWhiteSpace(l)))
                    sections.Add((currentHeading, currentLines));

                currentHeading = trimmed.TrimStart('#', ' ');
                currentLines = [];
                foundExplicitHeading = true;
            }
            else
            {
                currentLines.Add(line);
            }
        }

        if (currentLines.Count > 0 || sections.Count == 0)
            sections.Add((currentHeading, currentLines));

        // If a very long TXT has no chapter headers, split into ~12k-char pages for snappy rendering.
        if (!foundExplicitHeading && sections.Count == 1 && text.Length > 14000)
        {
            List<string> allLines = sections[0].Lines;
            sections.Clear();
            var chunk = new List<string>();
            int charCount = 0;
            int part = 1;
            foreach (string line in allLines)
            {
                chunk.Add(line);
                charCount += line.Length + 1;
                if (charCount >= 12000 && string.IsNullOrWhiteSpace(line))
                {
                    sections.Add(($"第 {part++} 頁", chunk));
                    chunk = [];
                    charCount = 0;
                }
            }
            if (chunk.Count > 0)
                sections.Add(($"第 {part} 頁", chunk));
        }

        return sections;
    }

    private static string BuildChapterHtml(string heading, List<string> lines, bool isMarkdown)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"zh-Hant\"><head><meta charset=\"utf-8\"><title>");
        sb.Append(WebUtility.HtmlEncode(heading));
        sb.Append("</title></head><body><h1>");
        sb.Append(WebUtility.HtmlEncode(heading));
        sb.Append("</h1>");

        bool inCodeBlock = false;
        foreach (string raw in lines)
        {
            if (isMarkdown && raw.TrimStart().StartsWith("```"))
            {
                sb.Append(inCodeBlock ? "</code></pre>" : "<pre><code>");
                inCodeBlock = !inCodeBlock;
                continue;
            }
            if (inCodeBlock)
            {
                sb.Append(WebUtility.HtmlEncode(raw)).Append('\n');
                continue;
            }

            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
                continue;

            if (isMarkdown && trimmed.StartsWith("### "))
                sb.Append("<h3>").Append(WebUtility.HtmlEncode(trimmed[4..])).Append("</h3>");
            else if (isMarkdown && trimmed.StartsWith("## "))
                sb.Append("<h2>").Append(WebUtility.HtmlEncode(trimmed[3..])).Append("</h2>");
            else if (isMarkdown && trimmed.StartsWith("# "))
                sb.Append("<h1>").Append(WebUtility.HtmlEncode(trimmed[2..])).Append("</h1>");
            else if (isMarkdown && (trimmed.StartsWith("- ") || trimmed.StartsWith("* ")))
                sb.Append("<p class=\"li\">• ").Append(WebUtility.HtmlEncode(trimmed[2..])).Append("</p>");
            else
                sb.Append("<p>").Append(WebUtility.HtmlEncode(trimmed)).Append("</p>");
        }
        if (inCodeBlock)
            sb.Append("</code></pre>");

        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static void WriteReaderShell(string bookDir, string bookId, string title, List<EbookChapter> chapters)
    {
        string chaptersJson = JsonSerializer.Serialize(chapters.Select(c => new { title = c.Title, path = c.RelativePath }));
        string safeTitle = WebUtility.HtmlEncode(title);
        string safeBookId = JsonSerializer.Serialize(bookId);

        string html = $$"""
<!doctype html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8">
<title>{{safeTitle}}</title>
<style>
  :root {
    --bg: #0e1116; --bar: #14181f; --ctrl: #1c212b; --hover: #272e3b;
    --border: #262d3a; --text: #e2e8f0; --muted: #8b949e; --accent: #3b82f6;
  }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; width: 100%; height: 100%; overflow: hidden;
    background: var(--bg); color: var(--text); font-family: "Microsoft JhengHei UI", "Segoe UI", sans-serif; }
  .shell { display: flex; flex-direction: column; width: 100%; height: 100%; }
  .bar { display: flex; align-items: center; gap: 6px; padding: 6px 10px; background: var(--bar);
    border-bottom: 1px solid var(--border); flex-shrink: 0; font-size: 12px; user-select: none; }
  .title { font-weight: 600; color: var(--text); white-space: nowrap; overflow: hidden;
    text-overflow: ellipsis; max-width: 150px; }
  select, button { background: var(--ctrl); color: var(--text); border: 1px solid var(--border);
    border-radius: 6px; padding: 3px 8px; font-size: 12px; cursor: pointer; font-family: inherit; }
  button:hover, select:hover { background: var(--hover); }
  button.active { background: #1a2c4a; border-color: var(--accent); color: #e8edf4; }
  select { max-width: 200px; flex: 1 1 110px; min-width: 80px; }
  .spacer { flex: 1; }
  .meta { color: var(--muted); font-family: Consolas, monospace; font-size: 11px; white-space: nowrap; }
  iframe { flex: 1; width: 100%; border: none; background: var(--bg); }
</style>
</head>
<body>
<div class="shell">
  <div class="bar">
    <span class="title" title="{{safeTitle}}">{{safeTitle}}</span>
    <button id="prevBtn" title="上一章 (←)">‹</button>
    <select id="chapSel" title="選擇章節"></select>
    <button id="nextBtn" title="下一章 (→)">›</button>
    <span class="spacer"></span>
    <button id="fontDown" title="縮小字體">A-</button>
    <button id="fontUp" title="放大字體">A+</button>
    <button id="dirBtn" title="切換橫排 / 直排">橫排</button>
    <button id="themeBtn" title="切換暗黑 / 暖暗 / 紙白">暗黑</button>
    <span class="meta" id="progTxt">1/1</span>
  </div>
  <iframe id="frame"></iframe>
</div>
<script>
const BOOK_ID = {{safeBookId}};
const CHAPTERS = {{chaptersJson}};
const STATE_KEY = 'wsp_ebook_state_' + BOOK_ID;
const PREF_KEY = 'wsp_ebook_prefs_v1';

const THEMES = [
  { name: '暗黑', bg: '#0e1116', fg: '#dce3ec', link: '#60a5fa', code: '#161b22' },
  { name: '暖暗', bg: '#181512', fg: '#dfd6c7', link: '#f59e0b', code: '#221e19' },
  { name: '紙白', bg: '#f5f2eb', fg: '#1f2328', link: '#2563eb', code: '#ebe6dc' }
];

let prefs = Object.assign({ fontSize: 18, themeIdx: 0, vertical: false },
  JSON.parse(localStorage.getItem(PREF_KEY) || '{}'));
let state = Object.assign({ chapter: 0, scrollRatio: 0 },
  JSON.parse(localStorage.getItem(STATE_KEY) || '{}'));

const frame = document.getElementById('frame');
const chapSel = document.getElementById('chapSel');
const progTxt = document.getElementById('progTxt');
const dirBtn = document.getElementById('dirBtn');
const themeBtn = document.getElementById('themeBtn');

CHAPTERS.forEach((c, i) => {
  const opt = document.createElement('option');
  opt.value = i;
  opt.textContent = c.title;
  chapSel.appendChild(opt);
});

function savePrefs() { localStorage.setItem(PREF_KEY, JSON.stringify(prefs)); }
function saveState() { localStorage.setItem(STATE_KEY, JSON.stringify(state)); }

function applyFrameStyle() {
  const t = THEMES[prefs.themeIdx % THEMES.length];
  themeBtn.textContent = t.name;
  dirBtn.textContent = prefs.vertical ? '直排' : '橫排';
  dirBtn.classList.toggle('active', prefs.vertical);
  frame.style.background = t.bg;

  const doc = frame.contentDocument;
  if (!doc || !doc.head) return;

  let style = doc.getElementById('__wsp_reader_style');
  if (!style) {
    style = doc.createElement('style');
    style.id = '__wsp_reader_style';
    doc.head.appendChild(style);
  }
  const writingCss = prefs.vertical
    ? 'writing-mode: vertical-rl; -webkit-writing-mode: vertical-rl; height: calc(100vh - 36px); max-width: none; padding: 18px 28px;'
    : 'writing-mode: horizontal-tb; max-width: 760px; margin: 0 auto; padding: 20px 26px 64px;';
  style.textContent = `
    html, body {
      background: ${t.bg} !important;
      color: ${t.fg} !important;
      font-family: "Microsoft JhengHei UI", "Noto Sans TC", "Segoe UI", sans-serif !important;
      font-size: ${prefs.fontSize}px !important;
      line-height: 1.85 !important;
      letter-spacing: 0.02em;
      ${writingCss}
    }
    p, div, span, li, h1, h2, h3, h4 { color: inherit !important; background-color: transparent !important; }
    h1, h2, h3 { line-height: 1.4 !important; margin: 0.9em 0 0.6em !important; font-weight: 700 !important; }
    p { margin: 0.65em 0 !important; text-indent: ${prefs.vertical ? '1em' : '0'}; }
    a { color: ${t.link} !important; }
    img, svg { max-width: 100% !important; max-height: 85vh !important; height: auto !important; border-radius: 4px; }
    pre, code { background: ${t.code} !important; border-radius: 6px; font-family: Consolas, monospace !important; font-size: 0.88em !important; }
    pre { padding: 12px 14px; overflow-x: auto; }
    ::-webkit-scrollbar { width: 7px; height: 7px; }
    ::-webkit-scrollbar-thumb { background: #333c4d; border-radius: 4px; }
    ::-webkit-scrollbar-track { background: transparent; }
  `;
}

let pendingRestoreRatio = null;

function loadChapter(index, restoreRatio) {
  const clamped = Math.max(0, Math.min(CHAPTERS.length - 1, index));
  state.chapter = clamped;
  pendingRestoreRatio = restoreRatio ?? 0;
  chapSel.value = clamped;
  progTxt.textContent = (clamped + 1) + '/' + CHAPTERS.length;
  frame.src = encodeURI(CHAPTERS[clamped].path);
  saveState();
}

frame.addEventListener('load', () => {
  applyFrameStyle();
  const win = frame.contentWindow;
  const doc = frame.contentDocument;
  if (!win || !doc) return;

  if (pendingRestoreRatio && pendingRestoreRatio > 0) {
    const maxScroll = Math.max(1, doc.documentElement.scrollHeight - win.innerHeight);
    win.scrollTo(0, Math.round(maxScroll * pendingRestoreRatio));
  }
  pendingRestoreRatio = null;

  let scrollTimer = null;
  win.addEventListener('scroll', () => {
    clearTimeout(scrollTimer);
    scrollTimer = setTimeout(() => {
      const maxScroll = Math.max(1, doc.documentElement.scrollHeight - win.innerHeight);
      state.scrollRatio = Math.max(0, Math.min(1, win.scrollY / maxScroll));
      saveState();
    }, 250);
  });

  win.addEventListener('keydown', onKeyDown);
  win.addEventListener('wheel', (e) => {
    if (prefs.vertical && Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
      e.preventDefault();
      win.scrollBy(-e.deltaY, 0);
    }
  }, { passive: false });
});

function onKeyDown(e) {
  if (e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'SELECT')) return;
  if (e.key === 'ArrowLeft') { e.preventDefault(); loadChapter(state.chapter - 1, 0); }
  else if (e.key === 'ArrowRight') { e.preventDefault(); loadChapter(state.chapter + 1, 0); }
}

document.addEventListener('keydown', onKeyDown);
chapSel.addEventListener('change', () => loadChapter(parseInt(chapSel.value, 10), 0));
document.getElementById('prevBtn').addEventListener('click', () => loadChapter(state.chapter - 1, 0));
document.getElementById('nextBtn').addEventListener('click', () => loadChapter(state.chapter + 1, 0));
document.getElementById('fontDown').addEventListener('click', () => {
  prefs.fontSize = Math.max(12, prefs.fontSize - 2); savePrefs(); applyFrameStyle();
});
document.getElementById('fontUp').addEventListener('click', () => {
  prefs.fontSize = Math.min(32, prefs.fontSize + 2); savePrefs(); applyFrameStyle();
});
dirBtn.addEventListener('click', () => {
  prefs.vertical = !prefs.vertical; savePrefs(); applyFrameStyle();
});
themeBtn.addEventListener('click', () => {
  prefs.themeIdx = (prefs.themeIdx + 1) % THEMES.length; savePrefs(); applyFrameStyle();
});

loadChapter(state.chapter || 0, state.scrollRatio || 0);
</script>
</body>
</html>
""";

        File.WriteAllText(Path.Combine(bookDir, "__reader.html"), html, Encoding.UTF8);
    }

    private static string ComputeBookId(string fullPath)
    {
        var fi = new FileInfo(fullPath);
        string signature = $"{fullPath.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(signature));
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }
}
