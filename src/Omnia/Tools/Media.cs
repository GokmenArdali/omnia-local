using System.Globalization;
using System.Text.Json;
using Omnia.Jobs;

namespace Omnia.Tools;

public sealed record MediaInfo(double Duration, bool HasVideo, bool HasAudio, string? VideoCodec, string? AudioCodec, int Width, int Height);

/// <summary>ffprobe / ffmpeg çağrıları. İlerleme "-progress pipe:1" çıktısından okunur.</summary>
public static class Media
{
    public static async Task<MediaInfo> ProbeAsync(JobContext ctx, string ffprobe, string input)
    {
        var json = new System.Text.StringBuilder();
        var result = await ctx.RunProcessAsync(ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", input],
            line => json.AppendLine(line));
        if (result.ExitCode != 0)
            throw new JobFailedException("Dosya okunamadı; bozuk veya desteklenmeyen bir medya dosyası olabilir.", result.OutputTail);

        using var doc = JsonDocument.Parse(json.ToString());
        var root = doc.RootElement;
        double duration = 0;
        if (root.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var d))
            double.TryParse(d.GetString(), CultureInfo.InvariantCulture, out duration);

        string? vcodec = null, acodec = null;
        int width = 0, height = 0;
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.GetProperty("codec_type").GetString();
                var codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() : null;
                var isCover = s.TryGetProperty("disposition", out var disp)
                    && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1;
                if (type == "video" && vcodec is null && !isCover)
                {
                    vcodec = codec;
                    width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                }
                else if (type == "audio" && acodec is null) acodec = codec;
            }
        }
        return new MediaInfo(duration, vcodec is not null, acodec is not null, vcodec, acodec, width, height);
    }

    /// <summary>ffmpeg'i çalıştırır, ilerlemeyi from..to aralığında bildirir.</summary>
    public static async Task RunFfmpegAsync(JobContext ctx, string ffmpeg, IEnumerable<string> args, double duration,
        double from = 0, double to = 100, string? message = null)
    {
        var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-progress", "pipe:1", "-nostats" };
        full.AddRange(args);
        var result = await ctx.RunProcessAsync(ffmpeg, full, line =>
        {
            if (duration > 0 && line.StartsWith("out_time_us=") && long.TryParse(line[12..], out var us))
                ctx.Report(from + (to - from) * Math.Clamp(us / 1_000_000.0 / duration, 0, 1), message);
        });
        if (result.ExitCode != 0)
            throw new JobFailedException(FriendlyError(result.OutputTail), result.OutputTail);
    }

    static string FriendlyError(string tail)
    {
        if (tail.Contains("No space left", StringComparison.OrdinalIgnoreCase)) return "Diskte yer kalmadı.";
        if (tail.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase)) return "Dosya bozuk veya desteklenmeyen biçimde.";
        if (tail.Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase)) return "Dosyada işlenecek ses/görüntü yok.";
        if (tail.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)) return "Dosyaya erişilemedi (başka bir programda açık olabilir).";
        return "Dönüştürme başarısız oldu.";
    }

    /// <summary>16 kHz mono WAV (Whisper girdisi).</summary>
    public static async Task<string> ToWhisperWavAsync(JobContext ctx, string ffmpeg, string ffprobe, string input, double from, double to)
    {
        var info = await ProbeAsync(ctx, ffprobe, input);
        if (!info.HasAudio) throw new JobFailedException("Dosyada ses bulunamadı.");
        var wav = Path.Combine(ctx.TempDir, "audio16k.wav");
        await RunFfmpegAsync(ctx, ffmpeg, ["-i", input, "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav],
            info.Duration, from, to, "Ses hazırlanıyor");
        return wav;
    }

    /// <summary>SRT altyazıyı videoya yakar. Altyazı, filtre kaçış sorunları olmasın diye geçici klasöre kopyalanır.</summary>
    public static async Task BurnSubtitlesAsync(JobContext ctx, string ffmpeg, string video, string srt, string output,
        double duration, double from, double to)
    {
        File.Copy(srt, Path.Combine(ctx.TempDir, "burn.srt"), overwrite: true);
        await RunFfmpegAsync(ctx, ffmpeg,
            ["-i", video, "-vf", "subtitles=burn.srt:force_style='FontName=Arial,FontSize=20,Outline=1'",
             "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k",
             "-movflags", "+faststart", output],
            duration, from, to, "Altyazı videoya yakılıyor");
    }
}
