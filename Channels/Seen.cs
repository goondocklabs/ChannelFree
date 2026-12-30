using System.Reflection;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// Which movies have been seen: Jellyfin's own watched list, plus movies watched most of the way through on a channel
/// (Jellyfin doesn't count those, because to it a channel is just live TV). Our part is kept in its own file next to the
/// plugin settings; Jellyfin's watched marks are only ever read.
/// </summary>
public static class Seen
{
    /// <summary>Share of a movie that has to play before it counts.</summary>
    private const double Enough = 0.7;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, double> Watching = new(StringComparer.Ordinal);
    private static HashSet<string> _jellyfin = new(StringComparer.Ordinal);
    private static HashSet<string>? _onChannels;
    private static IUserManager? _users;
    private static ILogger? _logger;

    private static string FilePath => Path.Combine(ChannelScheduler.BaseDir(), "seen.json");

    public static void Init(IUserManager users, ILogger logger)
    {
        _users = users;
        _logger = logger;
    }

    public static bool Has(BaseItem item)
    {
        var key = TitleKeeper.Key(item);
        lock (Gate)
        {
            return _jellyfin.Contains(key) || (Plugin.Instance!.Configuration.SeenOnChannels && OnChannels().Contains(key));
        }
    }

    /// <summary>Read the watched list again (each time the channels are rebuilt).</summary>
    public static void Refresh(ILibraryManager library)
    {
        try
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var user in Who())
            {
                foreach (var movie in library.GetItemList(new InternalItemsQuery(user) { IncludeItemTypes = new[] { BaseItemKind.Movie }, Recursive = true, IsPlayed = true }))
                {
                    keys.Add(TitleKeeper.Key(movie));
                }
            }

            lock (Gate)
            {
                _jellyfin = keys;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "QuasiTV: couldn't read the watched list; Haven't Seen It goes by what was watched on channels");
        }
    }

    /// <summary>Some of a movie was watched on a channel. Adds up across tune-ins until it counts as seen.</summary>
    public static void Watched(BaseItem item, TimeSpan time)
    {
        if (item is not Movie || time <= TimeSpan.Zero || !Plugin.Instance!.Configuration.SeenOnChannels || (item.RunTimeTicks ?? 0) <= 0)
        {
            return;
        }

        var key = TitleKeeper.Key(item);
        lock (Gate)
        {
            var total = Watching.GetValueOrDefault(key) + time.TotalSeconds;
            Watching[key] = total;
            if (total < Enough * TimeSpan.FromTicks(item.RunTimeTicks!.Value).TotalSeconds || !OnChannels().Add(key))
            {
                return;
            }

            Watching.Remove(key);
            try
            {
                Directory.CreateDirectory(ChannelScheduler.BaseDir());
                File.WriteAllText(FilePath, JsonSerializer.Serialize(OnChannels()));
            }
            catch (IOException ex)
            {
                _logger?.LogWarning(ex, "QuasiTV: couldn't save the list of movies seen on channels");
            }
        }

        _logger?.LogInformation("QuasiTV: {Title} counts as seen now", item.Name);
    }

    private static HashSet<string> OnChannels()
    {
        if (_onChannels is not null)
        {
            return _onChannels;
        }

        try
        {
            _onChannels = File.Exists(FilePath) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception)
        {
            // unreadable: start over
        }

        return _onChannels ??= new HashSet<string>(StringComparer.Ordinal);
    }

    private static IEnumerable<User> Who()
    {
        var all = AllUsers().ToList();
        return Guid.TryParse(Plugin.Instance!.Configuration.SeenUserId, out var id)
            ? all.Where(u => u.Id == id)
            : all.Where(u => u.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value));
    }

    /// <summary>Jellyfin 10.11 has a Users property, 12 has GetUsers(). Look for either, so one build runs on both.</summary>
    private static IEnumerable<User> AllUsers()
    {
        if (_users is null)
        {
            return Array.Empty<User>();
        }

        var type = typeof(IUserManager);
        var result = type.GetMethod("GetUsers", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)?.Invoke(_users, null)
            ?? type.GetProperty("Users")?.GetValue(_users);
        return result as IEnumerable<User> ?? Array.Empty<User>();
    }
}

/// <summary>Hands <see cref="Seen"/> the user list at startup.</summary>
public sealed class SeenService : IHostedService
{
    public SeenService(IUserManager users, ILogger<SeenService> logger) => Seen.Init(users, logger);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
