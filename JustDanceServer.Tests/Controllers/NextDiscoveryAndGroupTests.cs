using JustDanceServer.Configuration;
using JustDanceServer.Controllers.prod_next.just_dance.com.content_catalogue.v1;
using JustDanceServer.Controllers.prod_next.just_dance.com.matchmaking.v1;
using JustDanceServer.Controllers.prod_next.just_dance.com.recommendation.v3;
using JustDanceServer.Controllers.prod_next.just_dance.com.songdb.v3;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;
using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;
using JustDanceServer.Utilities;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using Moq;

using System.Text.Json;

namespace JustDanceServer.Tests.Controllers;

public sealed class NextDiscoveryAndGroupTests
{
    private readonly Mock<ISessionManager> sessions = new();
    private readonly Mock<IMapService> maps = new();
    private readonly PartyService parties = new(new UbiServicesNotificationHub(), TimeProvider.System);
    private readonly Session owner = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = Guid.NewGuid() };
    private readonly Session guest = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = Guid.NewGuid() };
    private readonly Guid mapId = Guid.NewGuid();

    public NextDiscoveryAndGroupTests()
    {
        Session? first = owner, second = guest;
        sessions.Setup(service => service.TryGetSessionById(owner.SessionId, out first)).Returns(true);
        sessions.Setup(service => service.TryGetSessionById(guest.SessionId, out second)).Returns(true);
        OrderedDictionary<Guid, ServerMap> catalog = [];
        catalog.Add(mapId, Map(mapId, "Song", []));
        maps.SetupGet(service => service.Maps).Returns(catalog);
        maps.Setup(service => service.GetMap("Song")).Returns(catalog[mapId]);
        string name = "Song";
        maps.Setup(service => service.TryGetMapName(mapId, out name)).Returns(true);
    }

    [Fact]
    public void TagSearchUsesLocalizedIdsAndActualGuidsNeverPackagingTags()
    {
        Tag tag = new() { TagGuid = Guid.NewGuid(), TagName = "Rock", LocId = new LocalizedString(123, "Rock") };
        Tag translated = tag with { TagGuid = Guid.NewGuid(), TagName = "Translated" };
        Mock<ITagService> tags = new();
        TagDatabase database = new();
        database.Tags.Add(tag.TagGuid, tag);
        database.Tags.Add(translated.TagGuid, translated);
        tags.SetupGet(service => service.TagDatabase).Returns(database);
        OrderedDictionary<Guid, ServerMap> catalog = maps.Object.Maps;
        catalog[mapId] = Map(mapId, "RealTag", [tag]);
        Guid other = Guid.NewGuid(), packagingOnly = Guid.NewGuid();
        catalog.Add(other, Map(other, "Second", [translated]));
        catalog.Add(packagingOnly, Map(packagingOnly, "Rock", []) with
        {
            Song = Map(packagingOnly, "Rock", []).Song with { Tags = ["Rock", "123", tag.TagGuid.ToString()] }
        });

        Search controller = new(maps.Object, tags.Object);
        var result = Assert.IsType<TagSearchResponse>(Assert.IsType<OkObjectResult>(controller.SearchByTag(new(123, "fr-FR"))).Value);
        Assert.Equal(["RealTag", "Second"], result.Mapnames);
        Assert.Equal([mapId, other], result.Maps);
        Assert.DoesNotContain(packagingOnly, result.Maps);
        Assert.Empty(Assert.IsType<TagSearchResponse>(Assert.IsType<OkObjectResult>(controller.SearchByTag(new(999))).Value).Maps);
        Assert.IsType<BadRequestObjectResult>(controller.SearchByTag(new(-1)));
    }

    [Fact]
    public void GroupOffersValidateMembershipAndReportMissingSongsWithoutFakeOwnership()
    {
        PartySnapshot party = parties.Create(owner.PlayerId);
        GroupSongsController controller = Configure(new GroupSongsController(maps.Object, parties, sessions.Object), owner);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(controller.GetOffers(new([owner.PlayerId, guest.PlayerId]))).StatusCode);
        Assert.True(parties.Join(party.PartyId, guest.PlayerId, parties.IssueAccessToken(party.PartyId, owner.PlayerId, guest.PlayerId)!.Value));

        var result = Json(controller.GetOffers(new([owner.PlayerId, guest.PlayerId], [mapId.ToString(), "Song", "Missing"])));
        Assert.Equal(2, result.GetProperty("memberIds").GetArrayLength());
        foreach (Guid member in new[] { owner.PlayerId, guest.PlayerId })
            Assert.Equal("Missing", Assert.Single(result.GetProperty("unavailableSongsPerMember").GetProperty(member.ToString()).EnumerateArray()).GetString());
        Assert.IsType<BadRequestResult>(controller.GetOffers(new([owner.PlayerId, owner.PlayerId])));
        Assert.IsType<BadRequestResult>(controller.GetOffers(new([])));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(controller.GetOffers(new([guest.PlayerId]))).StatusCode);
        controller.Request.Headers.Remove("ubi-sessionid");
        Assert.IsType<UnauthorizedResult>(controller.GetOffers(new([owner.PlayerId])));
    }

    [Theory]
    [InlineData("live_23.0.1", 4)]
    [InlineData("live_24.0.1", 4)]
    [InlineData("live_25.0.1", 4)]
    [InlineData("live_26.0.1", 4)]
    [InlineData("live_27.0.1", 5)]
    [InlineData("live_28.0.1", 5)]
    public void PartyAuthorizationUsesNormalEditionLayoutAndRequiresMembership(string build, int count)
    {
        PartySnapshot party = parties.Create(owner.PlayerId);
        ContentAuthorization authorization = new();
        maps.Setup(service => service.GetContentAuthorization("NX", "Song", count)).Returns(authorization);
        GroupSongsController controller = Configure(new GroupSongsController(maps.Object, parties, sessions.Object), guest);
        controller.Request.Headers["ubi-appbuildid"] = build;
        Assert.IsType<NotFoundResult>(controller.GetAuthorization(party.PartyId, mapId));
        maps.Verify(service => service.GetContentAuthorization(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);

        Configure(controller, owner);
        controller.Request.Headers["ubi-appbuildid"] = build;
        Assert.Same(authorization, Assert.IsType<OkObjectResult>(controller.GetAuthorization(party.PartyId, mapId)).Value);
        maps.Verify(service => service.GetContentAuthorization("NX", "Song", count), Times.Once);
    }

    [Fact]
    public void CatalogueResolutionRequiresExactConfiguredBuildAndSafeUrls()
    {
        ContentCatalogueLocation old = new("https://local.test/catalogs/23/", "https://local.test/bundles/23/");
        ContentCatalogueLocation current = new("https://local.test/catalogs/27/", "https://local.test/bundles/27/");
        ContentCatalogueSettings settings = new() { Builds = new() { ["live_23.0.1"] = old, ["live_27.0.1"] = current } };
        ContentCatalogueController controller = new(Options.Create(settings));
        Assert.True(settings.IsValid());
        Assert.Same(old, Assert.IsType<OkObjectResult>(controller.Get("live_23.0.1")).Value);
        Assert.Same(current, Assert.IsType<OkObjectResult>(controller.Get("live_27.0.1")).Value);
        Assert.IsType<NotFoundResult>(controller.Get("live_27.0.2"));
        Assert.IsType<NotFoundResult>(controller.Get("../../live_27.0.1"));
        settings.Builds["bad"] = new("file:///private/catalog", "https://local.test/bundles/");
        Assert.False(settings.IsValid());
    }

    [Fact]
    public void AllocationNeverAdvertisesAnUnimplementedGameplayServer()
    {
        ServerAllocationController controller = Configure(new ServerAllocationController(parties, maps.Object, sessions.Object), owner);
        var request = new ServerAllocationRequest(new(1, ["Song"]));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(controller.Allocate(request)).StatusCode);
        parties.Create(owner.PlayerId);
        Assert.IsType<BadRequestResult>(controller.Allocate(new(new(0, []))));
        Assert.IsType<ConflictObjectResult>(controller.Allocate(new(new(2, ["Song"]))));
        Assert.IsType<NotFoundObjectResult>(controller.Allocate(new(new(1, ["Absent"]))));
        Assert.Equal(503, Assert.IsType<ObjectResult>(controller.Allocate(request)).StatusCode);
    }

    [Fact]
    public async Task BlockRoutesRequireTheAuthenticatedOwner()
    {
        Mock<IBlockService> blockService = new();
        blockService.Setup(service => service.GetAsync(owner.PlayerId)).ReturnsAsync([]);
        blockService.Setup(service => service.SetAsync(owner.PlayerId, guest.PlayerId, true)).ReturnsAsync(true);
        Blocks controller = Configure(new Blocks(blockService.Object, sessions.Object), guest);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.GetBlocks(owner.PlayerId)).StatusCode);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.Block(owner.PlayerId, new(guest.PlayerId))).StatusCode);
        blockService.VerifyNoOtherCalls();
        Configure(controller, owner);
        Assert.Equal(owner.PlayerId, Json(await controller.Block(owner.PlayerId, new(guest.PlayerId))).GetProperty("groupId").GetGuid());
        controller.Request.Headers.Remove("ubi-sessionid");
        Assert.IsType<UnauthorizedResult>(await controller.Unblock(owner.PlayerId, guest.PlayerId));
    }

    private static ServerMap Map(Guid id, string name, System.Collections.Immutable.ImmutableArray<GuidTag> tags)
        => new(id, name, new JustDanceSongDBEntry
        {
            MapName = name, ParentMapName = name, Title = name, TagIds = tags,
            DanceVersionLocId = new LocalizedString(0, "")
        }, new Dictionary<string, MapMediaAssets>(), new Dictionary<string, MapVideoSet>());

    private static T Configure<T>(T controller, Session session) where T : ControllerBase
    {
        controller.ControllerContext = new() { HttpContext = new DefaultHttpContext() };
        controller.Request.Headers["ubi-sessionid"] = session.SessionId.ToString();
        controller.Request.Headers.UserAgent = "UbiServices_SDK_Unity_2024.Release.29_SWITCH64";
        return controller;
    }

    private static JsonElement Json(IActionResult result)
        => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value, JsonSerializerOptions.Web);
}
