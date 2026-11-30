using JustDanceServer.Configuration;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;
using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;
using JustDanceServer.Utilities;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Moq;

using System.Text.Json;

namespace JustDanceServer.Tests.Controllers;

public sealed class NextEndpointRoutingTests
{
    [Fact]
    public async Task BlockMutationsBindSdkBodyAndDoNotLeakOrChangeAnotherPlayersState()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        string url = $"/v1/profiles/{fixture.First.PlayerId}/blocks";
        var body = new { profileId = fixture.Second.PlayerId, spaceId = JdNextConstants.GameSpaceId };
        Assert.Equal(401, (await fixture.Send("POST", url, body, authenticated: false)).Status);
        Assert.Equal(403, (await fixture.Send("POST", url, body, fixture.Second)).Status);
        Assert.Equal(200, (await fixture.Send("POST", url, body)).Status);

        var read = await fixture.Send("GET", url);
        Assert.Equal(200, read.Status);
        Assert.Equal(fixture.Second.PlayerId, Assert.Single(read.Json.GetProperty("profiles").EnumerateArray()).GetProperty("profileId").GetGuid());
        Assert.Equal(403, (await fixture.Send("GET", url, session: fixture.Second)).Status);
        Assert.Equal(200, (await fixture.Send("DELETE", url + "/" + fixture.Second.PlayerId)).Status);
        Assert.Empty((await fixture.Send("GET", url)).Json.GetProperty("profiles").EnumerateArray());
    }

    [Fact]
    public async Task MainCardRoutePromotesOwnedCardAndRefreshesMetadata()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        Guid card;
        using (var scope = fixture.App.Services.CreateScope())
            card = (await scope.ServiceProvider.GetRequiredService<ISavedDancerCardService>()
                .CreateAsync(fixture.First.PlayerId, new() { Name = "Main", Country = "FR" }))!.DancercardId;

        string url = $"/progression/v1/profile/me/dancercard/{card}/setmain";
        Assert.Equal(401, (await fixture.Send("POST", url, authenticated: false)).Status);
        Assert.Equal(404, (await fixture.Send("POST", url, session: fixture.Second)).Status);
        Assert.Equal(204, (await fixture.Send("POST", url)).Status);
        var profile = (await fixture.Send("GET", "/progression/v1/profile/me")).Json.GetProperty("profile");
        Assert.Equal(card, profile.GetProperty("dancercardId").GetGuid());
        Assert.Equal("Main", profile.GetProperty("name").GetString());
        Assert.Equal(2, profile.GetProperty("dancercards").GetArrayLength());

        using var verification = fixture.App.Services.CreateScope();
        UserDataContext db = verification.ServiceProvider.GetRequiredService<UserDataContext>();
        Assert.Equal("FR", (await db.PlayerMetadata.SingleAsync(value => value.ProfileId == fixture.First.PlayerId)).CountryCode);
    }

    [Fact]
    public async Task GroupOfferAliasesAndEmptyLegacyGhostBodyRouteCorrectly()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        foreach (string suffix in new[] { "", "/v2" })
        {
            string url = "/songdb/v3/compute-group-song-offers" + suffix;
            var result = await fixture.Send("POST", url, new { memberIds = new[] { fixture.First.PlayerId } });
            Assert.Equal(200, result.Status);
            Assert.Equal(fixture.First.PlayerId, result.Json.GetProperty("memberIds")[0].GetGuid());
            Assert.Equal(400, (await fixture.Send("POST", url, new { memberIds = new[] { "invalid-guid" } })).Status);
        }

        string opponent = $"/leaderboard/v1/map/{Fixture.MapId}/ghostmode/opponent";
        Assert.Equal(200, (await fixture.Send("POST", opponent)).Status);
        Assert.Equal(200, (await fixture.Send("POST", opponent + "?platform=switch",
            new { friendsId = new[] { fixture.Second.PlayerId }, blockedProfilesId = Array.Empty<Guid>() })).Status);
        Assert.Equal(401, (await fixture.Send("POST", opponent, authenticated: false)).Status);
        Assert.Equal(400, (await fixture.Send("POST", opponent, new { friendsId = "not-an-array" })).Status);
    }

    private sealed record Response(int Status, JsonElement Json);

    private sealed class Fixture(WebApplication app, RequestDelegate pipeline, SqliteConnection connection,
        Session first, Session second) : IAsyncDisposable
    {
        public static readonly Guid MapId = Guid.NewGuid();
        public WebApplication App { get; } = app;
        public Session First { get; } = first;
        public Session Second { get; } = second;

        public static async Task<Fixture> CreateAsync()
        {
            Session? first = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = JdNextConstants.SwitchApplicationId };
            Session? second = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = JdNextConstants.SwitchApplicationId };
            Mock<ISessionManager> sessions = new();
            sessions.Setup(service => service.TryGetSessionById(first.SessionId, out first)).Returns(true);
            sessions.Setup(service => service.TryGetSessionById(second.SessionId, out second)).Returns(true);
            Mock<IMapService> maps = new();
            string mapName = "Song";
            maps.Setup(service => service.TryGetMapName(MapId, out mapName)).Returns(true);

            SqliteConnection connection = new("Data Source=:memory:;Pooling=False");
            await connection.OpenAsync();
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(Websocket).Assembly);
            builder.Services.Configure<RouteOptions>(options =>
            {
                options.ConstraintMap["jdnext"] = typeof(JdNextSpaceRouteConstraint);
                options.ConstraintMap["jdu"] = typeof(JduSpaceRouteConstraint);
            });
            builder.Services.AddDbContext<UserDataContext>(options => options.UseSqlite(connection));
            builder.Services.AddSingleton(sessions.Object);
            builder.Services.AddSingleton(maps.Object);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<IUbiServicesNotificationHub, UbiServicesNotificationHub>();
            builder.Services.AddSingleton<IPartyService, PartyService>();
            builder.Services.AddScoped<IBlockService, BlockService>();
            builder.Services.AddScoped<IFriendService, FriendService>();
            builder.Services.AddScoped<ISocialNotificationService, SocialNotificationService>();
            builder.Services.AddScoped<ISavedDancerCardService, SavedDancerCardService>();
            builder.Services.AddScoped<IPlayerMetadataService, PlayerMetadataService>();
            builder.Services.AddScoped<IUserProfileService, UserProfileService>();
            builder.Services.AddScoped<ILeaderboardService, LeaderboardService>();
            builder.Services.AddScoped<IScoreService, ScoreService>();
            builder.Services.AddScoped<IUserDataService, UserDataService>();

            WebApplication app = builder.Build();
            IApplicationBuilder pipeline = app;
            pipeline.UseRouting();
            pipeline.UseEndpoints(endpoints => endpoints.MapControllers());
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UserDataContext>();
            await db.Database.EnsureCreatedAsync();
            db.Profiles.AddRange(new Profile { Id = first.PlayerId, Dancercard = new() { Id = first.PlayerId, Name = "First" } },
                new Profile { Id = second.PlayerId, Dancercard = new() { Id = second.PlayerId, Name = "Second" } });
            await db.SaveChangesAsync();
            return new(app, pipeline.Build(), connection, first, second);
        }

        public async Task<Response> Send(string method, string path, object? body = null, Session? session = null, bool authenticated = true)
        {
            await using var scope = App.Services.CreateAsyncScope();
            DefaultHttpContext context = new() { RequestServices = scope.ServiceProvider };
            Uri uri = new("https://local.test" + path);
            context.Request.Method = method;
            context.Request.Path = uri.AbsolutePath;
            context.Request.QueryString = new(uri.Query);
            if (authenticated)
                context.Request.Headers["ubi-sessionid"] = (session ?? First).SessionId.ToString();
            byte[] bytes = body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web);
            using MemoryStream input = new(bytes), output = new();
            context.Request.Body = input;
            context.Request.ContentLength = bytes.Length;
            context.Request.ContentType = "application/json";
            context.Response.Body = output;
            await pipeline(context);
            return new(context.Response.StatusCode, output.Length == 0
                ? JsonSerializer.SerializeToElement<object?>(null)
                : JsonSerializer.Deserialize<JsonElement>(output.ToArray()));
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
