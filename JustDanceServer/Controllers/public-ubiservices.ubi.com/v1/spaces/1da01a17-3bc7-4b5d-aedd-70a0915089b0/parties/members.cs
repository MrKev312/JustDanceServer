using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

using System.Text.Json.Nodes;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.spaces._1da01a17_3bc7_4b5d_aedd_70a0915089b0.parties;

[ApiController]
[Route("v1/spaces/{spaceId:jdnext}/parties/{partyId:guid}/members")]
public sealed class Members(IPartyService partyService, ISessionManager sessionManager,
    IBlockService? blocks = null) : ControllerBase
{
    [HttpGet(Name = "GetMembers")]
    public IActionResult GetMembers([FromRoute] Guid spaceId, [FromRoute] Guid partyId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();

        PartySnapshot? party = partyService.Get(partyId);
        if (party is null || !party.Members.Any(member => member.ProfileId == session.PlayerId))
            return NotFound();

        return Ok(new
        {
            ownerProfileId = party.OwnerProfileId,
            members = party.Members.Select(PartyWireProjection.ToResponse)
        });
    }

    [HttpPut("{profileId:guid}")]
    [RequestSizeLimit(65536)]
    public IActionResult UpdateMember(
        [FromRoute] Guid spaceId,
        [FromRoute] Guid partyId,
        [FromRoute] Guid profileId,
        [FromBody] UpdatePartyMemberRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();
        if (request.Obj is null || request.Revision < 1)
            return BadRequest();

        PartyMutationResult result = partyService.UpdateMember(partyId, session.PlayerId, profileId, request.Revision, request.Obj);
        if (result == PartyMutationResult.Success)
        {
            PartyMemberSnapshot? updated = partyService.Get(partyId)?.Members.FirstOrDefault(member => member.ProfileId == profileId);
            return updated is null ? NotFound() : Ok(PartyWireProjection.ToResponse(updated));
        }

        return result switch
        {
            PartyMutationResult.NotFound => NotFound(),
            PartyMutationResult.Conflict => Conflict(new { message = "Member revision changed; refresh and retry." }),
            _ => StatusCode(StatusCodes.Status403Forbidden)
        };
    }

    [HttpPost]
    public async Task<IActionResult> Join(
        [FromRoute] Guid spaceId,
        [FromRoute] Guid partyId,
        [FromBody] JoinPartyRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();
        PartySnapshot? party = partyService.Get(partyId);
        if (party is null || (blocks is not null && !await blocks.CanJoinAsync(session.PlayerId, party)))
            return StatusCode(StatusCodes.Status403Forbidden);

        return partyService.Join(partyId, session.PlayerId, request.AccessToken)
            ? Ok(new { })
            : BadRequest("The party access token is invalid or expired.");
    }

    [HttpDelete("{profileId:guid}", Name = "DeleteMember")]
    public IActionResult DeleteMember(
        [FromRoute] Guid spaceId,
        [FromRoute] Guid partyId,
        [FromRoute] Guid profileId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();
        return partyService.Leave(partyId, profileId, session.PlayerId) ? Ok() : StatusCode(StatusCodes.Status403Forbidden);
    }
}

public sealed record JoinPartyRequest(string AccessToken);
public sealed record UpdatePartyMemberRequest(long Revision, JsonObject? Obj);
