using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;
using JustDanceServer.Utilities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Moq;

using System.Collections.Immutable;
using System.Text.Json;

namespace JustDanceServer.Tests.Services;

public sealed class JdNextDiscoveryServiceTests
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new GuidTagConverter(Mock.Of<ITagService>(), Mock.Of<ILocalizedStringService>()) }
    };

    [Fact]
    public async Task PreferencesArePrivateAndNextStepsNeverExcludesPlayedMapsOrWritesHistory()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        var test = fixture.Test;
        await test.Preferences.SetFavoriteAsync(test.Player, "Alpha", true);
        await test.Preferences.SetFavoriteAsync(test.OtherPlayer, "Beta", true);
        test.Db.MapScores.Add(new MapStats { ProfileId = test.Player, MapName = "Alpha", PlayCount = 20 });
        await test.Db.SaveChangesAsync();
        test.Db.ChangeTracker.Clear();

        var first = await fixture.Service.GetNextStepsAsync(test.Player);
        var second = await fixture.Service.GetNextStepsAsync(test.OtherPlayer);
        Assert.Equal(Id("Alpha"), first[0]);
        Assert.Equal(Id("Beta"), second[0]);
        Assert.Equal(6, first.Length);
        Assert.Equal(6, second.Length);
        Assert.Equal(first.Order(), fixture.Maps.Keys.Order());
        Assert.Empty(await test.Db.PlayerMapPlays.ToArrayAsync());
        Assert.Empty(test.Db.ChangeTracker.Entries());
        Assert.Equal(1, await test.Db.MapScores.CountAsync());
    }

    [Fact]
    public async Task AllRankingFamiliesUseValidIdsAndStringTagNames()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Alpha", true);

        var response = await fixture.Service.GetRecommendationsAsync(fixture.Context);
        string[] sources = ["reco-for-you", "reco-top-world", "reco-top-country"];
        foreach (string source in sources)
        {
            Assert.Equal(6, response.Recommendations[$"map-{source}"].Length);
            Assert.All(response.Recommendations[$"map-{source}"], item => Assert.True(fixture.Maps.ContainsKey(Guid.Parse(item.Id))));
            Assert.Contains(response.Recommendations[$"artist-{source}"], item => item.Id == "Artist A");
            Assert.Contains(response.Recommendations[$"genre-{source}"], item => item.Id == "Pop");
        }

        Assert.Equal("Artist A", response.Recommendations["artist-reco-for-you"][0].Id);
        PlaylistDB playlists = await fixture.Service.GetPlaylistDBAsync("NX", fixture.Test.Player);
        Assert.All(response.Recommendations["playlist-reco-for-you"], item => Assert.True(playlists.Playlists.ContainsKey(Guid.Parse(item.Id))));
        ActivityPageResponse page = await fixture.Service.GetActivityPageAsync(fixture.Context);
        Assert.Equal(page.Categories.Keys.Order(), response.Recommendations["categories"].Select(item => Guid.Parse(item.Id)).Order());

        string json = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using JsonDocument parsed = JsonDocument.Parse(json);
        var entry = parsed.RootElement.GetProperty("recommendations").GetProperty("artist-reco-for-you")[0];
        Assert.Equal("Artist A", entry.GetProperty("id").GetString());
        Assert.Equal(TimeSpan.Zero, entry.GetProperty("modifiedAt").GetDateTimeOffset().Offset);
    }

    [Fact]
    public async Task CountryAndWorldRankingsUseSavedAggregateStatistics()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        var test = fixture.Test;
        test.Db.PlayerMetadata.AddRange(
            new PlayerMetadata { ProfileId = test.Player, CountryId = 1 },
            new PlayerMetadata { ProfileId = test.OtherPlayer, CountryId = 2 });
        test.Db.MapScores.AddRange(
            new MapStats { ProfileId = test.Player, MapName = "Alpha", PlayCount = 2 },
            new MapStats { ProfileId = test.OtherPlayer, MapName = "Beta", PlayCount = 20 });
        await test.Db.SaveChangesAsync();

        var response = await fixture.Service.GetRecommendationsAsync(fixture.Context);
        Assert.Equal(Id("Beta").ToString(), response.Recommendations["map-reco-top-world"][0].Id);
        Assert.Equal(Id("Alpha").ToString(), response.Recommendations["map-reco-top-country"][0].Id);
    }

    [Theory]
    [InlineData("NX")]
    [InlineData("PC")]
    [InlineData("PS5")]
    [InlineData("XboxScarlett")]
    public async Task DynamicPlaylistsStayInResponseWithNativeSourcesAndPlatformAssets(string platform)
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        string before = JsonSerializer.Serialize(fixture.Baseline, SerializerOptions);
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Alpha", true);
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.OtherPlayer, "Beta", true);

        PlaylistDB first = await fixture.Service.GetPlaylistDBAsync(platform, fixture.Test.Player);
        PlaylistDB second = await fixture.Service.GetPlaylistDBAsync(platform, fixture.Test.OtherPlayer);
        Assert.Equal(3, first.DynamicPlaylists.Count);
        Assert.Equal(before, JsonSerializer.Serialize(fixture.Baseline, SerializerOptions));
        Assert.Single(fixture.Playlists.Object.Playlists);
        Assert.Equal(Id("Alpha"), first.Playlists.Values.Single(value => value.PlaylistName == "RecoForYou").ItemList[0].Id);
        Assert.Equal(Id("Beta"), second.Playlists.Values.Single(value => value.PlaylistName == "RecoForYou").ItemList[0].Id);

        foreach (Guid id in first.DynamicPlaylists)
        {
            var playlist = first.Playlists[id];
            Assert.Contains(playlist.ListSource, new[] { "reco-for-you", "last-played", "reco-top-world" });
            Assert.Contains($"/{platform}/", playlist.Assets.En.Cover);
            Assert.Contains(id, first.PlaylistsOffers.AvailablePlaylists);
            Assert.Contains(id, first.PlaylistsOffers.VisiblePlaylists);
            Assert.Equal(6, playlist.ItemList.Length);
        }

        Assert.Equal(first.DynamicPlaylists, second.DynamicPlaylists);
        Assert.DoesNotContain(first.DynamicPlaylists, fixture.Baseline.Playlists.ContainsKey);
    }

    [Fact]
    public async Task ActivityPagePreservesEditorialContentAndUsesNativeDynamicSources()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        var response = await fixture.Service.GetActivityPageAsync(fixture.Context);

        Assert.Same(fixture.EditorialCategory, response.Categories[fixture.EditorialId]);
        Assert.Contains(response.CategoryModifiers, modifier => modifier is PositionModifier position && position.Position.Id == fixture.EditorialId);
        var playlistCategory = Assert.Single(response.Categories.Values.OfType<CarouselCategory>(),
            category => category.RecommendedItemType == "playlist");
        Assert.Equal("reco-for-you", playlistCategory.ListSource);
        Assert.NotEmpty(playlistCategory.ItemList!);

        var artist = Assert.Single(response.Categories.Values.OfType<CarouselCategory>(),
            category => category.CategoryName == "Recommended artist: Artist A");
        Assert.Equal("map", artist.RecommendedItemType);
        Assert.Equal(new[] { Id("Alpha"), Id("Gamma") }.Order(), artist.ItemList!.Select(item => item.Guid).Order());

        Assert.All(response.Categories.Values.OfType<CarouselCategory>(), category =>
            Assert.Contains(category.RecommendedItemType, new[] { "map", "playlist" }));
    }

    [Fact]
    public async Task ColdStartAndEmptyCatalogRemainValidWithoutInventedIds()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        Assert.Equal(6, (await fixture.Service.GetNextStepsAsync(null)).Length);

        fixture.Maps.Clear();
        var fresh = fixture.CreateService();
        Assert.Empty(await fresh.GetNextStepsAsync(null));
        Assert.Empty((await fresh.GetPlaylistDBAsync("NX", null)).DynamicPlaylists);
        var recommendations = await fresh.GetRecommendationsAsync(fixture.Context with { ProfileId = null });
        Assert.Empty(recommendations.Recommendations["map-reco-for-you"]);
        Assert.Empty(recommendations.Recommendations["artist-reco-for-you"]);
    }

    [Fact]
    public async Task NewRequestsSeePreferenceChangesWithoutWaitingForTheNextDay()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Alpha", true);
        var first = await fixture.Service.GetRecommendationsAsync(fixture.Context);

        fixture.Test.Clock.Now += TimeSpan.FromMinutes(1);
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Alpha", false);
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Beta", true);
        var second = await fixture.CreateService().GetRecommendationsAsync(fixture.Context);

        Assert.Equal(Id("Alpha").ToString(), first.Recommendations["map-reco-for-you"][0].Id);
        Assert.Equal(Id("Beta").ToString(), second.Recommendations["map-reco-for-you"][0].Id);
        Assert.True(second.Recommendations["map-reco-for-you"][0].ModifiedAt > first.Recommendations["map-reco-for-you"][0].ModifiedAt);
        Assert.Equal(first.Recommendations["categories"].Select(item => item.Id).Order(),
            second.Recommendations["categories"].Select(item => item.Id).Order());
        Assert.NotEqual(first.Recommendations["categories"].Select(item => item.Id),
            second.Recommendations["categories"].Select(item => item.Id));
    }

    [Fact]
    public async Task CuratedPlaylistRanksReflectPreferencesAndExcludeHiddenOrUnavailableContent()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        Guid beta = Id("beta-playlist");
        Guid hidden = Id("hidden-playlist");
        Guid missing = Id("missing-playlist");
        fixture.Baseline.Playlists.Add(beta, new JustDancePlaylist
        {
            Guid = beta,
            PlaylistName = "Beta",
            ItemList = [new Itemlist { Id = Id("Beta"), Type = "map" }]
        });
        fixture.Baseline.Playlists.Add(hidden, fixture.Baseline.Playlists[beta] with { Guid = hidden, Hidden = true });
        fixture.Baseline.Playlists.Add(missing, fixture.Baseline.Playlists[beta] with
        {
            Guid = missing,
            ItemList = [new Itemlist { Id = Id("Unavailable"), Type = "map" }]
        });
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Beta", true);

        var response = await fixture.Service.GetRecommendationsAsync(fixture.Context);
        PlaylistDB database = await fixture.Service.GetPlaylistDBAsync("NX", fixture.Test.Player);
        Guid[] ranked = [.. response.Recommendations["playlist-reco-for-you"].Select(item => Guid.Parse(item.Id))];

        Assert.Equal(beta, ranked.First(id => !database.DynamicPlaylists.Contains(id)));
        Assert.DoesNotContain(hidden, ranked);
        Assert.DoesNotContain(missing, ranked);
    }

    [Fact]
    public async Task MetadataRankingsIgnoreBookkeepingTagsAndKeepAllVariantsInThePool()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        var original = await fixture.Service.GetRecommendationsAsync(fixture.Context);

        foreach (Guid id in fixture.Maps.Keys.ToArray())
            fixture.Maps[id] = fixture.Maps[id] with
            {
                Song = fixture.Maps[id].Song with { Tags = ["Main", "songpack_year5", "Fake artist", "Fake genre"] }
            };

        var changed = await fixture.CreateService().GetRecommendationsAsync(fixture.Context);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(changed));

        Guid alpha = Id("Alpha");
        Guid gamma = Id("Gamma");
        fixture.Maps[alpha] = fixture.Maps[alpha] with { Song = fixture.Maps[alpha].Song with { ParentMapName = "Alpha" } };
        fixture.Maps[gamma] = fixture.Maps[gamma] with { Song = fixture.Maps[gamma].Song with { ParentMapName = "Alpha" } };
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Alpha", true);
        var candidates = await fixture.CreateService().GetNextStepsAsync(fixture.Test.Player);

        Assert.Equal(6, candidates.Distinct().Count());
        Assert.Equal(alpha, candidates[0]);
        Assert.Equal(gamma, candidates[^1]);
    }

    [Fact]
    public async Task ForYouMenuProjectionUsesPolicyNotAHardCodedRowName()
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        await fixture.Test.Preferences.SetFavoriteAsync(fixture.Test.Player, "Beta", true);
        MenuRow configured = new(Id("custom-menu"), "my-custom-row", "Custom", new LocalizedString(1158, "Custom"), ["Alpha", "Gamma"], "")
        {
            Policy = RecommendationPolicy.ForYou
        };
        fixture.Menus.Setup(service => service.GetRowsAsync("jdnext-activity", fixture.Context)).ReturnsAsync([configured]);

        var page = await fixture.Service.GetActivityPageAsync(fixture.Context);
        var category = Assert.IsType<CarouselCategory>(page.Categories[configured.Id]);
        Assert.Equal(Id("Beta"), category.ItemList![0].Guid);
        Assert.Equal(2, category.ItemList.Count);
    }

    [Theory]
    [InlineData("/editorial/v1/activity-page/formatVersion/v0", false)]
    [InlineData("/carousel/v3/activity-page/formatVersion/v0", true)]
    public async Task GeneratedActivityPageSerializesPlayableIdsInBothClientFormats(string route, bool legacy)
    {
        await using Fixture fixture = new();
        await fixture.InitializeAsync();
        var controller = new JustDanceServer.Controllers.prod_next.just_dance.com.editorial.v1.activity_page.formatVersion.V0(
            fixture.Service, Mock.Of<ISessionManager>())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Path = route;
        JsonSerializerOptions options = new(SerializerOptions);
        options.Converters.Add(new MapTagConverter(fixture.Test.Maps.Object, NullLogger<MapTagConverter>.Instance));
        options.Converters.Add(new TagIdConverter(Mock.Of<ILocalizedStringService>()));

        JsonElement json = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await controller.GetActivityPage()).Value, options);
        JsonElement categories = json.GetProperty("categories");
        Assert.Equal(legacy ? JsonValueKind.Array : JsonValueKind.Object, categories.ValueKind);
        JsonElement[] rows = legacy ? [.. categories.EnumerateArray()] : [.. categories.EnumerateObject().Select(property => property.Value)];

        foreach (JsonElement row in rows)
        {
            Assert.Equal(JsonValueKind.Number, row.GetProperty("titleId").ValueKind);
            Assert.NotEmpty(row.GetProperty("itemList").EnumerateArray());
            foreach (JsonElement item in row.GetProperty("itemList").EnumerateArray())
            {
                Guid id = legacy ? item.GetProperty("id").GetGuid() : item.GetGuid();
                Assert.NotEqual(Guid.Empty, id);
                string type = legacy ? item.GetProperty("type").GetString()! : row.GetProperty("recommendedItemType").GetString()!;
                Assert.Contains(type, new[] { "map", "playlist" });
            }
        }

        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
    }

    private static Guid Id(string name) => StableContentId.Create(name);

    private sealed class Fixture : IAsyncDisposable
    {
        public DiscoveryTestContext Test { get; } = new();
        public OrderedDictionary<Guid, ServerMap> Maps => Test.Maps.Object.Maps;
        public Mock<IPlaylistService> Playlists { get; } = new();
        public PlaylistDB Baseline { get; } = new();
        public Guid EditorialId { get; } = Id("editorial-category");
        public CarouselCategory EditorialCategory { get; } = new()
        {
            CategoryName = "Curated",
            TitleId = new LocalizedString(100, "Curated"),
            ItemList = [new MapTag { Guid = Id("Alpha") }]
        };
        public JdNextDiscoveryService Service { get; private set; } = null!;
        public PlayerRequestContext Context => Test.Request() with { Family = ProgressionFamily.JDPlus, GameYear = null, Platform = "NX" };
        private readonly Mock<IActivityPageService> pages = new();
        public Mock<IMenuService> Menus { get; } = new();
        private readonly Mock<ILocalizedStringService> text = new();
        private RelatedSongService related = null!;

        public async Task InitializeAsync()
        {
            await Test.InitializeAsync();
            foreach (Guid id in Maps.Keys.ToArray())
            {
                bool first = id == Id("Alpha") || id == Id("Gamma");
                Maps[id] = Maps[id] with
                {
                    Song = Maps[id].Song with
                    {
                        TagIds = [Tag(first ? "Artist A" : "Artist B", "artist"), Tag(first ? "Pop" : "Rock", "musicalGenre")]
                    }
                };
            }

            related = new(Test.Maps.Object, NullLogger<RelatedSongService>.Instance);
            await related.LoadData();
            Guid playlistId = Id("curated-playlist");
            Baseline.Playlists.Add(playlistId, new JustDancePlaylist
            {
                Guid = playlistId,
                PlaylistName = "Curated",
                ItemList = [new Itemlist { Id = Id("Alpha"), Type = "map" }]
            });
            Baseline.PlaylistsOffers.VisiblePlaylists.Add(playlistId);
            Playlists.SetupGet(value => value.PlaylistDB).Returns(Baseline);
            Playlists.SetupGet(value => value.Playlists).Returns(new Dictionary<Guid, ServerPlaylist>
            {
                [playlistId] = new() { Id = playlistId, Name = "Curated", Title = "Curated", Description = "", MapNames = ["Alpha"] }
            });
            Playlists.Setup(value => value.GetPlaylistDB(It.IsAny<string>())).Returns(() => new PlaylistDB
            {
                Playlists = new(Baseline.Playlists),
                PlaylistsOffers = new() { VisiblePlaylists = [.. Baseline.PlaylistsOffers.VisiblePlaylists] }
            });
            Playlists.Setup(value => value.GetPlaylistAssets(It.IsAny<string>(), It.IsAny<string>()))
                .Returns((string platform, string name) => new PlaylistAssets { En = new() { Cover = $"https://local/{platform}/{name}.bundle" } });
            pages.SetupGet(value => value.ActivityPage).Returns(new ActivityPageResponse
            {
                Categories = ImmutableDictionary<Guid, ICategory>.Empty.Add(EditorialId, EditorialCategory),
                CategoryModifiers = [new PositionModifier("carousel", EditorialId, 0)]
            });
            Menus.Setup(value => value.GetRowsAsync(It.IsAny<string>(), It.IsAny<PlayerRequestContext>())).ReturnsAsync([]);
            text.Setup(value => value.GetTextTag(It.IsAny<string>())).Returns(new LocalizedString(1158, "For you"));
            Service = CreateService();
        }

        public JdNextDiscoveryService CreateService()
            => new(Test.Db, Test.Maps.Object, related, Playlists.Object, pages.Object, Menus.Object, text.Object, Test.Clock);

        private static GuidTag Tag(string name, string category)
            => new(new Tag { TagGuid = Id($"{category}:{name}"), Category = category, TagName = name, LocId = new LocalizedString(0, name) });

        public ValueTask DisposeAsync() => Test.DisposeAsync();
    }
}
