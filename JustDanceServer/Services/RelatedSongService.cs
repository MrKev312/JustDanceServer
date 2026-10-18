using System.Collections.Immutable;

namespace JustDanceServer.Services;

public interface IRelatedSongService : ILoadService
{
    IReadOnlyDictionary<Guid, ImmutableArray<Guid>> RelatedSongs { get; }
}

/// <summary>Local, catalog-only recommendations. Never reads player or session history.</summary>
public sealed class RelatedSongService(IMapService maps, ILogger<RelatedSongService> logger) : IRelatedSongService
{
    private const int CandidateCount = 50;

    private static readonly IReadOnlyDictionary<string, double> CategoryWeights =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["artist"] = 5,
            ["opus"] = 4,
            ["danceGenre"] = 3,
            ["musicalGenre"] = 3,
            ["mood"] = 2,
            ["decades"] = 2,
            ["difficulty"] = 1,
            ["intensity"] = 1,
            ["choreoSettings"] = 1,
            ["language"] = 0.5
        };

    public IReadOnlyDictionary<Guid, ImmutableArray<Guid>> RelatedSongs { get; private set; }
        = ImmutableDictionary<Guid, ImmutableArray<Guid>>.Empty;

    public Task LoadData()
    {
        var songs = maps.Maps.Select(pair => new
        {
            Id = pair.Key,
            Categories = pair.Value.Song.TagIds
                .Where(tag => tag.TagGuid != Guid.Empty && CategoryWeights.ContainsKey(tag.Tag.Category))
                .GroupBy(tag => tag.Tag.Category, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(tag => tag.TagGuid).ToHashSet(),
                    StringComparer.OrdinalIgnoreCase)
        }).OrderBy(song => song.Id).ToArray();

        var related = ImmutableDictionary.CreateBuilder<Guid, ImmutableArray<Guid>>();

        foreach (var source in songs)
        {
            // Zero-score candidates fill sparse/untagged songs too. Never fabricate
            // duplicates or self-links just to reach a minimum in a tiny catalog.
            related[source.Id] = [.. songs.Where(candidate => candidate.Id != source.Id)
                .Select(candidate => new
                {
                    candidate.Id,
                    Score = source.Categories.Sum(category =>
                    {
                        if (!candidate.Categories.TryGetValue(category.Key, out HashSet<Guid>? other))
                            return 0;

                        int overlap = category.Value.Count(other.Contains);
                        return CategoryWeights[category.Key] * overlap / (category.Value.Count + other.Count - overlap);
                    }),
                    Tie = StableContentId.Hash($"related-v1|{source.Id:N}|{candidate.Id:N}")
                })
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.Tie, StringComparer.Ordinal)
                .Take(CandidateCount)
                .Select(candidate => candidate.Id)];
        }

        RelatedSongs = related.ToImmutable();

        if (songs.Length is > 0 and < 5)
            logger.LogWarning("Only {Count} maps loaded; four distinct related songs per map require at least five maps", songs.Length);

        logger.LogInformation("Generated local related-song recommendations for {Count} maps", songs.Length);
        return Task.CompletedTask;
    }
}
