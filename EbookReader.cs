using System.Buffers;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MapleGlass;

public sealed record EbookChapter(string Title, string RelativePath);

internal readonly record struct TextChapterSpan(string Title, long ByteOffset, int ByteLength);

public sealed class OpenedEbook
{
    public string BookId { get; }
    public string Title { get; }
    public string Format { get; }
    public string SourcePath { get; }
    public string EntryRelativePath { get; }
    public IReadOnlyList<EbookChapter> Chapters { get; }

    private readonly byte[] _readerHtmlBytes;
    private readonly Dictionary<string, string>? _epubEntryMap;
    private readonly List<TextChapterSpan>? _textSpans;
    private readonly Encoding? _textEncoding;
    private readonly bool _isMarkdown;

    internal OpenedEbook(
        string bookId,
        string title,
        string format,
        string sourcePath,
        string entryRelativePath,
        IReadOnlyList<EbookChapter> chapters,
        byte[] readerHtmlBytes,
        Dictionary<string, string>? epubEntryMap = null,
        List<TextChapterSpan>? textSpans = null,
        Encoding? textEncoding = null,
        bool isMarkdown = false)
    {
        BookId = bookId;
        Title = title;
        Format = format;
        SourcePath = sourcePath;
        EntryRelativePath = entryRelativePath;
        Chapters = chapters;
        _readerHtmlBytes = readerHtmlBytes;
        _epubEntryMap = epubEntryMap;
        _textSpans = textSpans;
        _textEncoding = textEncoding;
        _isMarkdown = isMarkdown;
    }

    /// <summary>
    /// Reads a virtual book resource on demand directly from the source archive or indexed byte range,
    /// using zero disk cache and holding no persistent OS file handles.
    /// </summary>
    public bool TryReadResource(string relativePath, out byte[] bytes, out string contentType)
    {
        bytes = Array.Empty<byte>();
        contentType = "application/octet-stream";

        string clean = Uri.UnescapeDataString(relativePath.Split('?', '#')[0]).TrimStart('/');
        if (clean.Length == 0 || clean.Equals(EntryRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            bytes = _readerHtmlBytes;
            contentType = "text/html; charset=utf-8";
            return true;
        }

        if (!EbookReader.TryNormalizeArchivePath(clean, out string normalized))
            return false;

        if (_epubEntryMap is not null)
        {
            if (!_epubEntryMap.TryGetValue(normalized, out string? actualEntry))
                return false;

            using var fs = new FileStream(SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            ZipArchiveEntry? entry = zip.GetEntry(actualEntry);
            if (entry is null)
                return false;

            using Stream src = entry.Open();
            int capacity = entry.Length is > 0 and <= int.MaxValue ? (int)entry.Length : 4096;
            using var ms = new MemoryStream(capacity);
            src.CopyTo(ms);
            bytes = ms.ToArray();
            contentType = GetMimeType(normalized);
            return true;
        }

        if (_textSpans is not null && _textEncoding is not null &&
            normalized.StartsWith("ch_", StringComparison.OrdinalIgnoreCase) &&
            normalized.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(normalized.AsSpan(3, normalized.Length - 8), out int oneBased) &&
            oneBased >= 1 && oneBased <= _textSpans.Count)
        {
            TextChapterSpan span = _textSpans[oneBased - 1];
            string chapterText = ReadSpanText(SourcePath, span.ByteOffset, span.ByteLength, _textEncoding);
            string html = EbookReader.BuildChapterHtml(span.Title, chapterText, _isMarkdown);
            bytes = Encoding.UTF8.GetBytes(html);
            contentType = "text/html; charset=utf-8";
            return true;
        }

        return false;
    }

    private static string ReadSpanText(string path, long offset, int length, Encoding encoding)
    {
        if (length <= 0)
            return string.Empty;

        byte[] rented = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(offset, SeekOrigin.Begin);
            int readTotal = 0;
            while (readTotal < length)
            {
                int n = fs.Read(rented, readTotal, length - readTotal);
                if (n <= 0) break;
                readTotal += n;
            }
            return encoding.GetString(rented, 0, readTotal);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".xhtml" or ".html" or ".htm" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "application/javascript; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".xml" or ".ncx" or ".opf" => "application/xml; charset=utf-8",
        _ => "application/octet-stream"
    };
}

public static partial class EbookReader
{
    public const string VirtualHostName = "ebook.local";

    private const int MaxCachedBooks = 8;
    private static readonly object CacheLock = new();
    private static readonly LinkedList<(string BookId, OpenedEbook Book)> BookCache = new();

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".epub", ".pdf", ".txt", ".md"
    };

    [GeneratedRegex(@"^(第[零一二三四五六七八九十百千萬兩0-9]{1,8}[章回節卷部篇集].{0,40}|Chapter\s+\d+.{0,40}|#{1,3}\s+.{1,60})$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeadingRegex();

    // Lightweight compiled XML extractors avoid loading System.Private.Xml.dll (~7.4 MB) just to read 3 tiny EPUB manifests.
    [GeneratedRegex(@"<(?:[A-Za-z0-9_-]+:)?rootfile\b[^>]*\bfull-path\s*=\s*(?:""([^""]+)""|'([^']+)')", RegexOptions.IgnoreCase)]
    private static partial Regex RootfilePathRegex();

    [GeneratedRegex(@"<(?:[A-Za-z0-9_-]+:)?title\b[^>]*>([^<]+)</(?:[A-Za-z0-9_-]+:)?title>", RegexOptions.IgnoreCase)]
    private static partial Regex OpfTitleRegex();

    [GeneratedRegex(@"<(?:[A-Za-z0-9_-]+:)?item\b([^>]+?)/?>", RegexOptions.IgnoreCase)]
    private static partial Regex OpfItemTagRegex();

    [GeneratedRegex(@"<(?:[A-Za-z0-9_-]+:)?itemref\b[^>]*\bidref\s*=\s*(?:""([^""]+)""|'([^']+)')", RegexOptions.IgnoreCase)]
    private static partial Regex OpfItemRefRegex();

    [GeneratedRegex(@"\b([A-Za-z0-9_-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex XmlAttrRegex();

    [GeneratedRegex(@"<(?:[A-Za-z0-9_-]+:)?a\b[^>]*\bhref\s*=\s*(?:""([^""]+)""|'([^']+)')[^>]*>(.*?)</(?:[A-Za-z0-9_-]+:)?a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NavLinkRegex();

    [GeneratedRegex(@"<(?:[A-Za-z0-9_-]+:)?navPoint\b[^>]*>.*?<(?:[A-Za-z0-9_-]+:)?text\b[^>]*>(.*?)</(?:[A-Za-z0-9_-]+:)?text>.*?<(?:[A-Za-z0-9_-]+:)?content\b[^>]*\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)')", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NcxNavPointRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex StripHtmlTagsRegex();

    public static bool IsEbookFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string ext = Path.GetExtension(path.Trim().Trim('"'));
        return SupportedExtensions.Contains(ext);
    }

    public static bool IsAcsmFile(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetExtension(path.Trim().Trim('"')).Equals(".acsm", StringComparison.OrdinalIgnoreCase);

    public static OpenedEbook OpenBook(string filePath, string? _unusedCacheRoot = null)
    {
        string fullPath = Path.GetFullPath(filePath.Trim().Trim('"'));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("找不到電子書檔案。", fullPath);

        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
            throw new NotSupportedException($"不支援的電子書格式：{ext}");

        string bookId = ComputeBookId(fullPath);

        lock (CacheLock)
        {
            for (var node = BookCache.First; node is not null; node = node.Next)
            {
                if (node.Value.BookId == bookId)
                {
                    BookCache.Remove(node);
                    BookCache.AddFirst(node);
                    return node.Value.Book;
                }
            }
        }

        OpenedEbook opened = ext switch
        {
            ".epub" => OpenEpub(fullPath, bookId),
            ".txt" or ".md" => OpenTextOrMarkdown(fullPath, bookId, ext),
            ".pdf" => new OpenedEbook(
                bookId,
                Path.GetFileNameWithoutExtension(fullPath),
                "pdf",
                fullPath,
                Path.GetFileName(fullPath),
                [],
                Array.Empty<byte>()),
            _ => throw new NotSupportedException($"不支援的電子書格式：{ext}")
        };

        lock (CacheLock)
        {
            BookCache.AddFirst((bookId, opened));
            while (BookCache.Count > MaxCachedBooks)
                BookCache.RemoveLast();
        }

        return opened;
    }

    private static OpenedEbook OpenEpub(string epubPath, string bookId)
    {
        using var fs = new FileStream(epubPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

        var entryMap = new Dictionary<string, string>(archive.Entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            // Validate every entry against path traversal (Zip-Slip) upfront.
            if (!TryNormalizeArchivePath(entry.FullName, out string norm))
                throw new InvalidDataException($"EPUB 內含非法路徑：{entry.FullName}");

            if (norm.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                continue;

            entryMap[norm] = entry.FullName;
        }

        if (!entryMap.TryGetValue("META-INF/container.xml", out string? containerEntryName))
            throw new InvalidDataException("EPUB 缺少 META-INF/container.xml。");

        // Detect content DRM (Adobe Adept / XML-Enc AES) while allowing harmless EPUB font obfuscation.
        if (entryMap.TryGetValue("META-INF/encryption.xml", out string? encEntryName))
        {
            string encXml = ReadEntryText(archive.GetEntry(encEntryName)!);
            if (encXml.Contains("ns.adobe.com/adept", StringComparison.OrdinalIgnoreCase) ||
                encXml.Contains("xmlenc#aes", StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException(
                    "此 EPUB 含有 DRM 數位版權加密保護，無法由第三方本機閱讀器直接開啟。\n\n" +
                    "建議改從上方「書庫」直接開啟購買平台的官方網頁閱讀器（如博客來／誠品）登入閱讀。");
            }
        }

        string containerXml = ReadEntryText(archive.GetEntry(containerEntryName)!);
        Match rfMatch = RootfilePathRegex().Match(containerXml);
        string? opfRel = rfMatch.Success
            ? WebUtility.HtmlDecode(rfMatch.Groups[1].Success ? rfMatch.Groups[1].Value : rfMatch.Groups[2].Value)
            : null;

        if (string.IsNullOrWhiteSpace(opfRel) ||
            !TryNormalizeArchivePath(opfRel, out string opfNorm) ||
            !entryMap.TryGetValue(opfNorm, out string? opfEntryName))
            throw new InvalidDataException("OPF 檔案路徑無效或不存在。");

        string opfDir = GetArchiveDirectory(opfNorm);
        string opfXml = ReadEntryText(archive.GetEntry(opfEntryName)!);

        Match titleMatch = OpfTitleRegex().Match(opfXml);
        string title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : "";
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(epubPath);

        var manifest = new Dictionary<string, (string Href, string MediaType, string Properties)>(StringComparer.OrdinalIgnoreCase);
        foreach (Match itemMatch in OpfItemTagRegex().Matches(opfXml))
        {
            string? id = null, href = null, mediaType = "", props = "";
            foreach (Match attr in XmlAttrRegex().Matches(itemMatch.Groups[1].Value))
            {
                string attrName = attr.Groups[1].Value;
                string attrVal = attr.Groups[2].Success ? attr.Groups[2].Value : attr.Groups[3].Value;
                if (attrName.Equals("id", StringComparison.OrdinalIgnoreCase)) id = attrVal;
                else if (attrName.Equals("href", StringComparison.OrdinalIgnoreCase)) href = Uri.UnescapeDataString(WebUtility.HtmlDecode(attrVal));
                else if (attrName.Equals("media-type", StringComparison.OrdinalIgnoreCase)) mediaType = attrVal;
                else if (attrName.Equals("properties", StringComparison.OrdinalIgnoreCase)) props = attrVal;
            }
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(href))
                manifest[id] = (href, mediaType, props);
        }

        Dictionary<string, string> tocLabels = ExtractTocLabels(archive, entryMap, opfDir, manifest);

        var chapters = new List<EbookChapter>();
        int idx = 0;
        foreach (Match refMatch in OpfItemRefRegex().Matches(opfXml))
        {
            string idref = refMatch.Groups[1].Success ? refMatch.Groups[1].Value : refMatch.Groups[2].Value;
            if (!manifest.TryGetValue(idref, out var item))
                continue;
            if (!TryResolveRelative(opfDir, item.Href, out string chNorm) || !entryMap.ContainsKey(chNorm))
                continue;

            idx++;
            string label = tocLabels.TryGetValue(chNorm, out string? tocTitle) ? tocTitle : $"第 {idx} 節";
            chapters.Add(new EbookChapter(label, chNorm));
        }

        if (chapters.Count == 0)
            throw new InvalidDataException("EPUB 中沒有可閱讀的章節內容。");

        byte[] readerBytes = BuildReaderShellBytes(bookId, title, chapters);
        return new OpenedEbook(bookId, title, "epub", epubPath, "__reader.html", chapters, readerBytes, epubEntryMap: entryMap);
    }

    private static Dictionary<string, string> ExtractTocLabels(
        ZipArchive archive,
        Dictionary<string, string> entryMap,
        string opfDir,
        Dictionary<string, (string Href, string MediaType, string Properties)> manifest)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in manifest.Values)
        {
            bool isNav = item.Properties.Contains("nav", StringComparison.OrdinalIgnoreCase);
            bool isNcx = item.MediaType.Contains("dtbncx", StringComparison.OrdinalIgnoreCase) ||
                         item.Href.EndsWith(".ncx", StringComparison.OrdinalIgnoreCase);
            if (!isNav && !isNcx)
                continue;

            if (!TryResolveRelative(opfDir, item.Href, out string tocNorm) ||
                !entryMap.TryGetValue(tocNorm, out string? tocEntryName))
                continue;

            string tocDir = GetArchiveDirectory(tocNorm);
            string tocText = ReadEntryText(archive.GetEntry(tocEntryName)!);

            if (isNav)
            {
                foreach (Match m in NavLinkRegex().Matches(tocText))
                {
                    string href = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
                    string text = WebUtility.HtmlDecode(StripHtmlTagsRegex().Replace(m.Groups[3].Value, "")).Trim();
                    if (string.IsNullOrWhiteSpace(href) || string.IsNullOrWhiteSpace(text))
                        continue;
                    string cleanHref = Uri.UnescapeDataString(href.Split('#')[0]);
                    if (TryResolveRelative(tocDir, cleanHref, out string targetNorm))
                        labels.TryAdd(targetNorm, text);
                }
            }
            else
            {
                foreach (Match m in NcxNavPointRegex().Matches(tocText))
                {
                    string text = WebUtility.HtmlDecode(StripHtmlTagsRegex().Replace(m.Groups[1].Value, "")).Trim();
                    string src = WebUtility.HtmlDecode(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                    if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(text))
                        continue;
                    string cleanSrc = Uri.UnescapeDataString(src.Split('#')[0]);
                    if (TryResolveRelative(tocDir, cleanSrc, out string targetNorm))
                        labels.TryAdd(targetNorm, text);
                }
            }
        }

        return labels;
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using var sr = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd();
    }

    private static OpenedEbook OpenTextOrMarkdown(string filePath, string bookId, string ext)
    {
        string title = Path.GetFileNameWithoutExtension(filePath);
        (Encoding encoding, int bomLength) = DetectTextEncoding(filePath);
        List<TextChapterSpan> spans = IndexTextChapters(filePath, title, encoding, bomLength);

        var chapters = new List<EbookChapter>(spans.Count);
        for (int i = 0; i < spans.Count; i++)
            chapters.Add(new EbookChapter(spans[i].Title, $"ch_{i + 1:D4}.html"));

        byte[] readerBytes = BuildReaderShellBytes(bookId, title, chapters);
        return new OpenedEbook(
            bookId,
            title,
            ext.TrimStart('.'),
            filePath,
            "__reader.html",
            chapters,
            readerBytes,
            textSpans: spans,
            textEncoding: encoding,
            isMarkdown: ext == ".md");
    }

    private static (Encoding Encoding, int BomLength) DetectTextEncoding(string filePath)
    {
        Span<byte> sample = stackalloc byte[4096];
        int read;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            read = fs.Read(sample);

        if (read >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
            return (new UTF8Encoding(false, false), 3);
        if (read >= 2 && sample[0] == 0xFF && sample[1] == 0xFE)
            return (Encoding.Unicode, 2);
        if (read >= 2 && sample[0] == 0xFE && sample[1] == 0xFF)
            return (Encoding.BigEndianUnicode, 2);

        int validLen = read;
        while (validLen > 0 && (sample[validLen - 1] & 0xC0) == 0x80)
            validLen--;
        if (validLen > 0 && sample[validLen - 1] >= 0xC0)
            validLen--;

        try
        {
            _ = new UTF8Encoding(false, true).GetCharCount(sample[..validLen]);
            return (new UTF8Encoding(false, false), 0);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Default, 0);
        }
    }

    /// <summary>
    /// SIMD-accelerated single-pass byte-offset chapter indexer: uses Span.IndexOf('\n')
    /// and first-byte pre-filtering so >99% of prose lines allocate zero strings and skip regex.
    /// </summary>
    private static List<TextChapterSpan> IndexTextChapters(string filePath, string defaultTitle, Encoding encoding, int bomLength)
    {
        var spans = new List<TextChapterSpan>();
        long fileLength;

        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536))
        {
            fileLength = fs.Length;
            fs.Seek(bomLength, SeekOrigin.Begin);

            bool isUtf16 = encoding.CodePage is 1200 or 1201;
            if (isUtf16)
            {
                long bodyLen = Math.Max(0, fileLength - bomLength);
                const int chunkBytes = 32768;
                if (bodyLen <= chunkBytes)
                {
                    spans.Add(new TextChapterSpan(defaultTitle, bomLength, (int)bodyLen));
                }
                else
                {
                    int part = 1;
                    for (long pos = bomLength; pos < fileLength; pos += chunkBytes)
                    {
                        int len = (int)Math.Min(chunkBytes, fileLength - pos);
                        if ((len & 1) == 1 && pos + len < fileLength) len--;
                        spans.Add(new TextChapterSpan($"第 {part++} 頁", pos, len));
                    }
                }
                return spans;
            }

            bool isUtf8 = encoding.CodePage == 65001;
            byte[] buf = ArrayPool<byte>.Shared.Rent(65536);
            byte[] carry = new byte[192];
            int carryLen = 0;
            bool carryOverflow = false;
            try
            {
                long currentStart = bomLength;
                string currentHeading = defaultTitle;
                bool currentHasContent = false;
                bool foundExplicitHeading = false;

                long lineStartOffset = bomLength;
                long filePos = bomLength;
                int bytesRead;

                while ((bytesRead = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    int pos = 0;
                    while (pos < bytesRead)
                    {
                        int nlRel = buf.AsSpan(pos, bytesRead - pos).IndexOf((byte)'\n');
                        if (nlRel >= 0)
                        {
                            int segLen = nlRel;
                            long nextLineOffset = filePos + pos + segLen + 1;

                            if (carryLen == 0 && !carryOverflow)
                            {
                                // Fast path: entire line lives in current buffer slice -> zero copy!
                                ReadOnlySpan<byte> lineSpan = TrimLineBytes(buf.AsSpan(pos, segLen));
                                CheckCandidateLine(
                                    lineSpan, encoding, isUtf8, lineStartOffset, nextLineOffset,
                                    ref currentStart, ref currentHeading, ref currentHasContent, ref foundExplicitHeading, spans);
                            }
                            else if (!carryOverflow)
                            {
                                if (carryLen + segLen <= carry.Length)
                                {
                                    Buffer.BlockCopy(buf, pos, carry, carryLen, segLen);
                                    carryLen += segLen;
                                    ReadOnlySpan<byte> lineSpan = TrimLineBytes(carry.AsSpan(0, carryLen));
                                    CheckCandidateLine(
                                        lineSpan, encoding, isUtf8, lineStartOffset, nextLineOffset,
                                        ref currentStart, ref currentHeading, ref currentHasContent, ref foundExplicitHeading, spans);
                                }
                                else
                                {
                                    currentHasContent = true;
                                }
                            }
                            else
                            {
                                currentHasContent = true;
                            }

                            carryLen = 0;
                            carryOverflow = false;
                            lineStartOffset = nextLineOffset;
                            pos += segLen + 1;
                        }
                        else
                        {
                            int rem = bytesRead - pos;
                            if (!carryOverflow && carryLen + rem <= carry.Length)
                            {
                                Buffer.BlockCopy(buf, pos, carry, carryLen, rem);
                                carryLen += rem;
                            }
                            else
                            {
                                carryOverflow = true;
                                currentHasContent = true;
                            }
                            pos = bytesRead;
                        }
                    }
                    filePos += bytesRead;
                }

                if (carryLen > 0 && !carryOverflow)
                {
                    ReadOnlySpan<byte> lineSpan = TrimLineBytes(carry.AsSpan(0, carryLen));
                    CheckCandidateLine(
                        lineSpan, encoding, isUtf8, lineStartOffset, fileLength,
                        ref currentStart, ref currentHeading, ref currentHasContent, ref foundExplicitHeading, spans);
                }

                if (currentStart < fileLength || spans.Count == 0)
                    spans.Add(new TextChapterSpan(currentHeading, currentStart, (int)Math.Max(0, fileLength - currentStart)));

                if (!foundExplicitHeading && spans.Count == 1 && fileLength - bomLength > 28000)
                {
                    spans.Clear();
                    SplitLargePlainFile(fs, bomLength, fileLength, buf, spans);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        return spans;
    }

    private static ReadOnlySpan<byte> TrimLineBytes(ReadOnlySpan<byte> span)
    {
        int start = 0;
        int end = span.Length;
        while (start < end && span[start] is (byte)' ' or (byte)'\t' or (byte)'\r') start++;
        while (end > start && span[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\r') end--;
        return span[start..end];
    }

    private static void CheckCandidateLine(
        ReadOnlySpan<byte> lineSpan,
        Encoding encoding,
        bool isUtf8,
        long lineStart,
        long nextLineStart,
        ref long currentStart,
        ref string currentHeading,
        ref bool currentHasContent,
        ref bool foundExplicitHeading,
        List<TextChapterSpan> spans)
    {
        if (lineSpan.IsEmpty)
            return;

        if (lineSpan.Length > 160)
        {
            currentHasContent = true;
            return;
        }

        // Fast first-byte rejection skips string allocation & regex on >99% of UTF-8 prose lines.
        if (isUtf8)
        {
            byte b0 = lineSpan[0];
            bool maybeHeading =
                b0 == (byte)'#' ||
                b0 == (byte)'C' || b0 == (byte)'c' ||
                (b0 == 0xE7 && lineSpan.Length >= 3 && lineSpan[1] == 0xAC && lineSpan[2] == 0xAC) || // '第' in UTF-8
                (b0 == 0xE3 && lineSpan.Length >= 3 && lineSpan[1] == 0x80 && lineSpan[2] == 0x80);   // fullwidth space '　'
            if (!maybeHeading)
            {
                currentHasContent = true;
                return;
            }
        }

        string line = encoding.GetString(lineSpan).Trim();
        if (line.Length == 0)
            return;

        if (ChapterHeadingRegex().IsMatch(line))
        {
            if (currentHasContent && lineStart > currentStart)
                spans.Add(new TextChapterSpan(currentHeading, currentStart, (int)(lineStart - currentStart)));

            currentHeading = line.TrimStart('#', ' ');
            currentStart = nextLineStart;
            currentHasContent = false;
            foundExplicitHeading = true;
        }
        else
        {
            currentHasContent = true;
        }
    }

    private static void SplitLargePlainFile(FileStream fs, long bomLength, long fileLength, byte[] buf, List<TextChapterSpan> spans)
    {
        const int targetChunk = 24576;
        long chunkStart = bomLength;
        int part = 1;

        while (chunkStart < fileLength)
        {
            long desiredEnd = Math.Min(fileLength, chunkStart + targetChunk);
            if (desiredEnd >= fileLength)
            {
                spans.Add(new TextChapterSpan($"第 {part++} 頁", chunkStart, (int)(fileLength - chunkStart)));
                break;
            }

            fs.Seek(desiredEnd, SeekOrigin.Begin);
            int read = fs.Read(buf, 0, Math.Min(buf.Length, 4096));
            int nl = Array.IndexOf(buf, (byte)'\n', 0, read);
            long chunkEnd = nl >= 0 ? desiredEnd + nl + 1 : desiredEnd;
            spans.Add(new TextChapterSpan($"第 {part++} 頁", chunkStart, (int)(chunkEnd - chunkStart)));
            chunkStart = chunkEnd;
        }
    }

    internal static string BuildChapterHtml(string heading, string chapterText, bool isMarkdown)
    {
        var sb = new StringBuilder(Math.Max(512, chapterText.Length + 256));
        sb.Append("<!doctype html><html lang=\"zh-Hant\"><head><meta charset=\"utf-8\"><title>");
        sb.Append(WebUtility.HtmlEncode(heading));
        sb.Append("</title></head><body><h1>");
        sb.Append(WebUtility.HtmlEncode(heading));
        sb.Append("</h1>");

        bool inCodeBlock = false;
        using var sr = new StringReader(chapterText);
        string? raw;
        while ((raw = sr.ReadLine()) is not null)
        {
            if (isMarkdown && raw.TrimStart().StartsWith("```", StringComparison.Ordinal))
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

            if (isMarkdown && trimmed.StartsWith("### ", StringComparison.Ordinal))
                sb.Append("<h3>").Append(WebUtility.HtmlEncode(trimmed[4..])).Append("</h3>");
            else if (isMarkdown && trimmed.StartsWith("## ", StringComparison.Ordinal))
                sb.Append("<h2>").Append(WebUtility.HtmlEncode(trimmed[3..])).Append("</h2>");
            else if (isMarkdown && trimmed.StartsWith("# ", StringComparison.Ordinal))
                sb.Append("<h1>").Append(WebUtility.HtmlEncode(trimmed[2..])).Append("</h1>");
            else if (isMarkdown && (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal)))
                sb.Append("<p class=\"li\">• ").Append(WebUtility.HtmlEncode(trimmed[2..])).Append("</p>");
            else
                sb.Append("<p>").Append(WebUtility.HtmlEncode(trimmed)).Append("</p>");
        }
        if (inCodeBlock)
            sb.Append("</code></pre>");

        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static byte[] BuildReaderShellBytes(string bookId, string title, List<EbookChapter> chapters)
    {
        var dtoList = new List<EbookChapterDto>(chapters.Count);
        for (int i = 0; i < chapters.Count; i++)
            dtoList.Add(new EbookChapterDto(chapters[i].Title, chapters[i].RelativePath));

        string chaptersJson = JsonSerializer.Serialize(dtoList, AppJsonContext.Default.ListEbookChapterDto);
        string safeTitle = WebUtility.HtmlEncode(title);
        string safeBookId = "\"" + bookId + "\"";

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

        return Encoding.UTF8.GetBytes(html);
    }

    internal static bool TryNormalizeArchivePath(string rawPath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string unified = rawPath.Replace('\\', '/').Trim();
        if (unified.StartsWith('/') || unified.Contains(':'))
            return false;

        string[] parts = unified.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (stack.Count == 0)
                    return false;
                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack.Add(part);
            }
        }

        if (stack.Count == 0)
            return false;

        normalized = string.Join('/', stack);
        return true;
    }

    private static bool TryResolveRelative(string baseDir, string href, out string resolved)
    {
        string combined = string.IsNullOrEmpty(baseDir) ? href : $"{baseDir}/{href}";
        return TryNormalizeArchivePath(combined, out resolved);
    }

    private static string GetArchiveDirectory(string normalizedPath)
    {
        int slash = normalizedPath.LastIndexOf('/');
        return slash > 0 ? normalizedPath[..slash] : string.Empty;
    }

    private static string ComputeBookId(string fullPath)
    {
        var fi = new FileInfo(fullPath);
        string signature = $"{fullPath.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(signature));
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }
}
