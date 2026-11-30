using JustDanceServer.Configuration;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;
using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.Services;
using JustDanceServer.Utilities;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Moq;

using System.Text;
using System.Text.Json;

namespace JustDanceServer.Tests.Controllers;

public sealed class SocialRequestFlowTests
{
    [Fact]
    public async Task LookupAndInvitationRefreshKeepTheOfflineRecipientOffline()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        using var connection = fixture.Hub.Subscribe(fixture.Sender.PlayerId, [], []);
        using var presence = fixture.Presence.Connect(fixture.Sender, connection.ConnectionId,
            "https://next.test/contact", []);

        var lookup = await fixture.SendAsync("GET", "/v3/profiles?nameOnPlatform=,Recipient&platformType=uplay");
        Assert.Equal(200, lookup.Status);
        Assert.Equal(fixture.Recipient.PlayerId, lookup.Json.GetProperty("profiles")[0].GetProperty("profileId").GetGuid());

        string statusesUrl = $"/v1/users/onlineStatuses?userIds={fixture.Sender.PlayerId},{fixture.Recipient.PlayerId}";
        AssertPresence(await fixture.SendAsync("GET", statusesUrl));

        var invitation = await fixture.SendAsync("POST", $"/v3/profiles/{fixture.Sender.PlayerId}/friends",
            new { friends = new[] { fixture.Recipient.PlayerId }, spaceId = "45d58365-547f-4b45-ab5b-53ed14cc79ed" });
        Assert.Equal(200, invitation.Status);
        Assert.True(connection.Notifications.TryRead(out UbiServicesNotification? notification));
        Assert.Equal(fixture.Recipient.PlayerId, notification.Content["fromProfileId"]!.GetValue<Guid>());
        Assert.Equal("PendingSentInvite", notification.Content["state"]!.GetValue<string>());

        var refreshed = await fixture.SendAsync("GET", $"/v3/profiles/{fixture.Sender.PlayerId}/friends");
        Assert.Equal(200, refreshed.Status);
        JsonElement pending = Assert.Single(refreshed.Json.GetProperty("friends").EnumerateArray());
        Assert.Equal(fixture.Recipient.PlayerId, pending.GetProperty("pid").GetGuid());
        Assert.Equal("PendingSentInvite", pending.GetProperty("state").GetString());
        AssertPresence(await fixture.SendAsync("GET", statusesUrl));

        // A login ticket and an accepted relationship still do not imply an open socket.
        var accepted = await fixture.SendAsync("PUT",
            $"/v3/profiles/{fixture.Recipient.PlayerId}/friends/{fixture.Sender.PlayerId}",
            new { state = "Friends" }, fixture.Recipient);
        Assert.Equal(200, accepted.Status);
        AssertPresence(await fixture.SendAsync("GET", statusesUrl));

        static void AssertPresence(Response response)
        {
            Assert.Equal(200, response.Status);
            var statuses = response.Json.GetProperty("onlineStatuses");
            Assert.Equal("online", statuses[0].GetProperty("onlineStatus").GetString());
            Assert.Equal("offline", statuses[1].GetProperty("onlineStatus").GetString());
            Assert.Empty(statuses[1].GetProperty("connections").EnumerateArray());
        }
    }

    [Theory]
    [InlineData("PATCH")]
    [InlineData("PUT")]
    public async Task SubscriptionUpdatesRouteForBothSdkVersionsAndRequireOwnership(string method)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        using var connection = fixture.Hub.Subscribe(fixture.Sender.PlayerId, ["OLD_TYPE"], []);
        using var presence = fixture.Presence.Connect(fixture.Sender, connection.ConnectionId,
            "https://next.test/contact", ["OLD_TYPE"]);
        string url = $"/v2/connections/{connection.ConnectionId}/notifications";
        var body = new { notificationType = new[] { "FRIENDS_RELATIONSHIP_UPDATE" }, obj = new { }, ubiLocaleCode = "en-US" };

        Assert.Equal(404, (await fixture.SendAsync(method, url, body, fixture.Recipient)).Status);
        var response = await fixture.SendAsync(method, url, body);
        Assert.Equal(200, response.Status);
        Assert.Equal("{}", response.Json.GetRawText());
        Assert.Equal(["FRIENDS_RELATIONSHIP_UPDATE"],
            fixture.Presence.GetConnections(new HashSet<Guid> { fixture.Sender.PlayerId }, fixture.Sender.PlayerId).Single().MessageTypes);

        Assert.False(connection.TryPublish(new("OLD_TYPE", new System.Text.Json.Nodes.JsonObject(), DateTime.UtcNow)));
        Assert.True(connection.TryPublish(new("FRIENDS_RELATIONSHIP_UPDATE", new System.Text.Json.Nodes.JsonObject(), DateTime.UtcNow)));
    }

    private sealed record Response(int Status, JsonElement Json);

    private sealed class Fixture(WebApplication app, RequestDelegate pipeline, Session sender, Session recipient) : IAsyncDisposable
    {
        public Session Sender { get; } = sender;
        public Session Recipient { get; } = recipient;
        public UbiServicesNotificationHub Hub => app.Services.GetRequiredService<UbiServicesNotificationHub>();
        public PresenceService Presence => app.Services.GetRequiredService<PresenceService>();

        public static async Task<Fixture> CreateAsync()
        {
            Session? sender = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = JdNextConstants.SwitchApplicationId };
            Session? recipient = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = JdNextConstants.SwitchApplicationId };
            Mock<ISessionManager> sessions = new();
            sessions.Setup(service => service.TryGetSessionById(sender.SessionId, out sender)).Returns(true);
            sessions.Setup(service => service.TryGetSessionById(recipient.SessionId, out recipient)).Returns(true);

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(Websocket).Assembly);
            builder.Services.Configure<RouteOptions>(options =>
            {
                options.ConstraintMap["jdnext"] = typeof(JdNextSpaceRouteConstraint);
                options.ConstraintMap["jdu"] = typeof(JduSpaceRouteConstraint);
            });
            string databaseName = Guid.NewGuid().ToString();
            builder.Services.AddDbContext<UserDataContext>(options => options.UseInMemoryDatabase(databaseName));
            builder.Services.AddSingleton(sessions.Object);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<UbiServicesNotificationHub>();
            builder.Services.AddSingleton<IUbiServicesNotificationHub>(services => services.GetRequiredService<UbiServicesNotificationHub>());
            builder.Services.AddSingleton<IPartyService, PartyService>();
            builder.Services.AddSingleton<PresenceService>();
            builder.Services.AddScoped<IFriendService, FriendService>();
            builder.Services.AddScoped<ISocialNotificationService, SocialNotificationService>();
            builder.Services.AddScoped<IPlayerIdentityService, PlayerIdentityService>();
            builder.Services.AddSingleton(Mock.Of<IPlayerMetadataService>());

            WebApplication app = builder.Build();
            // Exercise MVC routing, binding, and JSON without opening a listening socket.
            IApplicationBuilder pipeline = app;
            pipeline.UseRouting();
            pipeline.UseEndpoints(endpoints => endpoints.MapControllers());

            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<UserDataContext>();
            db.Profiles.AddRange(
                new() { Id = sender.PlayerId, Dancercard = new() { Id = sender.PlayerId, Name = "Sender" } },
                new() { Id = recipient.PlayerId, Dancercard = new() { Id = recipient.PlayerId, Name = "Recipient" } });
            await db.SaveChangesAsync();
            return new(app, pipeline.Build(), sender, recipient);
        }

        public async Task<Response> SendAsync(string method, string url, object? body = null, Session? session = null)
        {
            await using var scope = app.Services.CreateAsyncScope();
            DefaultHttpContext context = new() { RequestServices = scope.ServiceProvider };
            Uri uri = new("https://next.test" + url);
            context.Request.Method = method;
            context.Request.Path = uri.AbsolutePath;
            context.Request.QueryString = new(uri.Query);
            context.Request.Headers["ubi-sessionid"] = (session ?? Sender).SessionId.ToString();
            byte[] bytes = body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web);
            using MemoryStream input = new(bytes);
            using MemoryStream output = new();
            context.Request.Body = input;
            context.Request.ContentLength = bytes.Length;
            context.Request.ContentType = "application/json";
            context.Response.Body = output;

            await pipeline(context);

            string json = Encoding.UTF8.GetString(output.ToArray());
            return new(context.Response.StatusCode, JsonSerializer.Deserialize<JsonElement>(json.Length == 0 ? "null" : json));
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }
}
