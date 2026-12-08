using System.IO.Compression;
using System.Text;
using Omnia.Tools;

namespace Omnia.Conversion;

public sealed record Format(string Key, string Label, string Category, string[] Extensions, string Mime)
{
    public string Extension => Extensions[0];
}

public static class Formats
{
    static readonly Format[] All =
    [
        new("jpg", "JPG görsel", "image", [".jpg", ".jpeg"], "image/jpeg"),
        new("png", "PNG görsel", "image", [".png"], "image/png"),
        new("webp", "WebP görsel", "image", [".webp"], "image/webp"),
        new("heic", "HEIC görsel", "image", [".heic", ".heif"], "image/heic"),
        new("avif", "AVIF görsel", "image", [".avif"], "image/avif"),
        new("gif", "GIF", "image", [".gif"], "image/gif"),
        new("bmp", "BMP görsel", "image", [".bmp"], "image/bmp"),
        new("tiff", "TIFF görsel", "image", [".tiff", ".tif"], "image/tiff"),
        new("ico", "ICO simge", "image", [".ico"], "image/x-icon"),
        new("svg", "SVG çizim", "image", [".svg"], "image/svg+xml"),

        new("mp4", "MP4 video", "video", [".mp4"], "video/mp4"),
        new("mkv", "MKV video", "video", [".mkv"], "video/x-matroska"),
        new("webm", "WebM video", "video", [".webm"], "video/webm"),
        new("mov", "MOV video", "video", [".mov"], "video/quicktime"),
        new("avi", "AVI video", "video", [".avi"], "video/x-msvideo"),
        new("flv", "FLV video", "video", [".flv"], "video/x-flv"),
        new("wmv", "WMV video", "video", [".wmv"], "video/x-ms-wmv"),
        new("m4v", "M4V video", "video", [".m4v"], "video/x-m4v"),

        new("mp3", "MP3 ses", "audio", [".mp3"], "audio/mpeg"),
        new("wav", "WAV ses", "audio", [".wav"], "audio/wav"),
        new("m4a", "M4A ses", "audio", [".m4a"], "audio/mp4"),
        new("aac", "AAC ses", "audio", [".aac"], "audio/aac"),
        new("ogg", "OGG ses", "audio", [".ogg", ".oga"], "audio/ogg"),
        new("opus", "Opus ses", "audio", [".opus"], "audio/opus"),
        new("flac", "FLAC ses", "audio", [".flac"], "audio/flac"),
        new("wma", "WMA ses", "audio", [".wma"], "audio/x-ms-wma"),

        new("pdf", "PDF", "pdf", [".pdf"], "application/pdf"),
        new("docx", "Word (DOCX)", "document", [".docx"], "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
        new("doc", "Word 97 (DOC)", "document", [".doc"], "application/msword"),
        new("odt", "ODT metin", "document", [".odt"], "application/vnd.oasis.opendocument.text"),
        new("rtf", "RTF", "document", [".rtf"], "application/rtf"),
        new("txt", "Düz metin", "document", [".txt"], "text/plain"),
        new("html", "HTML", "document", [".html", ".htm"], "text/html"),
        new("md", "Markdown", "document", [".md", ".markdown"], "text/markdown"),
        new("xlsx", "Excel (XLSX)", "document", [".xlsx"], "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        new("xls", "Excel 97 (XLS)", "document", [".xls"], "application/vnd.ms-excel"),
        new("ods", "ODS tablo", "document", [".ods"], "application/vnd.oasis.opendocument.spreadsheet"),
        new("csv", "CSV", "document", [".csv"], "text/csv"),
        new("pptx", "PowerPoint (PPTX)", "document", [".pptx"], "application/vnd.openxmlformats-officedocument.presentationml.presentation"),
        new("ppt", "PowerPoint 97 (PPT)", "document", [".ppt"], "application/vnd.ms-powerpoint"),
        new("odp", "ODP sunum", "document", [".odp"], "application/vnd.oasis.opendocument.presentation"),

        new("epub", "EPUB e-kitap", "ebook", [".epub"], "application/epub+zip"),
        new("mobi", "MOBI e-kitap", "ebook", [".mobi"], "application/x-mobipocket-ebook"),
        new("azw3", "AZW3 e-kitap", "ebook", [".azw3"], "application/vnd.amazon.ebook"),
        new("fb2", "FB2 e-kitap", "ebook", [".fb2"], "application/x-fictionbook+xml"),

        new("zip", "ZIP arşiv", "archive", [".zip"], "application/zip"),
        new("7z", "7z arşiv", "archive", [".7z"], "application/x-7z-compressed"),
        new("rar", "RAR arşiv", "archive", [".rar"], "application/vnd.rar"),
        new("targz", "TAR.GZ arşiv", "archive", [".tar.gz", ".tgz"], "application/gzip"),

        new("srt", "SRT altyazı", "subtitle", [".srt"], "application/x-subrip"),
        new("vtt", "VTT altyazı", "subtitle", [".vtt"], "text/vtt"),
    ];

    static readonly Dictionary<string, Format> ByKey = All.ToDictionary(f => f.Key);

    public static Format? Get(string? key) => key is not null && ByKey.TryGetValue(key, out var f) ? f : null;

    public static IEnumerable<Format> InCategory(string category) => All.Where(f => f.Category == category);

    public static string? FromExtension(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        return All.FirstOrDefault(f => f.Extensions.Any(lower.EndsWith))?.Key;
    }
}

/// <summary>Dosya türünü içerikten (imza baytları) tespit eder; belirsiz durumlarda uzantıya bakar.</summary>
public static class FileType
{
    public static string? Detect(string path)
    {
        var byExt = Formats.FromExtension(path);
        byte[] head;
        try
        {
            using var fs = File.OpenRead(path);
            head = new byte[Math.Min(4096, fs.Length)];
            fs.ReadExactly(head);
        }
        catch (IOException)
        {
            return byExt;
        }
        if (head.Length < 4) return byExt;

        bool At(int offset, string ascii) => head.Length >= offset + ascii.Length
            && Encoding.ASCII.GetString(head, offset, ascii.Length) == ascii;
        bool Bytes(params byte[] sig) => head.Length >= sig.Length && head.AsSpan(0, sig.Length).SequenceEqual(sig);
        bool Contains(string ascii, int limit) =>
            Encoding.ASCII.GetString(head, 0, Math.Min(limit, head.Length)).Contains(ascii, StringComparison.Ordinal);

        if (At(0, "%PDF")) return "pdf";
        if (Bytes(0x89, 0x50, 0x4E, 0x47)) return "png";
        if (Bytes(0xFF, 0xD8, 0xFF)) return "jpg";
        if (At(0, "GIF8")) return "gif";
        if (At(0, "BM") && byExt is "bmp" or null) return "bmp";
        if (Bytes(0x49, 0x49, 0x2A, 0x00) || Bytes(0x4D, 0x4D, 0x00, 0x2A)) return "tiff";
        if (Bytes(0x00, 0x00, 0x01, 0x00) && byExt is "ico" or null) return "ico";
        if (At(0, "RIFF") && At(8, "WEBP")) return "webp";
        if (At(0, "RIFF") && At(8, "AVI ")) return "avi";
        if (At(0, "RIFF") && At(8, "WAVE")) return "wav";
        if (At(4, "ftyp"))
        {
            var brand = Encoding.ASCII.GetString(head, 8, 4);
            var compat = Encoding.ASCII.GetString(head, 8, Math.Min(32, head.Length - 8));
            if (brand is "avif" or "avis" || (brand == "mif1" && compat.Contains("avif"))) return "avif";
            if (brand is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1") return "heic";
            if (brand == "qt  ") return "mov";
            if (brand is "M4A " or "M4B ") return "m4a";
            if (brand.StartsWith("M4V")) return "m4v";
            return byExt is "m4a" or "m4v" or "mov" ? byExt : "mp4";
        }
        if (Bytes(0x1A, 0x45, 0xDF, 0xA3)) return Contains("webm", 64) ? "webm" : "mkv";
        if (Bytes(0x30, 0x26, 0xB2, 0x75)) return byExt == "wma" ? "wma" : "wmv";
        if (At(0, "FLV")) return "flv";
        if (At(0, "OggS")) return Contains("OpusHead", 512) ? "opus" : "ogg";
        if (At(0, "fLaC")) return "flac";
        if (At(0, "ID3")) return "mp3";
        if (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0) return (head[1] & 0xF6) == 0xF0 ? "aac" : "mp3";
        if (At(0, "{\\rtf")) return "rtf";
        if (Bytes(0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C)) return "7z";
        if (At(0, "Rar!")) return "rar";
        if (Bytes(0x1F, 0x8B)) return "targz";
        if (At(60, "BOOKMOBI")) return byExt == "azw3" ? "azw3" : "mobi";
        if (Bytes(0xD0, 0xCF, 0x11, 0xE0)) return byExt is "doc" or "xls" or "ppt" ? byExt : null;
        if (At(0, "PK")) return DetectZip(path) ?? "zip";

        // Metin dosyaları: NUL bayt yoksa içeriğe ve uzantıya bak.
        if (Array.IndexOf(head, (byte)0) < 0)
        {
            var text = Encoding.UTF8.GetString(head).TrimStart('﻿', ' ', '\r', '\n', '\t');
            if (text.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return "svg";
            if (text.Contains("<FictionBook", StringComparison.Ordinal)) return "fb2";
            if (text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase)) return "html";
            if (text.StartsWith("WEBVTT")) return "vtt";
            return byExt is "txt" or "md" or "csv" or "html" or "srt" or "vtt" or "svg" or "fb2" ? byExt : "txt";
        }
        return byExt;
    }

    static string? DetectZip(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var mimetype = zip.GetEntry("mimetype");
            if (mimetype is not null)
            {
                using var reader = new StreamReader(mimetype.Open());
                var mime = reader.ReadToEnd().Trim();
                return mime switch
                {
                    "application/epub+zip" => "epub",
                    "application/vnd.oasis.opendocument.text" => "odt",
                    "application/vnd.oasis.opendocument.spreadsheet" => "ods",
                    "application/vnd.oasis.opendocument.presentation" => "odp",
                    _ => null,
                };
            }
            if (zip.GetEntry("word/document.xml") is not null) return "docx";
            if (zip.GetEntry("xl/workbook.xml") is not null) return "xlsx";
            if (zip.GetEntry("ppt/presentation.xml") is not null) return "pptx";
        }
        catch (InvalidDataException) { }
        return null;
    }
}

public enum Engine { Image, Video, Audio, Office, Markdown, Html, PdfText, PdfImage, Ebook, Archive, Subtitle }

/// <summary>
/// Dönüşüm tablosu: kaynak tür → hedef tür → motor. Yeni dönüşüm = tabloya bir satır.
/// </summary>
public static class ConversionTable
{
    public sealed record Conversion(string From, string To, Engine Engine);

    public sealed record TargetInfo(string Format, string Label, bool Same, bool Available, string? Reason, string? Note);

    static readonly string[] ImagesIn = ["jpg", "png", "webp", "heic", "avif", "gif", "bmp", "tiff", "ico", "svg"];
    // HEIC sadece okunur: Magick.NET HEIC yazamıyor.
    static readonly string[] ImagesOut = ["jpg", "png", "webp", "avif", "gif", "bmp", "tiff", "ico", "pdf"];
    static readonly string[] Videos = ["mp4", "mkv", "webm", "mov", "avi", "flv", "wmv", "m4v"];
    static readonly string[] Audios = ["mp3", "wav", "m4a", "aac", "ogg", "opus", "flac", "wma"];
    static readonly string[] TextDocs = ["docx", "odt", "rtf", "txt"];
    static readonly string[] Sheets = ["xlsx", "xls", "ods", "csv"];
    static readonly string[] Ebooks = ["epub", "mobi", "azw3", "fb2"];
    static readonly string[] Archives = ["zip", "7z", "rar", "targz"];

    static readonly Conversion[] Table =
    [
        .. Many(ImagesIn, ImagesOut, Engine.Image, allowSame: true),
        .. Many(Videos, [.. Videos, "gif"], Engine.Video, allowSame: true),
        .. Many(["gif"], ["mp4", "webm"], Engine.Video),
        .. Many([.. Videos, .. Audios], Audios, Engine.Audio, allowSame: true),
        .. Many([.. TextDocs, "doc"], ["pdf"], Engine.Office),
        .. Many(TextDocs, TextDocs, Engine.Office),
        .. Many(["doc"], ["docx"], Engine.Office),
        .. Many(Sheets, ["pdf", .. Sheets], Engine.Office),
        .. Many(["pptx", "ppt", "odp"], ["pdf"], Engine.Office),
        .. Many(["ppt"], ["pptx"], Engine.Office),
        .. Many(["pdf"], ["docx"], Engine.Office),
        .. Many(["pdf"], ["txt"], Engine.PdfText),
        .. Many(["pdf"], ["png", "jpg"], Engine.PdfImage),
        .. Many(["md"], ["html"], Engine.Markdown),
        .. Many(["md", "html"], ["pdf"], Engine.Html),
        .. Many(Ebooks, ["epub", "mobi", "azw3", "pdf"], Engine.Ebook),
        .. Many(Archives, ["zip", "7z", "targz"], Engine.Archive),
        .. Many(["srt", "vtt"], ["srt", "vtt"], Engine.Subtitle),
    ];

    static IEnumerable<Conversion> Many(string[] from, string[] to, Engine engine, bool allowSame = false) =>
        from.SelectMany(f => to.Where(t => allowSame || t != f).Select(t => new Conversion(f, t, engine)));

    public static Conversion? Find(string? from, string? to) =>
        Table.FirstOrDefault(c => c.From == from && c.To == to);

    /// <summary>Motorun ihtiyaç duyduğu araç (yoksa null = .NET içinde).</summary>
    public static (string Id, string Name)? RequiredTool(Engine engine) => engine switch
    {
        Engine.Video or Engine.Audio or Engine.Subtitle => ("ffmpeg", "FFmpeg"),
        Engine.Office => ("libreoffice", "LibreOffice"),
        Engine.PdfText or Engine.PdfImage => ("ghostscript", "Ghostscript"),
        Engine.Ebook => ("calibre", "Calibre"),
        Engine.Archive => ("7zip", "7-Zip"),
        _ => null,
    };

    public static List<TargetInfo> TargetsFor(string? from, ToolRegistry tools) =>
        Table.Where(c => c.From == from).Select(c =>
        {
            var tool = RequiredTool(c.Engine);
            var available = tool is null || tools.GetPath(tool.Value.Id) is not null;
            var note = (c.From, c.To) switch
            {
                ("pdf", "docx") => "Basit belgelerde iyi sonuç verir; karmaşık düzenler bozulabilir.",
                (_, "gif") when c.Engine == Engine.Video => "Uzun videolarda GIF çok büyük olur; kesme kullanın.",
                _ => null,
            };
            var label = c.From == c.To ? $"{c.To.ToUpperInvariant()} (aynı format, ayarlarla)" : Formats.Get(c.To)!.Label;
            return new TargetInfo(c.To, label, c.From == c.To, available,
                available ? null : $"{tool!.Value.Name} gerekli (Araçlar sayfası)", note);
        }).ToList();
}
