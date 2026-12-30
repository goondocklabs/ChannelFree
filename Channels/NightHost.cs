using System.Globalization;
using System.Text;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// The late night horror host: Mortimer Shoals, keeper of the dead light. Introduces the late movies in place of the
/// Up Next card. The picture and music are original and ship with the plugin.
/// </summary>
public static class NightHost
{
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(14);

    private static readonly object Gate = new();

    private static readonly string[] Lines =
    {
        "Good evening. The light is out, so mind the rocks.",
        "You came back. They usually do.",
        "Lock the door. No, the other one.",
        "I kept your seat warm. I can't say who sat in it.",
        "The fog rolled in early. It asked for you by name.",
        "Do pull up a blanket. It hides nothing, but it's cozy.",
        "If something taps on the window, let it finish.",
        "Tonight's picture is one of my favorites. It bites.",
        "I counted the stairs again. There's a new one.",
        "Popcorn is on the stove. I'd check the pot first.",
        "That creak was the house. The next one won't be.",
        "Leave a lamp on. It gives them something to aim for.",
        "I've seen this one a hundred times. It has seen me too.",
        "The tide brought in something strange. We'll watch it later.",
        "Stay for the ending. Leaving early is how it starts.",
        "Nobody is behind you. I looked. Twice."
    };

    public static List<string>? Build(QuasiChannel channel, Slot slot, TimeSpan offset, string workDir)
    {
        var fonts = Banner.FontDir();
        var art = Asset("host.jpg");
        var music = Asset("host-theme.mp3");
        if (fonts is null || art is null || music is null || offset >= slot.Bumper)
        {
            return null;
        }

        var inv = CultureInfo.InvariantCulture;
        int w = Frame.Width, h = Frame.Height;
        var d = slot.Bumper.TotalSeconds;

        // The same line for the whole intro, even when someone tunes in half way.
        var line = Lines[(int)((ulong)(slot.StartUtc.Ticks / TimeSpan.TicksPerMinute) % (ulong)Lines.Length)];
        var item = slot.Item;
        var title = item.Name ?? string.Empty;
        title = title.Length > 40 ? title[..38] + "…" : title;
        var detail = item.ProductionYear is int y ? y.ToString(inv) : string.Empty;

        Directory.CreateDirectory(workDir);
        string Txt(string name, string text)
        {
            var f = Path.Combine(workDir, name);
            File.WriteAllText(f, text, new UTF8Encoding(false));
            return f;
        }

        var (l1, l2) = Wrap(line, 30);
        var bold = Path.Combine(fonts, "DejaVuSans-Bold.ttf");
        var regular = Path.Combine(fonts, "DejaVuSans.ttf");
        var frames = (int)Math.Ceiling(d * 30000 / 1001.0);
        string Fade(double from, double dur) => string.Create(inv, $"min(max((t-{from:0.00})/{dur:0.00}\\,0)\\,1)");
        string FadeOut(double at) => string.Create(inv, $"*(1-min(max((t-{at:0.00})/0.50\\,0)\\,1))");
        var titleSize = Math.Min(h * 0.075, w * 0.50 / Math.Max(1, title.Length * 0.66));

        var v = new StringBuilder();
        v.Append(inv, $"[0:v]trim=end_frame=1,scale={w * 3 / 2}:{h * 3 / 2},setsar=1,format=yuv420p,");
        v.Append(inv, $"zoompan=z='1.0+0.05*on/{frames}':x='(iw-iw/zoom)*0.75':y='(ih-ih/zoom)*0.45':d={frames}:s={w}x{h}:fps=30000/1001,");

        // Lantern light: a slow, uneven flicker.
        v.Append("eq=brightness='0.018*sin(7*t)+0.014*sin(17*t+1)':eval=frame,vignette=angle=PI/5");
        void Text(string file, string font, string color, double size, double yy, string alpha)
            => v.Append(inv, $",drawtext=fontfile={font}:textfile={file}:expansion=none:fontcolor={color}:fontsize={size:0}:x=w*0.06:y=h*{yy:0.000}:alpha='{alpha}':shadowcolor=black@0.8:shadowx=2:shadowy=2");

        // First he says something, then what's on.
        Text(Txt("h1.txt", l1), bold, "0xE8E2C8", h * 0.046, l2.Length > 0 ? 0.40 : 0.44, Fade(1.2, 0.8) + FadeOut(7.2));
        if (l2.Length > 0)
        {
            Text(Txt("h2.txt", l2), bold, "0xE8E2C8", h * 0.046, 0.47, Fade(1.9, 0.8) + FadeOut(7.2));
        }

        Text(Txt("h3.txt", "MORTIMER SHOALS PRESENTS"), regular, "0x9FD8B4", h * 0.030, 0.36, Fade(8.0, 0.6));
        Text(Txt("h4.txt", title), bold, "white", titleSize, 0.42, Fade(8.6, 0.8));
        if (detail.Length > 0)
        {
            Text(Txt("h5.txt", detail), regular, "white", h * 0.036, 0.53, Fade(9.2, 0.8));
        }

        var from = offset.TotalSeconds;
        v.Append(inv, $",fade=t=in:st=0:d=1,fade=t=out:st={d - 0.9:0.00}:d=0.9,trim=start={from:0.000},setpts=PTS-STARTPTS,realtime,format=yuv420p[bv];");
        v.Append(inv, $"[1:a]volume=-5dB,aresample=48000,aformat=channel_layouts=stereo,apad,atrim=0:{d:0.000},afade=t=out:st={d - 1.5:0.00}:d=1.5,atrim=start={from:0.000},asetpts=PTS-STARTPTS,arealtime[ba]");
        return new List<string> { "-i", art, "-i", music, "-filter_complex", v.ToString() };
    }

    private static (string A, string B) Wrap(string text, int width)
    {
        if (text.Length <= width)
        {
            return (text, string.Empty);
        }

        var at = text.LastIndexOf(' ', Math.Min(text.Length - 1, width));
        return at > 0 ? (text[..at], text[(at + 1)..]) : (text, string.Empty);
    }

    /// <summary>Copy a bundled file next to the plugin settings (again whenever an update changes it).</summary>
    private static string? Asset(string name)
    {
        lock (Gate)
        {
            try
            {
                var asm = typeof(Plugin).Assembly;
                var res = asm.GetManifestResourceNames().FirstOrDefault(r => r.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
                if (res is null)
                {
                    return null;
                }

                var dir = Path.Combine(ChannelScheduler.BaseDir(), "host");
                Directory.CreateDirectory(dir);
                var target = Path.Combine(dir, name);
                using var src = asm.GetManifestResourceStream(res)!;
                if (!File.Exists(target) || new FileInfo(target).Length != src.Length)
                {
                    using var dst = File.Create(target);
                    src.CopyTo(dst);
                }

                return target;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
