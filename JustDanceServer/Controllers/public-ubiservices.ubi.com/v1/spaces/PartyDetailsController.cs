using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

using System.Text.Json.Nodes;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.spaces;

[ApiController]
[Route("v1/spaces/{spaceId:jdnext}/parties/{partyId:guid}")]
public sealed class PartyDetailsController(IPartyService parties, ISessionManager sessions) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromRoute] Guid spaceId, [FromRoute] Guid partyId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        PartySnapshot? party = parties.Get(partyId);
        return party is null || !party.Members.Any(member => member.ProfileId == session.PlayerId)
            ? NotFound() : Ok(PartyWireProjection.ToResponse(party));
    }

    [HttpPut]
    [RequestSizeLimit(65536)]
    public IActionResult Update([FromRoute] Guid spaceId, [FromRoute] Guid partyId, [FromBody] UpdatePartyRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (request.OwnerProfileId == Guid.Empty || string.IsNullOrWhiteSpace(request.Revision))
            return BadRequest();

        PartyMutationResult result = parties.Update(partyId, session.PlayerId,
            request.OwnerProfileId, request.Revision, request.Obj);
        if (result == PartyMutationResult.Success)
        {
            PartySnapshot? updated = parties.Get(partyId);
            return updated is null ? NotFound() : Ok(PartyWireProjection.ToResponse(updated));
        }

        return result switch
        {
            PartyMutationResult.NotFound => NotFound(),
            PartyMutationResult.Conflict => Conflict(new { message = "Party revision changed; refresh and retry." }),
            _ => StatusCode(StatusCodes.Status403Forbidden)
        };
    }

    [HttpDelete]
    public IActionResult Delete([FromRoute] Guid spaceId, [FromRoute] Guid partyId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();

        return parties.Delete(partyId, session.PlayerId) ? Ok(new { }) : StatusCode(StatusCodes.Status403Forbidden);
    }
}

public sealed record UpdatePartyRequest(Guid OwnerProfileId, string Revision, JsonObject? Obj);
