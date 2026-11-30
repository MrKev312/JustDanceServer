using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

using System.Text.Json.Nodes;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;

[ApiController]
[Route("v1/profiles")]
public sealed class ConnectionsController(ISessionManager sessions, PresenceService presence, ISocialNotificationService social) : ControllerBase
{
    [HttpGet("connections")]
    public async Task<IActionResult> Get([FromQuery] string? profileIds, [FromQuery] string? applications,
        [FromQuery] string? messageTypes, [FromQuery] int limit = 100, [FromQuery] int offset = 0)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (limit is < 1 or > 100 || offset < 0
            || !TryParseIds(profileIds, out HashSet<Guid> profiles)
            || !TryParseIds(applications, out HashSet<Guid> apps) || profiles.Count > 100)
            return BadRequest();

        if (profiles.Count == 0)
            profiles.Add(session.PlayerId);
        profiles.IntersectWith(await social.GetVisibleProfilesAsync(session.PlayerId));
        string[] types = Split(messageTypes);
        if (types.Length > 256 || types.Any(type => type.Length > 128))
            return BadRequest();

        return Ok(new
        {
            connections = presence.GetConnections(profiles, session.PlayerId)
                .Where(info => apps.Count == 0 || apps.Contains(info.ApplicationId))
                .Where(info => types.Length == 0 || info.MessageTypes.Length == 0
                    || types.Intersect(info.MessageTypes, StringComparer.OrdinalIgnoreCase).Any())
                .Skip(offset).Take(limit)
        });
    }

    [HttpPut("{profileId:guid}/connections/{connectionId:guid}")]
    [RequestSizeLimit(65536)]
    public IActionResult Update(Guid profileId, Guid connectionId, [FromBody] ConnectionMetadataRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (session.PlayerId != profileId)
            return StatusCode(StatusCodes.Status403Forbidden);
        if (request.Obj is null)
            return BadRequest();

        return presence.UpdateMetadata(profileId, connectionId, request.Obj) ? Ok(new { }) : NotFound();
    }

    internal static bool TryParseIds(string? input, out HashSet<Guid> ids)
    {
        ids = [];
        foreach (string part in Split(input))
        {
            if (!Guid.TryParse(part, out Guid id) || id == Guid.Empty)
                return false;
            ids.Add(id);
        }

        return true;
    }

    private static string[] Split(string? input)
        => (input ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public sealed record ConnectionMetadataRequest(JsonObject? Obj);
