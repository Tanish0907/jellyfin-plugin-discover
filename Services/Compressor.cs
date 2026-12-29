using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Discover.Services;

/// <summary>
/// Re-encodes finished films and episodes to HEVC on the graphics card, one file at a time, then swaps the
/// library copy for the smaller one. The original download is never touched, so it keeps seeding.
/// </summary>
public partial class Compressor(DownloadStore store, Importer importer, IMediaEncoder encoder, ILogger<Compressor> log) : BackgroundService
{
    /// <summary>Skip releases that are already efficient: re-encoding them loses quality for little gain.</summary>
    public static bool Wants(Tracked t, string releaseName)
    {
        if (!Plugin.Instance!.Configuration.CompressVideos || !Kinds.IsVideo(t.Kind)) return false;
        var tags = new Release { Title = releaseName };
        ReleaseParser.Describe(tags, new SearchRequest { Kind = t.Kind, Title = t.Title });
        // Remuxes are huge whatever their codec; everything else only when it isn't HEVC or AV1 already.
        return tags.Tags.Contains("REMUX") || (!tags.Tags.Contains("HEVC") && !tags.Tags.Contains("AV1"));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Anything interrupted by a restart starts again.
        store.Change(l => { foreach (var t in l.Where(t => t.Compress == "running")) t.Compress = "waiting"; });
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            var next = store.All().FirstOrDefault(t => t.Compress == "waiting" && t.Status == "imported");
            if (next is null) continue;
            try { await Run(next, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning(e, "Discover could not compress {Title}", next.Title);
                store.Change(l => { if (l.FirstOrDefault(x => x.Tag == next.Tag) is { } s) { s.Compress = "failed"; s.Message = "Compression failed, the original file was kept."; } });
            }
        }
    }

    private async Task Run(Tracked item, CancellationToken ct)
    {
        store.Change(l => { if (l.FirstOrDefault(x => x.Tag == item.Tag) is { } s) s.Compress = "running"; });
        var files = (item.CompressFiles ?? []).Where(File.Exists).ToList();
        long saved = 0;
        for (var i = 0; i < files.Count; i++)
        {
            var n = i;
            saved += await One(files[i], p => store.Touch(item.Tag, s => s.CompressPercent = (n + p) / files.Count), ct).ConfigureAwait(false);
        }

        store.Change(l =>
        {
            if (l.FirstOrDefault(x => x.Tag == item.Tag) is not { } s) return;
            s.Compress = "done"; s.CompressPercent = 1; s.SavedBytes = saved; s.CompressFiles = null;
        });
        if (item.LibraryPath is { Length: > 0 } p) importer.Announce(p);
    }

    /// <summary>Compresses one file in place. Returns the bytes saved, or 0 when the original was kept.</summary>
    private async Task<long> One(string source, Action<double> progress, CancellationToken ct)
    {
        var c = Plugin.Instance!.Configuration;
        var dir = Path.GetDirectoryName(source)!;
        var final = Path.Combine(dir, Path.GetFileNameWithoutExtension(source) + ".mkv");
        // No video extension, so Jellyfin ignores the file while it is being written.
        var part = Path.Combine(dir, "." + Path.GetFileNameWithoutExtension(source) + ".discover-part");
        var before = new FileInfo(source).Length;

        // Decode on the GPU first; some sources (old codecs, odd profiles) only decode on the CPU.
        var ok = await Encode(source, part, c, gpuDecode: true, progress, ct).ConfigureAwait(false)
                 || await Encode(source, part, c, gpuDecode: false, progress, ct).ConfigureAwait(false);
        if (!ok) { TryDelete(part); throw new IOException("ffmpeg could not encode " + Path.GetFileName(source)); }

        var after = new FileInfo(part).Length;
        if (after <= 0 || after > before * 0.9)
        {
            log.LogInformation("Discover kept {File}: compressing saved too little", Path.GetFileName(source));
            TryDelete(part);
            return 0;
        }

        File.Move(part, final, true);
        if (!string.Equals(final, source, StringComparison.Ordinal)) TryDelete(source);
        log.LogInformation("Discover compressed {File}: {Before} MB to {After} MB", Path.GetFileName(final), before >> 20, after >> 20);
        return before - after;
    }

    private async Task<bool> Encode(string source, string target, PluginConfiguration c, bool gpuDecode, Action<double> progress, CancellationToken ct)
    {
        var codec = string.IsNullOrWhiteSpace(c.CompressEncoder) ? "hevc_nvenc" : c.CompressEncoder.Trim();
        var q = Math.Clamp(c.CompressQuality, 15, 40).ToString(CultureInfo.InvariantCulture);
        var isMp4 = Path.GetExtension(source).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov";
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-nostats", "-progress", "pipe:1" };
        if (gpuDecode && codec.EndsWith("_nvenc", StringComparison.Ordinal)) args.AddRange(["-hwaccel", "cuda"]);
        else if (gpuDecode && codec.EndsWith("_qsv", StringComparison.Ordinal)) args.AddRange(["-hwaccel", "qsv"]);
        args.AddRange(["-i", source, "-map", "0:v:0", "-map", "0:a?", "-map", "0:s?"]);
        if (!isMp4) args.AddRange(["-map", "0:t?"]);
        args.AddRange(codec switch
        {
            var x when x.EndsWith("_nvenc", StringComparison.Ordinal) => ["-c:v", x, "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", q, "-b:v", "0", "-spatial-aq", "1", "-temporal-aq", "1", "-rc-lookahead", "32", "-profile:v", "main10", "-pix_fmt", "p010le"],
            var x when x.EndsWith("_qsv", StringComparison.Ordinal) => ["-c:v", x, "-preset", "slow", "-global_quality", q],
            var x when x.EndsWith("_vaapi", StringComparison.Ordinal) => ["-vaapi_device", "/dev/dri/renderD128", "-vf", "format=nv12,hwupload", "-c:v", x, "-qp", q],
            var x => ["-c:v", x, "-crf", q, "-preset", "medium"]
        });
        // MP4 text subtitles can't go into MKV as they are; MKV subtitles and fonts are copied untouched.
        args.AddRange(["-c:a", "copy", "-c:s", isMp4 ? "srt" : "copy", "-c:t", "copy", "-max_muxing_queue_size", "4096", "-f", "matroska", target]);

        var psi = new ProcessStartInfo(encoder.EncoderPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("ffmpeg didn't start.");
        double duration = 0;
        var errTail = new Queue<string>();
        var err = Task.Run(async () =>
        {
            while (await p.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (duration == 0 && DurationRx().Match(line) is { Success: true } m) duration = TimeSpan.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).TotalSeconds;
                lock (errTail) { errTail.Enqueue(line); if (errTail.Count > 15) errTail.Dequeue(); }
            }
        }, ct);
        try
        {
            while (await p.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && duration > 0 && long.TryParse(line[12..], out var us))
                    progress(Math.Clamp(us / 1e6 / duration, 0, 0.999));
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            await err.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } TryDelete(target); throw; }

        if (p.ExitCode == 0) return true;
        lock (errTail) log.LogWarning("Discover: ffmpeg ({Mode}) failed on {File}: {Tail}", gpuDecode ? "GPU decode" : "CPU decode", Path.GetFileName(source), string.Join(" | ", errTail));
        TryDelete(target);
        return false;
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    [GeneratedRegex(@"Duration: (\d+:\d\d:\d\d(?:\.\d+)?)")] private static partial Regex DurationRx();
}
