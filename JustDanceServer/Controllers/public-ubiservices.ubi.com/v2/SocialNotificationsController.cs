using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

using System.Text.Json.Nodes;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;

[ApiController]
[Route("v2/profiles")]
[RequestSizeLimit(16384)]
public sealed class SocialNotificationsController(ISessionManager sessions, ISocialNotificationService social) : ControllerBase
{
    [HttpPost("{profileId:guid}/notifications")]
    public Task<IActionResult> Send(Guid profileId, [FromBody] SocialNotificationRequest request)
        => Relay(request, [profileId]);

    [HttpPost("notifications")]
    public Task<IActionResult> SendBatch([FromBody] SocialNotificationRequest request)
        => Relay(request, request.ProfileIds ?? []);

    private async Task<IActionResult> Relay(SocialNotificationRequest request, Guid[] recipients)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        return await social.RelayAsync(session, request.NotificationType, request.SpaceId, request.Content, recipients) switch
        {
            SocialRelayResult.Sent => Ok(new { }),
            SocialRelayResult.Forbidden => StatusCode(StatusCodes.Status403Forbidden),
            _ => BadRequest()
        };
    }
}

public sealed record SocialNotificationRequest(string NotificationType, Guid SpaceId, JsonNode? Content, Guid[]? ProfileIds = null);
