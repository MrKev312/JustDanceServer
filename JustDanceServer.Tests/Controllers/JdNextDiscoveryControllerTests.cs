using JustDanceServer.Configuration;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using Moq;

using RecommendationController = JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other.Recommendations;
using PlaylistController = JustDanceServer.Controllers.prod_next.just_dance.com.playlistdb.v2.playlistdb.formatVersion.PlaylistDBController;
using NextStepsController = JustDanceServer.Controllers.prod_next.just_dance.com.recommendation.v3.RelatedSongsController;

namespace JustDanceServer.Tests.Controllers;

public sealed class JdNextDiscoveryControllerTests
{
    [Fact]
    public async Task RecommendationsRequireAnAuthenticatedMatchingProfile()
    {
        Fixture fixture = new();
        RecommendationController controller = fixture.Recommendations();

        Assert.IsType<UnauthorizedResult>(await controller.GetRecommendations(fixture.ProfileId));

        fixture.Authenticate(controller);
        var forbidden = Assert.IsType<StatusCodeResult>(await controller.GetRecommendations(Guid.NewGuid()));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        fixture.Discovery.VerifyNoOtherCalls();

        DiscoveryRecommendations expected = new(new Dictionary<string, DiscoveryRecommendation[]>());
        fixture.Discovery.Setup(service => service.GetRecommendationsAsync(It.Is<PlayerRequestContext>(
            context => context.ProfileId == fixture.ProfileId && context.Family == ProgressionFamily.JDPlus)))
            .ReturnsAsync(expected);

        Assert.Same(expected, Assert.IsType<OkObjectResult>(await controller.GetRecommendations(fixture.ProfileId)).Value);
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OlderJduRecommendationsKeepTheirStaticOrEmptyResponse(bool hasFile)
    {
        Fixture fixture = new();
        RecommendationController controller = fixture.Recommendations();
        controller.Request.Headers["Ubi-AppId"] = JduApplicationClientProfiles.All[0].ApplicationId.ToString();
        string path = Path.Combine("jsons", "recommendations.json");
        fixture.Files.Setup(files => files.FileExists(path)).Returns(hasFile);
        using MemoryStream body = new("{\"recommendations\":{}}"u8.ToArray());
        fixture.Files.Setup(files => files.OpenRead(path)).Returns(body);

        IActionResult result = await controller.GetRecommendations(fixture.ProfileId);

        if (hasFile)
        {
            FileStreamResult file = Assert.IsType<FileStreamResult>(result);
            Assert.Same(body, file.FileStream);
            Assert.Equal("application/json", file.ContentType);
        }
        else
        {
            var response = Assert.IsType<JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other.RecommendationsResponse>(
                Assert.IsType<OkObjectResult>(result).Value);
            Assert.Empty(response.Recommendations);
        }

        fixture.Discovery.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlaylistResponseUsesOnlyTheAuthenticatedProfileAndRequestedPlatform(bool authenticated)
    {
        Fixture fixture = new();
        Guid? profile = authenticated ? fixture.ProfileId : null;
        PlaylistDB expected = new();
        fixture.Discovery.Setup(service => service.GetPlaylistDBAsync("NX", profile)).ReturnsAsync(expected);
        PlaylistController controller = new(fixture.Discovery.Object, fixture.Sessions.Object)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers.UserAgent = "JustDance live_27.0 SWITCH64";
        controller.Request.QueryString = new QueryString($"?profileId={Guid.NewGuid()}");
        if (authenticated)
            fixture.Authenticate(controller);

        Assert.Same(expected, Assert.IsType<OkObjectResult>(await controller.GetFormatVersion()).Value);
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
        fixture.Discovery.Verify(service => service.GetPlaylistDBAsync("NX", profile), Times.Once);
        fixture.Discovery.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NextStepsIgnoresSessionPlaytimeAndKeepsTheEntireCandidatePool()
    {
        Fixture fixture = new();
        Guid[] candidates = Enumerable.Range(0, 12).Select(index => StableContentId.Create($"next-{index}")).ToArray();
        fixture.Discovery.Setup(service => service.GetNextStepsAsync(fixture.ProfileId)).ReturnsAsync([.. candidates]);
        NextStepsController controller = new(Mock.Of<IRelatedSongService>(), Options.Create(new UrlSettings()),
            fixture.Discovery.Object, fixture.Sessions.Object)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        fixture.Authenticate(controller);
        controller.Request.Body = new MemoryStream("{\"sessionPlaytime\":600,\"lastPlayed\":[]}"u8.ToArray());

        var result = Assert.IsType<OkObjectResult>(await controller.GetNextSteps());
        var body = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal(candidates, body.GetProperty("mapnames").EnumerateArray().Select(value => value.GetGuid()));
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
        fixture.Discovery.Verify(service => service.GetNextStepsAsync(fixture.ProfileId), Times.Once);
        fixture.Discovery.VerifyNoOtherCalls();
    }

    private sealed class Fixture
    {
        public Guid ProfileId { get; } = Guid.NewGuid();
        public Mock<IJdNextDiscoveryService> Discovery { get; } = new(MockBehavior.Strict);
        public Mock<ISessionManager> Sessions { get; } = new();
        public Mock<IFileSystem> Files { get; } = new();

        public RecommendationController Recommendations() => new(
            Options.Create(new PathSettings { JsonsPath = "jsons" }), Files.Object, Discovery.Object, Sessions.Object)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };

        public void Authenticate(ControllerBase controller)
        {
            Session? session = new()
            {
                SessionId = Guid.NewGuid(),
                PlayerId = ProfileId,
                UbiAppId = JdNextConstants.SwitchApplicationId
            };
            Sessions.Setup(service => service.TryGetSessionById(session.SessionId, out session)).Returns(true);
            controller.Request.Headers["ubi-sessionid"] = session.SessionId.ToString();
        }
    }
}
