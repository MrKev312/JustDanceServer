using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.matchmaking.v1;

[ApiController]
[Route("matchmaking/v1/allocate-server")]
public sealed class ServerAllocationController(
    IPartyService parties, IMapService maps, ISessionManager sessions) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(16384)]
    public IActionResult Allocate([FromBody] ServerAllocationRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        if (request.MatchMetadata is not { NbPlayer: > 0 and <= PartyService.MaximumMembers, MapList.Count: > 0 and <= 100 } metadata
            || metadata.MapList.Any(string.IsNullOrWhiteSpace))
            return BadRequest();

        PartySnapshot? party = parties.GetByProfileId(session.PlayerId);
        if (party is null || party.OwnerProfileId != session.PlayerId)
            return StatusCode(StatusCodes.Status403Forbidden);

        if (party.Members.Count != metadata.NbPlayer)
            return Conflict("Group membership changed; refresh the group before allocating.");

        if (metadata.MapList.Any(id => Guid.TryParse(id, out Guid guid) ? !maps.Maps.ContainsKey(guid) : maps.GetMap(id) is null))
            return NotFound("A requested song is not installed.");

        // NX clients use Harbour/Keel authenticated streams, not HTTP or a raw TCP
        // protobuf relay. Do not publish fictitious host/port data to the group.
        return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Gameplay transport is not available",
            detail: "The local Harbour/Keel listener and key-service provisioning are not implemented yet.");
    }
}

public sealed record ServerAllocationRequest(MatchMetadata MatchMetadata);
public sealed record MatchMetadata(int NbPlayer, List<string> MapList);
