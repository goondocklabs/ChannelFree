using System.Globalization;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// The one picture size a channel sends. Everything (movies, shows, bumpers, commercials) is fitted into it with black bars,
/// because many players keep the shape of whatever came first and squeeze the next program into it.
/// </summary>
public static class Frame
{
    public static int Height => Math.Clamp(Plugin.Instance!.Configuration.MaxHeight, 360, 1080) / 2 * 2;

    public static int Width => WidthFor(Height);

    /// <summary>16:9, rounded to an even number.</summary>
    public static int WidthFor(int height) => (int)Math.Round(height * 16 / 9.0 / 2) * 2;

    /// <summary>Square the pixels, then fit the whole picture in the frame without stretching it.</summary>
    public static string Fit()
    {
        int w = Width, h = Height;
        return string.Create(CultureInfo.InvariantCulture,
            $"scale=trunc(iw*sar/2)*2:ih,setsar=1,scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1");
    }
}
