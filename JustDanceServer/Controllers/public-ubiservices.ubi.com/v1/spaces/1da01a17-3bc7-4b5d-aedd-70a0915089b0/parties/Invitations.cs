using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.spaces._1da01a17_3bc7_4b5d_aedd_70a0915089b0.parties;

[ApiController]
[Route("v1/spaces/{spaceId:jdnext}/parties/{partyId:guid}/invitations")]
public sealed class Invitations(IPartyService partyService, ISessionManager sessionManager,
    IFriendService friends, IBlockService? blocks = null) : ControllerBase
{
    [HttpGet(Name = "GetInvitations")]
    public IActionResult GetInvitations([FromRoute] Guid spaceId, [FromRoute] Guid partyId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();
        PartySnapshot? party = partyService.Get(partyId);
        return party is null || !party.Members.Any(member => member.ProfileId == session.PlayerId)
            ? NotFound() : Ok(new
            {
                invitations = party.Invitations.Select(invite => new
                {
                    inviterProfileId = invite.InvitedByProfileId,
                    inviteeProfileId = invite.ProfileId,
                    invite.CreatedAt,
                    invite.ExpiresAt
                })
            });
    }

    [HttpPost]
    [HttpPost("/v1/spaces/{spaceId:jdnext}/parties/{partyId:guid}/invitationsWorkflow")]
    [RequestSizeLimit(16384)]
    public async Task<IActionResult> Invite(
        [FromRoute] Guid spaceId,
        [FromRoute] Guid partyId,
        [FromBody] PartyInvitationRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();
        if (request.InviterProfileId is Guid inviter && inviter != session.PlayerId)
            return StatusCode(StatusCodes.Status403Forbidden);

        Guid invitee = request.InviteeProfileId ?? request.ProfileId;
        PartySnapshot? party = partyService.Get(partyId);
        if (party is null || (blocks is not null && !await blocks.CanJoinAsync(invitee, party)))
            return StatusCode(StatusCodes.Status403Forbidden);

        if (!(await friends.GetRelationshipsAsync(session.PlayerId)).Any(friend => friend.ProfileId == invitee && friend.State == "Friends"))
            return StatusCode(StatusCodes.Status403Forbidden);

        return partyService.Invite(partyId, session.PlayerId, invitee) ? Ok(new { }) : StatusCode(StatusCodes.Status403Forbidden);
    }

    [HttpPut("{profileId:guid}/state")]
    [RequestSizeLimit(1024)]
    public async Task<IActionResult> UpdateState(
        [FromRoute] Guid spaceId,
        [FromRoute] Guid partyId,
        [FromRoute] Guid profileId,
        [FromBody] PartyInvitationStateRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();

        if (request.State == "accepting")
        {
            if (session.PlayerId != profileId)
                return StatusCode(StatusCodes.Status403Forbidden);
            PartySnapshot? party = partyService.Get(partyId);
            if (party is null || (blocks is not null && !await blocks.CanJoinAsync(profileId, party)))
                return StatusCode(StatusCodes.Status403Forbidden);

            return partyService.AcceptInvitation(partyId, profileId) switch
            {
                PartyMutationResult.Success => Ok(new { }),
                PartyMutationResult.NotFound => NotFound(),
                PartyMutationResult.Full => Conflict(new { message = "The party is full." }),
                _ => StatusCode(StatusCodes.Status403Forbidden)
            };
        }

        if (request.State is not ("cancelling" or "declining"))
            return BadRequest();
        if ((request.State == "declining") != (session.PlayerId == profileId))
            return StatusCode(StatusCodes.Status403Forbidden);

        return partyService.RemoveInvitation(partyId, session.PlayerId, profileId)
            ? Ok(new { }) : StatusCode(StatusCodes.Status403Forbidden);
    }

    [HttpDelete("{profileId:guid}")]
    public IActionResult Remove(
        [FromRoute] Guid spaceId,
        [FromRoute] Guid partyId,
        [FromRoute] Guid profileId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();
        return partyService.RemoveInvitation(partyId, session.PlayerId, profileId) ? Ok() : StatusCode(StatusCodes.Status403Forbidden);
    }
}

public sealed record PartyInvitationRequest(Guid ProfileId, Guid? InviteeProfileId = null, Guid? InviterProfileId = null);
public sealed record PartyInvitationStateRequest(string State);
