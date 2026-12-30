using Jellyfin.Plugin.QuasiTV.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// Keeps hand-picked titles working when files are renamed or moved. Jellyfin gives an item a new id when its
/// path changes, so every hand-picked id is remembered together with its IMDb / TMDb / TVDb id, and when the old
/// id disappears it's swapped for whatever item now carries the same one.
/// </summary>
public static class TitleKeeper
{
    // IMDb first: it's what folder tags like [imdbid-tt1234567] pin.
    private static readonly string[] Providers = { "Imdb", "Tmdb", "Tvdb" };

    /// <summary>Remember current picks and re-point lost ones. Returns true if the configuration changed (caller saves it).</summary>
    public static bool Sync(LibraryIndex idx, PluginConfiguration cfg)
    {
        // An empty library means a scan or mount problem, not that everything was renamed.
        if (idx.Playable.Count == 0)
        {
            return false;
        }

        var used = Picks(cfg).Where(id => id != Guid.Empty).ToHashSet();
        var known = new Dictionary<Guid, List<string>>();
        foreach (var k in cfg.KnownTitles)
        {
            known[k.Id] = k.Keys;
        }

        var changed = false;
        var moved = new Dictionary<Guid, Guid>();
        Dictionary<string, Guid>? byKey = null;

        foreach (var id in used)
        {
            var item = Find(idx, id);
            if (item is not null)
            {
                var keys = KeysOf(item);
                if (keys.Count > 0 && !(known.TryGetValue(id, out var old) && old.SequenceEqual(keys)))
                {
                    known[id] = keys;
                    changed = true;
                }

                continue;
            }

            if (idx.Collections.ContainsKey(id) || !known.TryGetValue(id, out var lost))
            {
                continue;
            }

            byKey ??= BuildLookup(idx);
            foreach (var key in lost)
            {
                if (byKey.TryGetValue(key, out var now))
                {
                    moved[id] = now;
                    break;
                }
            }
        }

        foreach (var (from, to) in moved)
        {
            known[to] = KeysOf(Find(idx, to)!);
            known.Remove(from);
            changed = true;
        }

        if (moved.Count > 0)
        {
            cfg.KeepCredits = Repoint(cfg.KeepCredits, moved);
            foreach (var o in cfg.Overrides)
            {
                o.Added = Repoint(o.Added, moved);
                o.Removed = Repoint(o.Removed, moved);
                o.Ranking = Repoint(o.Ranking, moved);
                foreach (var b in o.ShowBlocks)
                {
                    b.SeriesId = moved.GetValueOrDefault(b.SeriesId, b.SeriesId);
                }
            }
        }

        // Forget titles nothing refers to any more.
        var stillUsed = Picks(cfg).ToHashSet();
        foreach (var id in known.Keys.Where(id => !stillUsed.Contains(id)).ToList())
        {
            known.Remove(id);
            changed = true;
        }

        if (changed)
        {
            cfg.KnownTitles = known.Select(k => new KnownTitle { Id = k.Key, Keys = k.Value }).ToList();
        }

        return changed;
    }

    /// <summary>One stable name for a title: two copies of the same movie share it. Falls back to Jellyfin's own id.</summary>
    public static string Key(BaseItem item)
    {
        var keys = KeysOf(item);
        return keys.Count > 0 ? keys[0] : item.Id.ToString("N");
    }

    private static IEnumerable<Guid> Picks(PluginConfiguration cfg)
        => cfg.KeepCredits.Concat(cfg.Overrides.SelectMany(o =>
            o.Added.Concat(o.Removed).Concat(o.Ranking).Concat(o.ShowBlocks.Select(b => b.SeriesId))));

    private static BaseItem? Find(LibraryIndex idx, Guid id)
        => idx.SeriesById.TryGetValue(id, out var s) ? s : idx.Playable.TryGetValue(id, out var p) ? p : null;

    private static List<Guid> Repoint(List<Guid> ids, Dictionary<Guid, Guid> moved)
        => ids.Select(id => moved.GetValueOrDefault(id, id)).Distinct().ToList();

    private static Dictionary<string, Guid> BuildLookup(LibraryIndex idx)
    {
        var map = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in idx.Series.Cast<BaseItem>().Concat(idx.Playable.Values))
        {
            foreach (var key in KeysOf(item))
            {
                map.TryAdd(key, item.Id);
            }
        }

        return map;
    }

    /// <summary>"movie:imdb:tt0099785" and so on. The type is part of it because TMDb and TVDb reuse numbers between movies and shows.</summary>
    private static List<string> KeysOf(BaseItem item)
    {
        var type = item switch
        {
            Series => "series",
            Episode => "episode",
            Movie => "movie",
            MusicVideo => "musicvideo",
            _ => null
        };
        var keys = new List<string>();
        if (type is null || item.ProviderIds is null)
        {
            return keys;
        }

        foreach (var p in Providers)
        {
            if (item.ProviderIds.TryGetValue(p, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                keys.Add($"{type}:{p.ToLowerInvariant()}:{value.Trim()}");
            }
        }

        return keys;
    }
}
