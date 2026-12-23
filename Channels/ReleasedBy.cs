using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// Who released (and made) each movie, from Wikidata by IMDb id. Jellyfin only stores production companies, and not
/// always all of them, so a studio rule for a company like A24 would miss movies it distributed (Midsommar, The Witch).
/// Looked up in the background and saved; studio rules read the saved copy and never wait on the network.
/// </summary>
public sealed class ReleasedBy : BackgroundService
{
    private const string Endpoint = "https://query.wikidata.org/sparql";
    private const int BatchSize = 150;

    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan RecheckFound = TimeSpan.FromDays(60);
    private static readonly TimeSpan RecheckEmpty = TimeSpan.FromDays(7); // new movies get filled in over time
    private static readonly Regex ImdbId = new("^tt[0-9]{5,12}$", RegexOptions.Compiled);

    // Replaced as a whole, never edited, so readers need no lock.
    private static volatile IReadOnlyDictionary<string, Entry>? _saved;

    private readonly ILibraryManager _library;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<ReleasedBy> _logger;

    public ReleasedBy(ILibraryManager library, IHttpClientFactory http, ILogger<ReleasedBy> logger)
    {
        _library = library;
        _http = http;
        _logger = logger;
    }

    private static string CacheFile => Path.Combine(ChannelScheduler.BaseDir(), "released-by.json");

    /// <summary>Jellyfin's studios for a title plus, for movies, the companies Wikidata credits with making or releasing it.</summary>
    public static string[] Studios(BaseItem item)
    {
        var own = item.Studios ?? Array.Empty<string>();
        if (item is not Movie || Id(item) is not string id || !Saved().TryGetValue(id, out var entry) || entry.Names.Count == 0)
        {
            return own;
        }

        return own.Concat(entry.Names).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let Jellyfin finish starting first.
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Update(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "QuasiTV: looking up who released your movies failed; trying again later");
                }

                await Task.Delay(CheckEvery, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private async Task Update(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var saved = Saved();
        var due = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie },
                Recursive = true,
                IsVirtualItem = false
            })
            .Select(Id)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => !saved.TryGetValue(id, out var e) || now - e.FetchedUtc > (e.Names.Count > 0 ? RecheckFound : RecheckEmpty))
            .ToList();
        if (due.Count == 0)
        {
            return;
        }

        using var client = _http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ChannelFree/1.0 (Jellyfin plugin; github.com/goondocklabs/ChannelFree)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/sparql-results+json");

        var next = new Dictionary<string, Entry>(saved, StringComparer.OrdinalIgnoreCase);
        var done = 0;
        foreach (var batch in due.Chunk(BatchSize))
        {
            var found = await Fetch(client, batch, ct).ConfigureAwait(false);
            if (found is null)
            {
                break; // busy or down: keep what we have, the rest waits for the next round
            }

            foreach (var id in batch)
            {
                next[id] = new Entry { FetchedUtc = now, Names = found.TryGetValue(id, out var names) ? names : new List<string>() };
            }

            done += batch.Length;
            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }

        if (done == 0)
        {
            return;
        }

        _saved = next;
        Save(next);
        ChannelScheduler.Invalidate(); // channels re-read their rules; changed ones re-plan on their own
        _logger.LogInformation("QuasiTV: looked up who released {Done} of {Due} movies", done, due.Count);
    }

    private async Task<Dictionary<string, List<string>>?> Fetch(HttpClient client, IReadOnlyList<string> ids, CancellationToken ct)
    {
        // P750 = distributed by, P272 = production company, P345 = IMDb id. Ids were checked against ImdbId, so they're safe to inline.
        var query = "SELECT DISTINCT ?i ?l WHERE { VALUES ?i { " + string.Join(' ', ids.Select(i => $"\"{i}\"")) + " } "
            + "?f wdt:P345 ?i . { ?f wdt:P750 ?c } UNION { ?f wdt:P272 ?c } ?c rdfs:label ?l . FILTER(LANG(?l) IN (\"en\", \"mul\")) }";
        using var body = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("query", query) });
        using var response = await client.PostAsync(new Uri(Endpoint), body, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            _logger.LogInformation("QuasiTV: Wikidata answered {Status}; trying again later", (int)response.StatusCode);
            return null;
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in doc.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray())
        {
            var id = row.GetProperty("i").GetProperty("value").GetString();
            var name = row.GetProperty("l").GetProperty("value").GetString()?.Trim();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
            {
                continue;
            }

            if (!found.TryGetValue(id, out var names))
            {
                found[id] = names = new List<string>();
            }

            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }
        }

        return found;
    }

    private static string? Id(BaseItem item)
        => item.ProviderIds is not null && item.ProviderIds.TryGetValue("Imdb", out var id) && id is not null && ImdbId.IsMatch(id) ? id : null;

    private static IReadOnlyDictionary<string, Entry> Saved()
    {
        if (_saved is { } ready)
        {
            return ready;
        }

        var loaded = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(CacheFile))
            {
                foreach (var (id, entry) in JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(CacheFile)) ?? new())
                {
                    loaded[id] = entry;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // unreadable: start over, it gets looked up again
        }

        _saved = loaded;
        return loaded;
    }

    private void Save(Dictionary<string, Entry> entries)
    {
        try
        {
            Directory.CreateDirectory(ChannelScheduler.BaseDir());
            var temp = CacheFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(entries));
            File.Move(temp, CacheFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "QuasiTV: couldn't save who released your movies");
        }
    }

    public sealed class Entry
    {
        public DateTime FetchedUtc { get; set; }

        public List<string> Names { get; set; } = new();
    }
}
