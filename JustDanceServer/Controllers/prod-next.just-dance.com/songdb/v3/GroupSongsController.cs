using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.songdb.v3;

[ApiController]
[Route("songdb/v3")]
public sealed class GroupSongsController(
    IMapService maps, IPartyService parties, ISessionManager sessions) : ControllerBase
{
    [HttpPost("compute-group-song-offers")]
    [HttpPost("compute-group-song-offers/v2")]
    [RequestSizeLimit(262144)]
    public IActionResult GetOffers([FromBody] GroupSongOffersRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        if (request.MemberIds is not { Count: > 0 and <= PartyService.MaximumMembers }
            || request.MemberIds.Any(id => id == Guid.Empty)
            || request.MemberIds.Distinct().Count() != request.MemberIds.Count
            || request.SongIds?.Count > 4096
            || request.SongIds?.Any(string.IsNullOrWhiteSpace) == true)
            return BadRequest();

        PartySnapshot? party = parties.GetByProfileId(session.PlayerId);
        HashSet<Guid> members = party is null ? [session.PlayerId] : [.. party.Members.Select(member => member.ProfileId)];
        if (!request.MemberIds.Contains(session.PlayerId) || request.MemberIds.Any(id => !members.Contains(id)))
            return StatusCode(StatusCodes.Status403Forbidden);

        // This server grants its installed catalogue to every player. Do not advertise
        // requested songs that are absent, or invent ownership restrictions per edition.
        string[] unavailable = [.. (request.SongIds ?? []).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => Guid.TryParse(id, out Guid guid) ? !maps.Maps.ContainsKey(guid) : maps.GetMap(id) is null)];

        return Ok(new
        {
            memberIds = request.MemberIds,
            unavailableSongsPerMember = request.MemberIds.ToDictionary(id => id, _ => unavailable)
        });
    }

    [HttpGet("party-content-authorization/party/{partyId:guid}/map/{mapId:guid}/formatVersion/v0")]
    public IActionResult GetAuthorization([FromRoute] Guid partyId, [FromRoute] Guid mapId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        PartySnapshot? party = parties.Get(partyId);
        if (party is null || !party.Members.Any(member => member.ProfileId == session.PlayerId))
            return NotFound();

        if (!maps.TryGetMapName(mapId, out string mapName))
            return NotFound();

        string platform = ClientPlatform.FromRequest(Request);
        return maps.GetContentAuthorization(platform, mapName, ClientPlatform.VideoQualityCount(Request, platform)) is { } authorization
            ? Ok(authorization)
            : NotFound();
    }
}

public sealed record GroupSongOffersRequest(List<Guid> MemberIds, List<string>? SongIds = null);
