using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;

[ApiController]
[Route("v2/websocket")]
public sealed class Websocket(
    ISessionManager sessionManager,
    IUbiServicesNotificationHub notifications,
    TimeProvider clock,
    ILogger<Websocket> logger,
    PresenceService presence) : ControllerBase
{
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerOptions.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [HttpGet]
    public async Task GetWebsocket(CancellationToken cancellationToken)
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
        {
            logger.LogWarning("Notification WebSocket rejected: no active authenticated session.");
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using WebSocket socket = await HttpContext.WebSockets.AcceptWebSocketAsync();
        using UbiServicesNotificationSubscription subscription = notifications.Subscribe(
            session.PlayerId,
            ParseNotificationTypes(Request.Query["NotificationTypes"].ToString()),
            ParseSpaceIds(Request.Query["SpaceIds"].ToString()));

        Guid connectionId = subscription.ConnectionId;
        string contactUrl = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/v2/connections/{connectionId}/notifications";
        using PresenceRegistration registration = presence.Connect(session, connectionId, contactUrl,
            ParseNotificationTypes(Request.Query["NotificationTypes"].ToString()));
        using CancellationTokenSource connectionCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, registration.Revoked);
        logger.LogInformation("Notification WebSocket connected: {ConnectionId}, profile {ProfileId}.",
            connectionId, session.PlayerId);

        try
        {
            await SendAsync(socket, new UbiServicesNotification(
                "US_CONNECTION_ESTABLISHED",
                new JsonObject
                {
                    ["connectionId"] = connectionId,
                    // The SDK sends subscription changes here, not to the WebSocket URL.
                    ["contactUrl"] = contactUrl
                },
                clock.GetUtcNow().UtcDateTime), connectionCancellation.Token);

            Task sender = SendNotificationsAsync(socket, subscription, connectionCancellation.Token);
            Task receiver = ReceiveUntilClosedAsync(socket, connectionCancellation.Token);

            try
            {
                await Task.WhenAny(sender, receiver);
            }
            finally
            {
                await connectionCancellation.CancelAsync();
                await Task.WhenAll(sender, receiver);
            }
        }
        catch (OperationCanceledException) when (connectionCancellation.IsCancellationRequested)
        {
        }
        catch (WebSocketException exception)
        {
            logger.LogWarning("Notification WebSocket {ConnectionId} ended with {ErrorCode}.",
                connectionId, exception.WebSocketErrorCode);
        }
        finally
        {
            // Do not race CloseOutputAsync against the single socket writer.
            if (socket.State == WebSocketState.CloseReceived)
            {
                using CancellationTokenSource closeTimeout = new(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, closeTimeout.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
                {
                }
            }

            logger.LogInformation("Notification WebSocket disconnected: {ConnectionId}.", connectionId);
        }
    }

    [HttpPut("/v2/connections/{connectionId:guid}/notifications")]
    [HttpPatch("/v2/connections/{connectionId:guid}/notifications")]
    public IActionResult UpdateSubscriptions(Guid connectionId, [FromBody] NotificationSubscriptionsRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();

        if (request.NotificationType is null || request.NotificationType.Length > 256
            || request.NotificationType.Any(type => string.IsNullOrWhiteSpace(type) || type.Length > 128))
        {
            return BadRequest();
        }

        if (!notifications.UpdateNotificationTypes(session.PlayerId, connectionId, request.NotificationType))
            return NotFound();

        presence.UpdateMessageTypes(session.PlayerId, connectionId, request.NotificationType);

        logger.LogInformation("Notification subscriptions updated: {ConnectionId}, {Count} types.",
            connectionId, request.NotificationType.Length);
        return Ok(new { });
    }

    private static IEnumerable<string> ParseNotificationTypes(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<Guid> ParseSpaceIds(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Guid.TryParse(value, out Guid id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty);

    private async Task SendNotificationsAsync(
        WebSocket socket,
        UbiServicesNotificationSubscription subscription,
        CancellationToken cancellationToken)
    {
        await foreach (UbiServicesNotification notification in
            subscription.Notifications.ReadAllAsync(cancellationToken))
        {
            await SendAsync(socket, notification, cancellationToken);
            logger.LogInformation("Notification frame sent: {ConnectionId}, {NotificationType}.",
                subscription.ConnectionId, notification.NotificationType);
        }
    }

    private static Task SendAsync(
        WebSocket socket,
        UbiServicesNotification notification,
        CancellationToken cancellationToken)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            notification.NotificationType,
            notification.Content,
            notification.DatePosted,
            notification.SpaceId,
            notification.SourceProfileId,
            notification.SourceApplicationId
        }, WireJson);
        return socket.SendAsync(
            payload,
            WebSocketMessageType.Text,
            true,
            cancellationToken);
    }

    private static async Task ReceiveUntilClosedAsync(
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[1024];
        while (socket.State == WebSocketState.Open)
        {
            ValueWebSocketReceiveResult result = await socket.ReceiveAsync(
                buffer.AsMemory(),
                cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
        }
    }
}

public sealed record NotificationSubscriptionsRequest(string[]? NotificationType);
