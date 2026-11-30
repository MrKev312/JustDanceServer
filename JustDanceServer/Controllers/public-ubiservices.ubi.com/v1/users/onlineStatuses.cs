using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.users;

[ApiController]
[Route("v1/users")]
public sealed class OnlineStatuses(ISessionManager sessions, PresenceService presence, ISocialNotificationService social) : ControllerBase
{
    [HttpGet("onlineStatuses", Name = "GetOnlineStatuses")]
    public async Task<IActionResult> GetOnlineStatuses([FromQuery] string? userIds)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (!ConnectionsController.TryParseIds(userIds, out HashSet<Guid> ids) || ids.Count > 100)
            return BadRequest();

        if (ids.Count == 0)
            ids.Add(session.PlayerId);
        HashSet<Guid> visible = await social.GetVisibleProfilesAsync(session.PlayerId);
        return Ok(new
        {
            onlineStatuses = ids.Select(id => visible.Contains(id)
                ? presence.GetStatus(id) : new PlayerOnlineStatus(id, "offline", false, []))
        });
    }

    [HttpGet("me/onlineStatuses")]
    public IActionResult GetOwnStatus()
        => RequestSessionResolver.TryResolve(Request, sessions, out Session? session)
            ? Ok(presence.GetStatus(session.PlayerId)) : Unauthorized();

    [HttpPut("me/onlineStatuses")]
    public IActionResult SetStatus([FromBody] ManualOnlineStatusRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (request.OnlineStatus is null || !presence.SetManualStatus(session.PlayerId, request.OnlineStatus))
            return BadRequest();

        return Ok(presence.GetStatus(session.PlayerId));
    }

    [HttpDelete("me/onlineStatuses/manualStatus")]
    public IActionResult ClearStatus()
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        presence.SetManualStatus(session.PlayerId, null);
        return Ok(presence.GetStatus(session.PlayerId));
    }
}

public sealed record ManualOnlineStatusRequest(string? OnlineStatus);
