using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// Commercial breaks: old ads and trailers from a folder, played between movies. Clips right in the folder play on every
/// channel; clips in a subfolder named after a channel (or its number) play only there. The folder is only ever read.
/// </summary>
public static class Commercials
{
    private static readonly string[] VideoExt = { ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".webm", ".mpg", ".mpeg", ".ts", ".wmv", ".flv" };
    private static readonly TimeSpan LongestClip = TimeSpan.FromMinutes(5);
    private static readonly object Gate = new();
    private static readonly List<string> JustPlayed = new();
    private static List<Known> _clips = new();
    private static string? _problem;

    /// <summary>A clip and what we learned about it. Volume is its average loudness in dB.</summary>
    public sealed class Known
    {
        public string Path { get; set; } = string.Empty;

        public long Size { get; set; }

        public long Modified { get; set; }

        public long Ticks { get; set; }

        public bool HasAudio { get; set; }

        public double Volume { get; set; } = -20;
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance!.Configuration;

    private static string CachePath => Path.Combine(ChannelScheduler.BaseDir(), "commercials.json");

    /// <summary>For the settings page: how many clips there are, and what's wrong if there are none.</summary>
    public static object Status()
    {
        lock (Gate)
        {
            return new { clips = _clips.Count, minutes = Math.Round(_clips.Sum(c => c.Ticks) / (double)TimeSpan.TicksPerMinute, 1), problem = _problem };
        }
    }

    public static bool Any
    {
        get
        {
            lock (Gate)
            {
                return _clips.Count > 0;
            }
        }
    }

    public static Known? Info(string path)
    {
        lock (Gate)
        {
            return _clips.FirstOrDefault(c => c.Path == path);
        }
    }

    /// <summary>Clips for one break on this channel, about as long as the setting says. Avoids what just played.</summary>
    public static List<Clip> Pick(QuasiChannel channel)
    {
        var picked = new List<Clip>();
        if (!Config.Commercials)
        {
            return picked;
        }

        lock (Gate)
        {
            var mine = _clips.Where(c => PlaysOn(c.Path, channel.Name, channel.Number)).ToList();
            if (mine.Count == 0)
            {
                return picked;
            }

            var target = TimeSpan.FromSeconds(Math.Clamp(Config.CommercialSeconds, 10, 600)).Ticks;
            var recent = JustPlayed.TakeLast(Math.Max(0, mine.Count * 2 / 3)).ToHashSet(StringComparer.Ordinal);
            long total = 0;
            foreach (var c in mine.OrderBy(c => recent.Contains(c.Path)).ThenBy(_ => Random.Shared.Next()))
            {
                if (total + c.Ticks <= target)
                {
                    picked.Add(new Clip(c.Path, c.Ticks));
                    total += c.Ticks;
                }
            }

            // Every clip is longer than the break: one trailer is still a break.
            if (picked.Count == 0)
            {
                var one = mine.OrderBy(c => recent.Contains(c.Path)).ThenBy(_ => Random.Shared.Next()).First();
                picked.Add(new Clip(one.Path, one.Ticks));
            }

            JustPlayed.AddRange(picked.Select(c => c.Path));
            if (JustPlayed.Count > 500)
            {
                JustPlayed.RemoveRange(0, JustPlayed.Count - 500);
            }
        }

        return picked;
    }

    private static bool PlaysOn(string path, string channel, int number)
    {
        var rel = Path.GetRelativePath(Config.CommercialsFolder, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (rel[0] == "..")
        {
            return false; // from a folder that isn't the one in the settings any more
        }

        return rel.Length == 1
            || string.Equals(rel[0], channel, StringComparison.OrdinalIgnoreCase)
            || rel[0] == number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Look through the folder and measure anything new.</summary>
    public static async Task ScanAsync(IMediaEncoder encoder, ILogger logger, CancellationToken ct)
    {
        var folder = Config.CommercialsFolder?.Trim() ?? string.Empty;
        if (!Config.Commercials || folder.Length == 0)
        {
            Set(new List<Known>(), Config.Commercials ? "No folder set yet." : null);
            return;
        }

        List<FileInfo> files;
        try
        {
            if (!Directory.Exists(folder))
            {
                Set(new List<Known>(), "Jellyfin can't find that folder.");
                return;
            }

            files = new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
                .Where(f => VideoExt.Contains(f.Extension.ToLowerInvariant()) && !f.Name.StartsWith('.')).Take(5000).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Set(new List<Known>(), "Jellyfin can't open that folder.");
            logger.LogWarning(ex, "QuasiTV: can't read the commercials folder");
            return;
        }

        var cache = LoadCache();
        var found = new List<Known>();
        var measured = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (cache.TryGetValue(f.FullName, out var k) && k.Size == f.Length && k.Modified == f.LastWriteTimeUtc.Ticks)
            {
                found.Add(k);
                continue;
            }

            k = new Known { Path = f.FullName, Size = f.Length, Modified = f.LastWriteTimeUtc.Ticks };
            await MeasureAsync(encoder, k, ct).ConfigureAwait(false);
            measured++;
            found.Add(k);
        }

        if (measured > 0 || found.Count != cache.Count)
        {
            try
            {
                Directory.CreateDirectory(ChannelScheduler.BaseDir());
                await File.WriteAllTextAsync(CachePath, JsonSerializer.Serialize(found), ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // measured again next time
            }
        }

        var good = found.Where(k => k.Ticks >= TimeSpan.TicksPerSecond * 3 && k.Ticks <= LongestClip.Ticks).ToList();
        Set(good, good.Count > 0 ? null : files.Count == 0 ? "No videos in that folder yet." : "None of the videos there are between 3 seconds and 5 minutes long.");
        if (measured > 0)
        {
            logger.LogInformation("QuasiTV: {Count} commercials ready ({New} new)", good.Count, measured);
        }
    }

    private static void Set(List<Known> clips, string? problem)
    {
        lock (Gate)
        {
            _clips = clips;
            _problem = problem;
        }
    }

    private static Dictionary<string, Known> LoadCache()
    {
        try
        {
            if (File.Exists(CachePath))
            {
                return (JsonSerializer.Deserialize<List<Known>>(File.ReadAllText(CachePath)) ?? new List<Known>()).ToDictionary(k => k.Path, StringComparer.Ordinal);
            }
        }
        catch (Exception)
        {
            // unreadable: measure again
        }

        return new Dictionary<string, Known>(StringComparer.Ordinal);
    }

    private static async Task MeasureAsync(IMediaEncoder encoder, Known k, CancellationToken ct)
    {
        // One pass through the sound gives the length, whether there is any sound, and how loud it is.
        var text = await RunAsync(encoder.EncoderPath, new[] { "-hide_banner", "-nostdin", "-i", k.Path, "-map", "0:v:0", "-map", "0:a:0?", "-c:v", "copy", "-af", "volumedetect", "-f", "null", "-" }, ct).ConfigureAwait(false);
        var d = Regex.Match(text, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
        if (d.Success && text.Contains("Video:", StringComparison.Ordinal))
        {
            var secs = (int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture) * 3600) + (int.Parse(d.Groups[2].Value, CultureInfo.InvariantCulture) * 60)
                + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
            k.Ticks = TimeSpan.FromSeconds(secs).Ticks;
        }

        k.HasAudio = text.Contains("Audio:", StringComparison.Ordinal);
        var v = Regex.Match(text, @"mean_volume: (-?\d+(?:\.\d+)?) dB");
        if (v.Success)
        {
            k.Volume = double.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture);
        }
    }

    private static async Task<string> RunAsync(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        using var p = new Process { StartInfo = psi };
        p.Start();
        try
        {
            var text = await p.StandardError.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return string.Empty; // stuck on a broken file
        }
        finally
        {
            if (!p.HasExited)
            {
                p.Kill(true);
            }
        }
    }
}

/// <summary>Keeps the list of commercials current.</summary>
public sealed class CommercialsService : BackgroundService
{
    private static readonly SemaphoreSlim Wake = new(0, 1);
    private readonly IMediaEncoder _encoder;
    private readonly ILibraryManager _library;
    private readonly ILogger<CommercialsService> _logger;

    public CommercialsService(IMediaEncoder encoder, ILibraryManager library, ILogger<CommercialsService> logger)
    {
        _library = library;
        _encoder = encoder;
        _logger = logger;
    }

    /// <summary>Settings changed: look again now.</summary>
    public static void ScanSoon()
    {
        try
        {
            Wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // already on its way
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ConfigureAwait(false);
        var first = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var had = Commercials.Any;
                await Commercials.ScanAsync(_encoder, _logger, stoppingToken).ConfigureAwait(false);

                // The first commercials just turned up (or the last ones went away): plan the breaks in now, not in a day or two.
                if (!first && had != Commercials.Any)
                {
                    ChannelScheduler.ReplanAll(_library);
                    GuideRefresher.Request(waitUntilIdle: true);
                }

                first = false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "QuasiTV: looking through the commercials failed");
            }

            await Wake.WaitAsync(TimeSpan.FromMinutes(30), stoppingToken).ConfigureAwait(false);
        }
    }
}
