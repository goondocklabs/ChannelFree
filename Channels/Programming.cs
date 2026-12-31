using System.Globalization;
using Jellyfin.Plugin.QuasiTV.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>One commercial or trailer in a break.</summary>
public sealed record Clip(string Path, long Ticks);

/// <summary>
/// What makes the lineup feel programmed: channels that know what the others are playing, time of day blocks,
/// marathons and double features. (Everything here runs under the scheduler's lock.)
/// </summary>
public static partial class ChannelScheduler
{
    private static readonly TimeSpan LongestMovieGap = TimeSpan.FromDays(14);
    private static readonly TimeSpan KeepHistory = TimeSpan.FromDays(45);
    private static readonly TimeSpan EventStartsWithin = TimeSpan.FromHours(4);

    /// <summary>How far from the same movie on another channel we try to stay, best first.</summary>
    private static readonly TimeSpan[] Apart = { TimeSpan.FromDays(3), TimeSpan.FromDays(2), TimeSpan.FromDays(1), TimeSpan.FromHours(12), TimeSpan.FromHours(4) };

    /// <summary>Title key -> every time it's on, across the lineup (real time). Null = rebuild on next use.</summary>
    private static Dictionary<string, List<(string Channel, long Real)>>? _airings;

    // ------------------------------------------------------------ repeats

    private static bool IsMovie(Unit u) => !u.IsSeries && _index!.Playable.TryGetValue(u.Id, out var it) && it is Movie;

    /// <summary>What we keep track of across channels: movies, and shows as a whole (not each episode).</summary>
    private static string? TrackKey(Guid id)
        => _index!.Playable.TryGetValue(id, out var it)
            ? (it is Movie ? TitleKeeper.Key(it) : null)
            : (_index.SeriesById.TryGetValue(id, out var s) ? TitleKeeper.Key(s) : null);

    /// <summary>
    /// Mixed channels: is it a show's turn or a movie's? By count alone a few shows never get past hundreds of movies, so
    /// shows are owed about 3% of the turns each, up to a third together. Channels with only one kind are left as they are.
    /// </summary>
    private static List<Unit> ShowsOrRest(IReadOnlyList<Unit> pool, List<Unit> eligible)
    {
        var shows = eligible.Where(u => u.IsSeries).ToList();
        if (shows.Count == 0 || shows.Count == eligible.Count)
        {
            return eligible;
        }

        var count = pool.Count(u => u.IsSeries);
        var share = Math.Max(count / (double)pool.Count, Math.Min(1 / 3.0, 0.03 * count));
        return Random.Shared.NextDouble() < share ? shows : eligible.Where(u => !u.IsSeries).ToList();
    }

    /// <summary>
    /// Whose turn is it? Half the time the show that has waited longest on this channel, so nothing on it is ever left out.
    /// The other half, one that has waited long across the lineup (not counting a channel that plays only that show).
    /// </summary>
    private static Unit FreshestShow(QuasiChannel channel, ChannelState state, List<Unit> shows, DateTime start)
    {
        var all = AllAirings();
        if (Random.Shared.Next(2) == 0)
        {
            DateTime Last(Unit u) => TrackKey(u.Id) is string k && state.History.TryGetValue(k, out var times) && times.Count > 0 ? times.Max() : DateTime.MinValue;
            return shows.OrderBy(Last).ThenBy(_ => Random.Shared.Next()).First();
        }

        var oneShow = _channels!.Where(c => c.Pool.Count == 1 && c.Id != channel.Id).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var real = start.Ticks + GetShift(channel.Id);
        var waited = shows.Select(u => (Unit: u, Gap: TrackKey(u.Id) is string key && all.TryGetValue(key, out var list)
                ? list.Where(a => !oneShow.Contains(a.Channel)).Select(a => Math.Abs(real - a.Real)).DefaultIfEmpty(long.MaxValue).Min()
                : long.MaxValue))
            .OrderByDescending(x => x.Gap).ThenBy(_ => Random.Shared.Next()).ToList();

        // From the half that has waited longest, so the order still changes.
        return waited[Random.Shared.Next((waited.Count + 1) / 2)].Unit;
    }

    /// <summary>Two weeks, or most of the way through the channel's movies when it has fewer than that.</summary>
    private static TimeSpan MovieGapFor(IEnumerable<Unit> pool)
    {
        var ticks = pool.Where(IsMovie).Sum(u => _index!.Playable[u.Id].RunTimeTicks ?? 0);
        return TimeSpan.FromTicks(Math.Min(LongestMovieGap.Ticks, (long)(ticks * 0.75)));
    }

    private static Dictionary<string, List<(string Channel, long Real)>> AllAirings()
    {
        if (_airings is not null)
        {
            return _airings;
        }

        var all = new Dictionary<string, List<(string Channel, long Real)>>(StringComparer.Ordinal);
        foreach (var ch in _channels ?? new List<QuasiChannel>())
        {
            var state = Load(ch.Id);
            SeedHistory(state);
            var shift = GetShift(ch.Id);
            foreach (var (key, times) in state.History)
            {
                if (!all.TryGetValue(key, out var list))
                {
                    all[key] = list = new List<(string Channel, long Real)>();
                }

                list.AddRange(times.Select(t => (ch.Id, t.Ticks + shift)));
            }
        }

        return _airings = all;
    }

    /// <summary>First run after updating: start from what the older version remembered.</summary>
    private static void SeedHistory(ChannelState state)
    {
        if (state.History.Count > 0)
        {
            return;
        }

        foreach (var (id, at) in state.LastAired)
        {
            if (Guid.TryParse(id, out var g) && TrackKey(g) is string key)
            {
                if (!state.History.TryGetValue(key, out var times))
                {
                    state.History[key] = times = new List<DateTime>();
                }

                times.Add(at);
            }
        }
    }

    private static void Remember(QuasiChannel channel, ChannelState state, Guid itemId, DateTime start)
    {
        if (TrackKey(itemId) is not string key)
        {
            return;
        }

        var all = AllAirings(); // before adding, so it isn't counted twice
        if (!state.History.TryGetValue(key, out var times))
        {
            state.History[key] = times = new List<DateTime>();
        }

        times.Add(start);
        if (!all.TryGetValue(key, out var list))
        {
            all[key] = list = new List<(string Channel, long Real)>();
        }

        list.Add((channel.Id, start.Ticks + GetShift(channel.Id)));
    }

    private static TimeSpan SinceOnChannel(QuasiChannel channel, ChannelState state, BaseItem item, DateTime start)
    {
        AllAirings(); // makes sure history is seeded
        return state.History.TryGetValue(TitleKeeper.Key(item), out var times) && times.Count > 0
            ? TimeSpan.FromTicks(times.Min(t => Math.Abs((start - t).Ticks)))
            : TimeSpan.MaxValue;
    }

    private static DateTime LastOn(ChannelState state, Unit u)
    {
        if (!u.IsSeries && _index!.Playable.TryGetValue(u.Id, out var it) && state.History.TryGetValue(TitleKeeper.Key(it), out var times) && times.Count > 0)
        {
            return times.Max();
        }

        return state.LastAired.TryGetValue(u.Id.ToString("N"), out var t) ? t : DateTime.MinValue;
    }

    /// <summary>Time to the nearest airing of this movie on any other channel, before or after.</summary>
    private static TimeSpan FromOtherChannels(QuasiChannel channel, Unit u, DateTime start)
    {
        if (!AllAirings().TryGetValue(TitleKeeper.Key(_index!.Playable[u.Id]), out var list))
        {
            return TimeSpan.MaxValue;
        }

        var real = start.Ticks + GetShift(channel.Id);
        var nearest = long.MaxValue;
        foreach (var (ch, at) in list)
        {
            if (!string.Equals(ch, channel.Id, StringComparison.OrdinalIgnoreCase))
            {
                nearest = Math.Min(nearest, Math.Abs(real - at));
            }
        }

        return TimeSpan.FromTicks(nearest);
    }

    private static Unit FreshestMovie(QuasiChannel channel, List<Unit> movies, DateTime start)
    {
        var spaced = movies.Select(u => (Unit: u, Gap: FromOtherChannels(channel, u, start))).ToList();

        // A weighted channel keeps its ranking; it only steers clear of a movie that's on elsewhere around the same time.
        foreach (var apart in channel.Weights is null ? Apart : Apart[^1..])
        {
            var ok = spaced.Where(x => x.Gap >= apart).Select(x => x.Unit).ToList();
            if (ok.Count > 0)
            {
                return channel.Weights is { } w ? WeightedPick(ok, w) : ok[Random.Shared.Next(ok.Count)];
            }
        }

        return spaced.MaxBy(x => x.Gap).Unit;
    }

    /// <summary>Take back everything remembered about airings after this time (the plan is being thrown away).</summary>
    private static void ForgetAfter(ChannelState state, DateTime schedTime)
    {
        SeedHistory(state);
        foreach (var (key, times) in state.History.ToList())
        {
            times.RemoveAll(t => t > schedTime);
            if (times.Count == 0)
            {
                state.History.Remove(key);
            }
        }

        _airings = null;
    }

    private static void PruneHistory(ChannelState state, DateTime nowSched)
    {
        var old = nowSched - KeepHistory;
        foreach (var (key, times) in state.History.ToList())
        {
            if (times.RemoveAll(t => t < old) > 0 && times.Count == 0)
            {
                state.History.Remove(key);
            }
        }
    }

    /// <summary>Re-plan the whole lineup after what's on now. Channels with the fewest titles choose first, because the big ones have more to work around with.</summary>
    public static int ReplanAll(MediaBrowser.Controller.Library.ILibraryManager library)
    {
        lock (Gate)
        {
            Invalidate();
            var channels = GetChannels(library);
            foreach (var ch in channels)
            {
                var state = Load(ch.Id);
                TrimAfter(state, DateTime.UtcNow.AddTicks(-GetShift(ch.Id)));
                state.Signature = Signature(ch);
            }

            foreach (var ch in channels.OrderBy(c => c.Pool.Count))
            {
                var nowSched = DateTime.UtcNow.AddTicks(-GetShift(ch.Id));
                Ensure(ch, nowSched, nowSched.AddHours(1));
            }

            return channels.Count;
        }
    }

    // ------------------------------------------------------------ time of day

    private static DateTime Local(QuasiChannel channel, DateTime schedTime)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(schedTime.AddTicks(GetShift(channel.Id)), DateTimeKind.Utc), Banner.ResolveTimeZone(Config.TimeZoneId));

    /// <summary>"22:30" -> 22:30, null if it isn't a time.</summary>
    public static TimeSpan? ParseTime(string? s)
        => TimeSpan.TryParseExact(s?.Trim(), new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? t : null;

    private static bool OnDay(string days, DateTime local) => days.Contains((char)('0' + (int)local.DayOfWeek));

    /// <summary>Is this moment inside the block? A block past midnight (22:00 to 02:00) counts from the day it started.</summary>
    public static bool InBlock(string days, TimeSpan from, TimeSpan to, DateTime local)
    {
        var t = local.TimeOfDay;
        if (from < to)
        {
            return OnDay(days, local) && t >= from && t < to;
        }

        return (OnDay(days, local) && t >= from) || (OnDay(days, local.AddDays(-1)) && t < to);
    }

    private static IReadOnlyList<Unit> PoolAt(QuasiChannel channel, DateTime start)
    {
        var blocks = channel.Extras?.DayBlocks;
        if (blocks is null || blocks.Count == 0)
        {
            return channel.Pool;
        }

        var local = Local(channel, start);
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (ParseTime(b.Start) is not TimeSpan from || ParseTime(b.End) is not TimeSpan to || !InBlock(b.Days, from, to, local))
            {
                continue;
            }

            if (!channel.BlockPools.TryGetValue(i, out var units))
            {
                units = ChannelRules.BlockPool(b, channel.Pool, _index!, channel.Extras!.Removed);
                channel.BlockPools[i] = units;
            }

            // Nothing fits (a typo, or the library doesn't have any): better the usual lineup than a dead channel.
            return units.Count > 0 ? units : channel.Pool;
        }

        return channel.Pool;
    }

    private static bool HostIsUp(QuasiChannel channel, DateTime start)
        => channel.Extras is { Host: true } x && ParseTime(x.HostStart) is TimeSpan from
            && InBlock("0123456", from, TimeSpan.FromHours(5), Local(channel, start));

    // ------------------------------------------------------------ marathons and double features

    private static string ExtrasSignature(QuasiChannel channel)
    {
        var x = channel.Extras;
        var clips = Config.Commercials ? $"|ads:{Config.CommercialsFolder}:{Config.CommercialSeconds}:{Config.CommercialsBetweenShows}" : string.Empty;
        return x is null ? clips : clips + $"|x:{x.MarathonDays}:{x.MarathonStart}:{x.MarathonEvery}:{x.DoubleDays}:{x.DoubleStart}:{x.Host}:{x.HostStart}:"
            + string.Join(";", x.DayBlocks.Select(b => $"{b.Days},{b.Start},{b.End},{b.Kind},{b.Value},{b.WholeLibrary}"));
    }

    private static bool EventDue(ChannelState state, string kind, string days, string startAt, string every, DateTime local)
    {
        if (days.Length == 0 || !OnDay(days, local) || ParseTime(startAt) is not TimeSpan from
            || local.TimeOfDay < from || local.TimeOfDay >= from + EventStartsWithin
            || (state.EventDays.TryGetValue(kind, out var done) && done == Day(local)))
        {
            return false;
        }

        return every switch
        {
            "monthly" => local.Day <= 7,
            "biweekly" => DateOnly.FromDateTime(local).DayNumber / 7 % 2 == 0,
            _ => true
        };
    }

    private static string Day(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The next part of a marathon or double feature, starting one if it's time. Null = nothing special on.</summary>
    private static Entry? NextSpecial(QuasiChannel channel, ChannelState state, DateTime start)
    {
        var x = channel.Extras;
        if (x is null)
        {
            state.Queue.Clear();
            return null;
        }

        // Switched off half way through, or a movie left the library.
        state.Queue.RemoveAll(q => !_index!.Playable.ContainsKey(q.ItemId)
            || (q.EventId.StartsWith("marathon:", StringComparison.Ordinal) ? x.MarathonDays : x.DoubleDays).Length == 0);

        if (state.Queue.Count == 0)
        {
            var local = Local(channel, start);
            if (EventDue(state, "marathon", x.MarathonDays, x.MarathonStart, x.MarathonEvery, local))
            {
                PlanMarathon(channel, state, start, local);
            }

            if (state.Queue.Count == 0 && EventDue(state, "double", x.DoubleDays, x.DoubleStart, "weekly", local))
            {
                PlanDouble(channel, state, start, local);
            }
        }

        if (state.Queue.Count == 0)
        {
            return null;
        }

        var next = state.Queue[0];
        state.Queue.RemoveAt(0);
        state.Recent.Add(next.ItemId);
        if (state.Recent.Count > 20)
        {
            state.Recent.RemoveAt(0);
        }

        state.LastAired[next.ItemId.ToString("N")] = start;
        Remember(channel, state, next.ItemId, start);
        var entry = MakeEntry(channel, next.ItemId, next.ItemId, start, state.Entries.Count > 0 ? state.Entries[^1].UnitId : null);
        entry.EventId = next.EventId;
        entry.EventLabel = next.EventLabel;
        return entry;
    }

    /// <summary>Movie series this channel could run: from the TMDb series each movie belongs to, plus your own Jellyfin collections.</summary>
    private static Dictionary<string, (string Name, List<Movie> Movies)> Franchises(QuasiChannel channel)
    {
        var mine = channel.Pool.Where(u => !u.IsSeries).Select(u => u.Id).ToHashSet();
        var removed = channel.Extras?.Removed.ToHashSet() ?? new HashSet<Guid>();
        var found = new Dictionary<string, (string Name, List<Movie> Movies)>(StringComparer.Ordinal);

        void Add(string key, string name, IEnumerable<Movie> members)
        {
            var list = members.Where(m => !removed.Contains(m.Id))
                .GroupBy(TitleKeeper.Key).Select(g => g.FirstOrDefault(m => mine.Contains(m.Id)) ?? g.First()) // one copy of each
                .OrderBy(m => m.PremiereDate ?? new DateTime(Math.Clamp(m.ProductionYear ?? 9999, 1, 9999), 1, 1)).ToList();
            if (list.Count >= 3 && list.Count(m => mine.Contains(m.Id)) >= 3)
            {
                found[key] = (name, list);
            }
        }

        foreach (var g in _index!.Movies.OfType<Movie>().Where(m => SeriesId(m) is not null).GroupBy(m => SeriesId(m)!))
        {
            var name = g.Select(m => m.CollectionName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? g.OrderBy(m => m.ProductionYear ?? 9999).First().Name ?? "Movie";
            Add(g.Key, name, g);
        }

        foreach (var c in _index.Collections.Values)
        {
            Add(c.Id.ToString("N"), c.Name, c.Members.Select(id => _index.Playable.TryGetValue(id, out var i) ? i as Movie : null).OfType<Movie>());
        }

        return found;
    }

    private static string? SeriesId(BaseItem m)
        => m.ProviderIds is not null && m.ProviderIds.TryGetValue("TmdbCollection", out var id) && !string.IsNullOrWhiteSpace(id) ? id : null;

    private static void PlanMarathon(QuasiChannel channel, ChannelState state, DateTime start, DateTime local)
    {
        // Not the same series two channels are running this weekend.
        var elsewhere = (_channels ?? new List<QuasiChannel>()).Where(c => c.Id != channel.Id)
            .SelectMany(c => Load(c.Id).Marathons).Where(m => Math.Abs((m.Value - start).TotalDays) < 3).Select(m => m.Key).ToHashSet();
        var all = Franchises(channel).Where(f => !elsewhere.Contains(f.Key)).ToList();
        if (all.Count == 0)
        {
            return;
        }

        // One that hasn't had a turn yet, else the one that has waited longest.
        var fresh = all.Where(f => !state.Marathons.ContainsKey(f.Key)).ToList();
        var pick = fresh.Count > 0 ? fresh[Random.Shared.Next(fresh.Count)] : all.OrderBy(f => state.Marathons[f.Key]).First();

        state.EventDays["marathon"] = Day(local);
        state.Marathons[pick.Key] = start;
        var name = pick.Value.Name;
        foreach (var tail in new[] { " Collection", " (Collection)" })
        {
            name = name.EndsWith(tail, StringComparison.OrdinalIgnoreCase) ? name[..^tail.Length] : name;
        }

        var n = pick.Value.Movies.Count;
        state.Queue.AddRange(pick.Value.Movies.Select((m, i) => new Queued
        {
            ItemId = m.Id,
            EventId = $"marathon:{Day(local)}:{pick.Key}",
            EventLabel = $"{name.Trim()} Marathon  ·  {i + 1} of {n}"
        }));
    }

    private static void PlanDouble(QuasiChannel channel, ChannelState state, DateTime start, DateTime local)
    {
        var movies = PoolAt(channel, start).Where(IsMovie).ToList();
        var rested = movies.Where(u => SinceOnChannel(channel, state, _index!.Playable[u.Id], start) >= channel.MovieGap).ToList();
        var pool = rested.Count >= 2 ? rested : movies;
        if (pool.Select(u => TitleKeeper.Key(_index!.Playable[u.Id])).Distinct().Count() < 2)
        {
            return;
        }

        var first = _index!.Playable[FreshestMovie(channel, pool, start).Id];
        var firstKey = TitleKeeper.Key(first);
        var others = pool.Select(u => _index.Playable[u.Id]).Where(i => TitleKeeper.Key(i) != firstKey).ToList();

        // Best partner: the other film in the series, else whatever has the most in common.
        double Match(BaseItem i)
        {
            var score = (i.Tags ?? Array.Empty<string>()).Intersect(first.Tags ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase).Count()
                + (0.5 * (i.Genres ?? Array.Empty<string>()).Intersect(first.Genres ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase).Count());
            if (SeriesId(i) is string s && s == SeriesId(first))
            {
                score += 100 - Math.Abs((i.ProductionYear ?? 0) - (first.ProductionYear ?? 0));
            }

            return score + Random.Shared.NextDouble();
        }

        var second = others.MaxBy(Match)!;
        if (SeriesId(second) is string same && same == SeriesId(first) && (second.ProductionYear ?? 0) < (first.ProductionYear ?? 0))
        {
            (first, second) = (second, first);
        }

        state.EventDays["double"] = Day(local);
        var id = $"double:{Day(local)}:";
        state.Queue.Add(new Queued { ItemId = first.Id, EventId = id, EventLabel = "Double Feature  ·  1 of 2" });
        state.Queue.Add(new Queued { ItemId = second.Id, EventId = id, EventLabel = "Double Feature  ·  2 of 2" });
    }

    /// <summary>The plan from entry <paramref name="cut"/> on is being thrown away. An event that has already started keeps
    /// its remaining movies; one that hasn't is planned again from scratch.</summary>
    private static void RequeueEvents(ChannelState state, int cut)
    {
        var started = state.Entries.Take(cut).Where(e => e.EventId is not null).Select(e => e.EventId!).ToHashSet();
        var dropped = state.Entries.Skip(cut).Where(e => e.EventId is not null).ToList();
        var ahead = dropped.Where(e => started.Contains(e.EventId!))
            .Select(e => new Queued { ItemId = e.ItemId, EventId = e.EventId!, EventLabel = e.EventLabel ?? string.Empty }).ToList();
        var rest = state.Queue.Where(q => started.Contains(q.EventId)).ToList();

        foreach (var id in dropped.Select(e => e.EventId!).Concat(state.Queue.Select(q => q.EventId)).Distinct().Where(id => !started.Contains(id)))
        {
            var parts = id.Split(':', 3);
            if (state.EventDays.TryGetValue(parts[0], out var day) && day == parts[1])
            {
                state.EventDays.Remove(parts[0]);
            }

            if (parts[0] == "marathon")
            {
                state.Marathons.Remove(parts[2]);
            }
        }

        state.Queue = ahead.Concat(rest).ToList();
    }
}
