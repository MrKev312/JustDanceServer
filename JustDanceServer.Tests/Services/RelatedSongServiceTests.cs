using JustDanceServer.Configuration;
using JustDanceServer.Controllers.prod_next.just_dance.com.recommendation.v3;
using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.Services;
using JustDanceServer.Utilities;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Moq;

using System.Collections.Immutable;
using System.Text.Json;

namespace JustDanceServer.Tests.Services;

public sealed class RelatedSongServiceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(60)]
    public async Task GeneratesDistinctLocalCandidatesAtStartup(int count)
    {
        var (service, _) = Create(count);
        await service.LoadData();

        Assert.Equal(count, service.RelatedSongs.Count);

        foreach ((Guid source, ImmutableArray<Guid> candidates) in service.RelatedSongs)
        {
            Assert.Equal(Math.Min(50, count - 1), candidates.Length);
            Assert.DoesNotContain(source, candidates);
            Assert.Equal(candidates.Length, candidates.Distinct().Count());
            Assert.All(candidates, id => Assert.True(service.RelatedSongs.ContainsKey(id)));
        }

        string first = JsonSerializer.Serialize(service.RelatedSongs);
        await service.LoadData();
        Assert.Equal(first, JsonSerializer.Serialize(service.RelatedSongs));
    }

    [Fact]
    public async Task UsesGuidTagsAndIgnoresStringTags()
    {
        var (service, maps) = Create(6);
        Guid[] ids = maps.Keys.ToArray();
        GuidTag artist = new(new Tag
        {
            TagGuid = Guid.NewGuid(),
            Category = "artist",
            TagName = "Artist",
            LocId = new LocalizedString(0, string.Empty)
        });

        foreach (Guid id in ids.Take(2))
            maps[id] = maps[id] with { Song = maps[id].Song with { TagIds = [artist] } };

        await service.LoadData();
        Assert.Equal(ids[1], service.RelatedSongs[ids[0]][0]);
        string original = JsonSerializer.Serialize(service.RelatedSongs);

        foreach (Guid id in ids)
            maps[id] = maps[id] with { Song = maps[id].Song with { Tags = ["Main", "songpack_year5", id.ToString()] } };

        await service.LoadData();
        Assert.Equal(original, JsonSerializer.Serialize(service.RelatedSongs));
    }

    [Theory]
    [InlineData("localhost:1234", "https://localhost:1234")]
    [InlineData("http://localhost:1234/", "http://localhost:1234")]
    public async Task WireContractsUseLocalUrlAndUnfilteredGuidCandidates(string host, string expected)
    {
        var (service, _) = Create(6);
        await service.LoadData();
        ImmutableArray<Guid> candidates = [.. service.RelatedSongs.Keys.Order()];
        Mock<IJdNextDiscoveryService> discovery = new();
        discovery.Setup(value => value.GetNextStepsAsync(null)).ReturnsAsync(candidates);
        RelatedSongsController controller = new(service, Options.Create(new UrlSettings { HostUrl = host }),
            discovery.Object, Mock.Of<ISessionManager>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        ContentResult url = Assert.IsType<ContentResult>(controller.GetRelatedSongsUrl());
        Assert.Equal("text/plain", url.ContentType);
        Assert.Equal($"{expected}/recommendation/v3/related-songs/database", url.Content);

        Assert.Same(service.RelatedSongs, Assert.IsType<OkObjectResult>(controller.GetRelatedSongsDatabase()).Value);
        using JsonDocument body = JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await controller.GetNextSteps()).Value));
        Assert.Equal(candidates.ToArray(), body.RootElement.GetProperty("mapnames").EnumerateArray().Select(value => value.GetGuid()).ToArray());
    }

    private static (RelatedSongService Service, OrderedDictionary<Guid, ServerMap> Maps) Create(int count)
    {
        OrderedDictionary<Guid, JustDanceSongDBEntry> songs = [];
        for (int i = 0; i < count; i++)
            songs.Add(StableContentId.Create($"song-{i}"), new JustDanceSongDBEntry
            {
                MapName = $"song-{i}",
                DanceVersionLocId = new LocalizedString(0, string.Empty)
            });

        var maps = songs.ToServerMaps();
        Mock<IMapService> mapService = new();
        mapService.SetupGet(value => value.Maps).Returns(maps);
        return (new RelatedSongService(mapService.Object, NullLogger<RelatedSongService>.Instance), maps);
    }
}
