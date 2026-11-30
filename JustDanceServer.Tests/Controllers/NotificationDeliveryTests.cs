using JustDanceServer.Configuration;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

using Moq;

using System.Net.WebSockets;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace JustDanceServer.Tests.Controllers;

public sealed class NotificationDeliveryTests
{
    [Fact]
    public async Task SendsTheHandshakeAndPublishedNotificationsUntilThePeerCloses()
    {
        Fixture fixture = new();
        Websocket controller = fixture.Websocket();
        Task connection = controller.GetWebsocket(CancellationToken.None);
        JsonNode hello = await fixture.Socket.ReadFrame();
        await fixture.Socket.Receiving.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("US_CONNECTION_ESTABLISHED", hello["notificationType"]!.GetValue<string>());
        Guid connectionId = hello["content"]!["connectionId"]!.GetValue<Guid>();
        Assert.Equal("online", fixture.Presence.GetStatus(fixture.Session.PlayerId).OnlineStatus);
        Assert.Equal($"https://next.test/v2/connections/{connectionId}/notifications",
            hello["content"]!["contactUrl"]!.GetValue<string>());
        Assert.Null(hello["sourceProfileId"]);
        Assert.False(fixture.Socket.Frames.Reader.TryRead(out _));

        UbiServicesNotification notification = new(
            "FRIENDS_RELATIONSHIP_UPDATE",
            new JsonObject { ["profileId"] = Guid.NewGuid() },
            fixture.Clock.GetUtcNow().UtcDateTime,
            JdNextConstants.GameSpaceId,
            fixture.Session.PlayerId,
            fixture.Session.UbiAppId);

        fixture.Hub.Publish([fixture.Session.PlayerId], notification);
        JsonNode first = await fixture.Socket.ReadFrame();
        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        fixture.Hub.Publish([fixture.Session.PlayerId], notification with { DatePosted = fixture.Clock.GetUtcNow().UtcDateTime });
        JsonNode second = await fixture.Socket.ReadFrame();

        foreach (JsonNode frame in new[] { first, second })
        {
            Assert.Equal(notification.NotificationType, frame["notificationType"]!.GetValue<string>());
            Assert.Equal(JdNextConstants.GameSpaceId, frame["spaceId"]!.GetValue<Guid>());
            Assert.Equal(fixture.Session.PlayerId, frame["sourceProfileId"]!.GetValue<Guid>());
            Assert.Equal(fixture.Session.UbiAppId, frame["sourceApplicationId"]!.GetValue<Guid>());
            Assert.True(JsonNode.DeepEquals(notification.Content, frame["content"]));
        }

        Assert.Equal(TimeSpan.FromSeconds(10), second["datePosted"]!.GetValue<DateTime>() - first["datePosted"]!.GetValue<DateTime>());

        fixture.Socket.PeerClose();
        await connection.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fixture.Socket.CloseAcknowledged);
        Assert.False(fixture.Socket.ConcurrentSend);
        Assert.False(fixture.Hub.UpdateNotificationTypes(fixture.Session.PlayerId, connectionId, []));
        Assert.Equal("offline", fixture.Presence.GetStatus(fixture.Session.PlayerId).OnlineStatus);
        Assert.False(fixture.Socket.Frames.Reader.TryRead(out _));
    }

    [Fact]
    public async Task RevokingTheLoginSessionTerminatesItsSocketAndPresence()
    {
        Fixture fixture = new();
        Task connection = fixture.Websocket().GetWebsocket(CancellationToken.None);
        await fixture.Socket.ReadFrame();
        await fixture.Socket.Receiving.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("online", fixture.Presence.GetStatus(fixture.Session.PlayerId).OnlineStatus);

        fixture.Presence.RemoveSession(fixture.Session.SessionId);
        await connection.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("offline", fixture.Presence.GetStatus(fixture.Session.PlayerId).OnlineStatus);
    }

    [Fact]
    public async Task IdleConnectionsDoNotSchedulePopupsAndStillReceiveOrdinaryNotifications()
    {
        Fixture fixture = new();
        Websocket controller = fixture.Websocket();
        Task connection = controller.GetWebsocket(CancellationToken.None);
        await fixture.Socket.ReadFrame();
        await fixture.Socket.Receiving.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // The clock rejects timer creation, so an idle connection cannot schedule test messages.
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(connection.IsCompleted);
        Assert.False(fixture.Socket.Frames.Reader.TryRead(out _));

        fixture.Hub.Publish([fixture.Session.PlayerId], new("FRIENDS_RELATIONSHIP_UPDATE", new JsonObject(), DateTime.UtcNow));
        JsonNode ordinary = await fixture.Socket.ReadFrame();
        Assert.Equal("FRIENDS_RELATIONSHIP_UPDATE", ordinary["notificationType"]!.GetValue<string>());

        fixture.Socket.PeerClose();
        await connection.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(fixture.Socket.Frames.Reader.TryRead(out _));
    }

    [Fact]
    public async Task RequestCancellationClosesTheSubscriptionAndClearsPresence()
    {
        Fixture fixture = new();
        using CancellationTokenSource stop = new();
        Task connection = fixture.Websocket().GetWebsocket(stop.Token);
        JsonNode hello = await fixture.Socket.ReadFrame();
        Guid connectionId = hello["content"]!["connectionId"]!.GetValue<Guid>();
        await fixture.Socket.Receiving.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await stop.CancelAsync();
        await connection.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(fixture.Hub.UpdateNotificationTypes(fixture.Session.PlayerId, connectionId, []));
        Assert.Equal("offline", fixture.Presence.GetStatus(fixture.Session.PlayerId).OnlineStatus);
    }

    [Theory]
    [InlineData(false, true, StatusCodes.Status401Unauthorized)]
    [InlineData(true, false, StatusCodes.Status400BadRequest)]
    public async Task RejectsInvalidConnectionsBeforeAccepting(bool authenticated, bool websocket, int expectedStatus)
    {
        Fixture fixture = new();
        Websocket controller = fixture.Websocket(authenticated, websocket);
        await controller.GetWebsocket(CancellationToken.None);
        Assert.Equal(expectedStatus, controller.Response.StatusCode);
        Assert.False(fixture.Feature.Accepted);
        Assert.False(fixture.Socket.Receiving.Task.IsCompleted);
    }

    [Fact]
    public void SubscriptionUpdateRequiresTheConnectionOwnerAndReturnsEmptyJson()
    {
        Fixture fixture = new();
        using var own = fixture.Hub.Subscribe(fixture.Session.PlayerId, [], []);
        using var other = fixture.Hub.Subscribe(Guid.NewGuid(), [], []);
        NotificationSubscriptionsRequest request = new(["UBICONNECT_VISUAL_NOTIFICATION"]);

        Assert.IsType<UnauthorizedResult>(fixture.Websocket(false).UpdateSubscriptions(own.ConnectionId, request));
        Assert.IsType<NotFoundResult>(fixture.Websocket().UpdateSubscriptions(other.ConnectionId, request));
        Assert.IsType<BadRequestResult>(fixture.Websocket().UpdateSubscriptions(own.ConnectionId, new(null)));
        Assert.IsType<BadRequestResult>(fixture.Websocket().UpdateSubscriptions(own.ConnectionId, new([" "])));

        OkObjectResult result = Assert.IsType<OkObjectResult>(fixture.Websocket().UpdateSubscriptions(own.ConnectionId, request));
        Assert.Equal("{}", System.Text.Json.JsonSerializer.Serialize(result.Value));
    }

    private sealed class Fixture
    {
        public Session Session { get; } = new()
        {
            SessionId = Guid.NewGuid(),
            PlayerId = Guid.NewGuid(),
            UbiAppId = JdNextConstants.SwitchApplicationId
        };
        public UbiServicesNotificationHub Hub { get; } = new();
        public ManualClock Clock { get; } = new();
        public RecordingSocket Socket { get; } = new();
        public SocketFeature Feature { get; }
        public PresenceService Presence { get; }
        private readonly Mock<ISessionManager> sessions = new();

        public Fixture()
        {
            Feature = new(Socket);
            Presence = new(new PartyService(Hub, Clock), Clock);
            Session? found = Session;
            sessions.Setup(manager => manager.TryGetSessionById(Session.SessionId, out found)).Returns(true);
        }

        public Websocket Websocket(bool authenticated = true, bool websocket = true)
        {
            Feature.IsWebSocketRequest = websocket;
            Websocket controller = new(sessions.Object, Hub, Clock, NullLogger<Websocket>.Instance,
                Presence);
            Configure(controller, authenticated);
            controller.HttpContext.Features.Set<IHttpWebSocketFeature>(Feature);
            return controller;
        }

        private void Configure(ControllerBase controller, bool authenticated)
        {
            controller.ControllerContext = new() { HttpContext = new DefaultHttpContext() };
            controller.Request.Scheme = "https";
            controller.Request.Host = new("next.test");
            if (authenticated)
                controller.Request.Headers["ubi-sessionid"] = Session.SessionId.ToString();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => throw new InvalidOperationException("Notification connections must not schedule test messages.");

        public void Advance(TimeSpan elapsed) => now += elapsed;
    }

    private sealed class SocketFeature(RecordingSocket socket) : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest { get; set; }
        public bool Accepted { get; private set; }

        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            Accepted = true;
            return Task.FromResult<WebSocket>(socket);
        }
    }

    private sealed class RecordingSocket : WebSocket
    {
        public Channel<JsonNode> Frames { get; } = Channel.CreateUnbounded<JsonNode>();
        public TaskCompletionSource Receiving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CloseAcknowledged { get; private set; }
        public bool ConcurrentSend { get; private set; }
        private readonly TaskCompletionSource<WebSocketReceiveResult> receive = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private WebSocketState state = WebSocketState.Open;
        private int sending;

        public override WebSocketState State => state;
        public override WebSocketCloseStatus? CloseStatus => WebSocketCloseStatus.NormalClosure;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;

        public async Task<JsonNode> ReadFrame()
            => await Frames.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public void PeerClose()
        {
            state = WebSocketState.CloseReceived;
            receive.TrySetResult(new(0, WebSocketMessageType.Close, true));
        }

        public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            ConcurrentSend |= Interlocked.Exchange(ref sending, 1) != 0;
            try
            {
                Assert.Equal(WebSocketMessageType.Text, messageType);
                Assert.True(endOfMessage);
                await Frames.Writer.WriteAsync(JsonNode.Parse(buffer.AsSpan())!, cancellationToken);
                await Task.Yield();
            }
            finally
            {
                Interlocked.Exchange(ref sending, 0);
            }
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            Receiving.TrySetResult();
            return receive.Task.WaitAsync(cancellationToken);
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? description, CancellationToken cancellationToken)
        {
            ConcurrentSend |= Volatile.Read(ref sending) != 0;
            CloseAcknowledged = true;
            state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? description, CancellationToken cancellationToken)
            => CloseOutputAsync(closeStatus, description, cancellationToken);

        public override void Abort() => state = WebSocketState.Aborted;
        public override void Dispose() => state = WebSocketState.Closed;
    }
}
