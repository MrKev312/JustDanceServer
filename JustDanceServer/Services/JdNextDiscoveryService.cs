using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.Utilities;

using Microsoft.EntityFrameworkCore;

using System.Collections.Immutable;

namespace JustDanceServer.Services;

public interface IJdNextDiscoveryService
{
    Task<DiscoveryRecommendations> GetRecommendationsAsync(PlayerRequestContext context);
    Task<PlaylistDB> GetPlaylistDBAsync(string platform, Guid? profileId);
    Task<ActivityPageResponse> GetActivityPageAsync(PlayerRequestContext context);
    Task<ImmutableArray<Guid>> GetNextStepsAsync(Guid? profileId);
}

public sealed record DiscoveryRecommendation(string Id, DateTimeOffset ModifiedAt);

public sealed record DiscoveryRecommendations(IReadOnlyDictionary<string, DiscoveryRecommendation[]> Recommendations);

/// <summary>
/// Projects saved preferences and aggregate statistics onto the client's native discovery contracts.
/// This service is request-scoped and neither records nor reads session play history.
/// </summary>
public sealed class JdNextDiscoveryService(
    UserDataContext database,
    IMapService maps,
    IRelatedSongService related,
    IPlaylistService playlists,
    IActivityPageService activityPages,
    IMenuService menus,
    ILocalizedStringService text,
    TimeProvider clock) : IJdNextDiscoveryService
{
    private sealed record DynamicPlaylist(string Name, string Source, int Title, int Description)
    {
        public Guid Id => StableContentId.Create($"dynamic-playlist:{Name}");
    }

    private sealed record Rankings(ImmutableArray<Guid> Personal, ImmutableArray<Guid> World,
        ImmutableArray<Guid> Country, Dictionary<Guid, long> PlaylistPlays, Dictionary<Guid, long> CountryPlaylistPlays);

    private static readonly DynamicPlaylist[] DynamicPlaylists =
    [
        new("RecoForYou", "reco-for-you", 1158, 1159),
        new("LastSession", "last-played", 1160, 1161),
        new("TopWorld", "reco-top-world", 1156, 1157)
    ];

    private readonly Dictionary<Guid, Task<Rankings>> snapshots = [];

    public async Task<ImmutableArray<Guid>> GetNextStepsAsync(Guid? profileId)
        => (await GetRankingsAsync(profileId)).Personal;

    public async Task<PlaylistDB> GetPlaylistDBAsync(string platform, Guid? profileId)
    {
        PlaylistDB response = playlists.GetPlaylistDB(platform);
        Rankings ranking = await GetRankingsAsync(profileId);

        if (maps.Maps.Count < 2)
            return response;

        foreach (DynamicPlaylist definition in DynamicPlaylists)
        {
            // The full local pool is intentional: the client's listSource selects
            // and sorts it. LastSession uses existing client progression history.
            ImmutableArray<Guid> candidates = definition.Source == "reco-for-you" ? ranking.Personal : ranking.World;
            response.Playlists.Add(definition.Id, new JustDancePlaylist
            {
                Guid = definition.Id,
                PlaylistName = definition.Name,
                ListSource = definition.Source,
                LocalizedTitle = definition.Title,
                LocalizedDescription = definition.Description,
                Assets = playlists.GetPlaylistAssets(platform, definition.Name),
                ItemList = [.. candidates.Select(id => new Itemlist { Id = id, Type = "map" })]
            });
            response.DynamicPlaylists.Add(definition.Id);
            response.PlaylistsOffers.AvailablePlaylists.Add(definition.Id);
            response.PlaylistsOffers.VisiblePlaylists.Add(definition.Id);
        }

        return response;
    }

    public async Task<ActivityPageResponse> GetActivityPageAsync(PlayerRequestContext context)
    {
        Rankings ranking = await GetRankingsAsync(context.ProfileId);
        IReadOnlyList<MenuRow> rows = await menus.GetRowsAsync("jdnext-activity", context);
        rows = [.. rows.Select(row => row.Policy == RecommendationPolicy.ForYou
            ? row with { MapNames = [.. ranking.Personal.Take(row.MapNames.Length).Select(id => maps.Maps[id].Song.MapName)] }
            : row)];

        ActivityPageResponse page = MenuProjection.AddRows(activityPages.ActivityPage, rows, maps);
        var categories = page.Categories.ToBuilder();

        Guid playlistCategoryId = StableContentId.Create("discovery:playlists-for-you");
        categories.TryAdd(playlistCategoryId, new CarouselCategory
        {
            CategoryName = "Recommended playlists",
            TitleId = text.GetTextTag("discovery.for-you")
                ?? throw new InvalidOperationException("Missing discovery text alias 'discovery.for-you'."),
            RecommendedItemType = "playlist",
            ListSource = "reco-for-you",
            // Also supply a materialized list for the older carousel/v3 adapter.
            ItemList = [.. RankPlaylists(ranking.Personal, ImmutableDictionary<Guid, long>.Empty)
                .Select(id => new MapTag { Guid = id })]
        });

        // The native carousel factory only renders maps and playlists, not artist
        // or genre items. Project those interests into playable, GUID-tagged rows.
        // Include every eligible tag so category IDs remain stable across profiles.
        foreach (Tag tag in RankTags(ranking.Personal, "artist", "musicalGenre", "decades"))
        {
            ImmutableList<MapTag> candidates = [.. ranking.Personal
                .Where(id => maps.Maps[id].Song.TagIds.Any(value => value.TagGuid == tag.TagGuid))
                .Select(id => new MapTag { Guid = id })];

            if (candidates.Count < 2)
                continue;

            Guid categoryId = StableContentId.Create($"discovery:tag:{tag.TagGuid:N}");
            categories.TryAdd(categoryId, new CarouselCategory
            {
                CategoryName = $"Recommended {tag.Category}: {tag.TagName}",
                TitleId = tag.LocId,
                ItemList = candidates
            });
        }

        return page with { Categories = categories.ToImmutable() };
    }

    public async Task<DiscoveryRecommendations> GetRecommendationsAsync(PlayerRequestContext context)
    {
        Rankings ranking = await GetRankingsAsync(context.ProfileId);
        ActivityPageResponse page = await GetActivityPageAsync(context);
        DateTimeOffset modifiedAt = clock.GetUtcNow();
        Dictionary<string, DiscoveryRecommendation[]> response = [];

        AddRanks("reco-for-you", ranking.Personal, ImmutableDictionary<Guid, long>.Empty);
        AddRanks("reco-top-world", ranking.World, ranking.PlaylistPlays);
        AddRanks("reco-top-country", ranking.Country, ranking.CountryPlaylistPlays);

        Dictionary<Guid, double> relevance = Scores(ranking.Personal);
        response["categories"] = Entries(page.Categories
            .OrderByDescending(pair => CategoryScore(pair.Value, relevance))
            .ThenBy(pair => pair.Key)
            .Select(pair => pair.Key.ToString()));

        return new DiscoveryRecommendations(response);

        DiscoveryRecommendation[] Entries(IEnumerable<string> ids)
            => [.. ids.Distinct(StringComparer.OrdinalIgnoreCase).Select(id => new DiscoveryRecommendation(id, modifiedAt))];

        void AddRanks(string source, ImmutableArray<Guid> songs, IReadOnlyDictionary<Guid, long> plays)
        {
            response[$"map-{source}"] = Entries(songs.Select(id => id.ToString()));
            response[$"playlist-{source}"] = Entries(RankPlaylists(songs, plays).Select(id => id.ToString()));
            response[$"artist-{source}"] = Entries(RankTags(songs, "artist").Select(tag => tag.TagName));
            response[$"genre-{source}"] = Entries(RankTags(songs, "musicalGenre", "decades").Select(tag => tag.TagName));
        }
    }

    private Task<Rankings> GetRankingsAsync(Guid? profileId)
    {
        Guid key = profileId ?? Guid.Empty;
        if (!snapshots.TryGetValue(key, out Task<Rankings>? task))
            snapshots[key] = task = BuildRankingsAsync(profileId);

        return task;
    }

    private async Task<Rankings> BuildRankingsAsync(Guid? profileId)
    {
        Dictionary<string, Guid> ids = maps.Maps.ToDictionary(pair => pair.Value.Song.MapName, pair => pair.Key,
            StringComparer.OrdinalIgnoreCase);
        Dictionary<string, long> plays = await database.MapScores.AsNoTracking().GroupBy(score => score.MapName)
            .Select(group => new { Name = group.Key, Count = group.Sum(score => (long)score.PlayCount) })
            .ToDictionaryAsync(row => row.Name, row => row.Count, StringComparer.OrdinalIgnoreCase);
        Dictionary<Guid, long> playlistPlays = await database.PlaylistScores.AsNoTracking().GroupBy(score => score.PlaylistId)
            .Select(group => new { Id = group.Key, Count = group.Sum(score => (long)score.PlayCount) })
            .ToDictionaryAsync(row => row.Id, row => row.Count);

        int? country = profileId.HasValue ? await database.PlayerMetadata.AsNoTracking()
            .Where(player => player.ProfileId == profileId).Select(player => (int?)player.CountryId).FirstOrDefaultAsync() : null;
        Dictionary<string, long> countryPlays = plays;
        Dictionary<Guid, long> countryPlaylistPlays = playlistPlays;

        if (country is > 0)
        {
            countryPlays = await (from score in database.MapScores.AsNoTracking()
                                  join player in database.PlayerMetadata.AsNoTracking() on score.ProfileId equals player.ProfileId
                                  where player.CountryId == country
                                  group score by score.MapName into grouped
                                  select new { Name = grouped.Key, Count = grouped.Sum(score => (long)score.PlayCount) })
                .ToDictionaryAsync(row => row.Name, row => row.Count, StringComparer.OrdinalIgnoreCase);
            countryPlaylistPlays = await (from score in database.PlaylistScores.AsNoTracking()
                                          join player in database.PlayerMetadata.AsNoTracking() on score.ProfileId equals player.ProfileId
                                          where player.CountryId == country
                                          group score by score.PlaylistId into grouped
                                          select new { Id = grouped.Key, Count = grouped.Sum(score => (long)score.PlayCount) })
                .ToDictionaryAsync(row => row.Id, row => row.Count);
        }

        ImmutableArray<Guid> world = Order(plays);
        ImmutableArray<Guid> countryOrder = Order(countryPlays);
        Dictionary<Guid, double> affinity = [];

        if (profileId.HasValue)
        {
            string[] favorites = await database.PlayerMapFavorites.AsNoTracking()
                .Where(favorite => favorite.ProfileId == profileId).Select(favorite => favorite.MapName).ToArrayAsync();
            var scores = await database.MapScores.AsNoTracking().Where(score => score.ProfileId == profileId && score.PlayCount > 0)
                .Select(score => new { score.MapName, score.PlayCount }).ToArrayAsync();

            foreach (var score in scores)
                if (ids.TryGetValue(score.MapName, out Guid id))
                    affinity[id] = Math.Log2(1 + (double)score.PlayCount);

            foreach (string favorite in favorites)
                if (ids.TryGetValue(favorite, out Guid id))
                    affinity[id] = affinity.GetValueOrDefault(id) + 5;
        }

        Dictionary<Guid, double> personalScores = [];
        foreach ((Guid seed, double weight) in affinity)
        {
            personalScores[seed] = personalScores.GetValueOrDefault(seed) + weight;
            if (!related.RelatedSongs.TryGetValue(seed, out ImmutableArray<Guid> neighbors))
                continue;

            for (int i = 0; i < neighbors.Length; i++)
                personalScores[neighbors[i]] = personalScores.GetValueOrDefault(neighbors[i]) + weight / (i + 2);
        }

        // No recently-played exclusions: Next Steps uses this same complete pool.
        ImmutableArray<Guid> personal = Diversify(world.OrderByDescending(id => personalScores.GetValueOrDefault(id)));
        return new Rankings(personal, world, countryOrder, playlistPlays, countryPlaylistPlays);

        ImmutableArray<Guid> Order(IReadOnlyDictionary<string, long> counts)
            => [.. ids.OrderByDescending(pair => counts.GetValueOrDefault(pair.Key))
                .ThenByDescending(pair => plays.GetValueOrDefault(pair.Key))
                .ThenBy(pair => StableContentId.Hash($"discovery-v1|{pair.Value:N}"), StringComparer.Ordinal)
                .Select(pair => pair.Value)];
    }

    private ImmutableArray<Guid> Diversify(IEnumerable<Guid> candidates)
    {
        HashSet<string> families = new(StringComparer.OrdinalIgnoreCase);
        List<Guid> first = [];
        List<Guid> variants = [];

        foreach (Guid id in candidates)
        {
            var song = maps.Maps[id].Song;
            string family = string.IsNullOrWhiteSpace(song.ParentMapName) ? song.MapName : song.ParentMapName;
            (families.Add(family) ? first : variants).Add(id);
        }

        return [.. first, .. variants];
    }

    private IEnumerable<Guid> RankPlaylists(ImmutableArray<Guid> songs, IReadOnlyDictionary<Guid, long> plays)
    {
        Dictionary<Guid, double> relevance = Scores(songs);
        IEnumerable<Guid> curated = playlists.PlaylistDB.Playlists
            .Where(pair => !pair.Value.Hidden && pair.Value.ItemList.Any(item => maps.Maps.ContainsKey(item.Id)))
            .OrderByDescending(pair => plays.GetValueOrDefault(pair.Key))
            .ThenByDescending(pair => MeanRelevance(pair.Value.ItemList.Select(item => item.Id), relevance))
            .ThenBy(pair => pair.Key).Select(pair => pair.Key);

        return maps.Maps.Count >= 2 ? DynamicPlaylists.Select(value => value.Id).Concat(curated) : curated;
    }

    private IEnumerable<Tag> RankTags(ImmutableArray<Guid> songs, params string[] categories)
    {
        Dictionary<Guid, double> relevance = Scores(songs);
        return songs.SelectMany(id => maps.Maps[id].Song.TagIds
                .Where(tag => tag.TagGuid != Guid.Empty
                    && categories.Contains(tag.Tag.Category, StringComparer.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(tag.Tag.TagName))
                .DistinctBy(tag => tag.TagGuid).Select(tag => new { tag.Tag, Score = relevance[id] }))
            .GroupBy(value => value.Tag.TagGuid)
            .OrderByDescending(group => group.Sum(value => value.Score) / Math.Sqrt(group.Count()))
            .ThenBy(group => group.Key)
            .Select(group => group.First().Tag);
    }

    private double CategoryScore(ICategory category, IReadOnlyDictionary<Guid, double> relevance)
    {
        if (category is BannerCategory banner)
            return banner.Item?.Type == "map" ? relevance.GetValueOrDefault(banner.Item.Id.Guid) : 0;

        if (category is not CarouselCategory carousel)
            return 0;

        if (carousel.RecommendedItemType != "map")
            return carousel.ListSource == "reco-for-you" ? 1 : 0;

        IEnumerable<Guid> candidates = carousel.ItemList is null ? maps.Maps.Keys : carousel.ItemList.Select(item => item.Guid);
        foreach (var filter in carousel.Filters ?? [])
        {
            if (filter.IncludedTags is { Count: > 0 })
                candidates = candidates.Where(id => maps.Maps.TryGetValue(id, out var map)
                    && map.Song.TagIds.Any(tag => filter.IncludedTags.Any(included => included.TagGuid == tag.TagGuid)));
            if (filter.ExcludedTags is { Count: > 0 })
                candidates = candidates.Where(id => maps.Maps.TryGetValue(id, out var map)
                    && !map.Song.TagIds.Any(tag => filter.ExcludedTags.Any(excluded => excluded.TagGuid == tag.TagGuid)));
        }

        return MeanRelevance(candidates, relevance);
    }

    private static Dictionary<Guid, double> Scores(ImmutableArray<Guid> ranking)
        => ranking.Select((id, index) => (id, score: 1.0 / (index + 1))).ToDictionary(pair => pair.id, pair => pair.score);

    private static double MeanRelevance(IEnumerable<Guid> ids, IReadOnlyDictionary<Guid, double> relevance)
        => ids.Distinct().Where(relevance.ContainsKey).Select(id => relevance[id]).DefaultIfEmpty(0).Average();
}
