using Microsoft.AspNetCore.Mvc;

using JustDanceServer.Services;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;

[ApiController]
[Route("v1/profiles/{guid:guid}/blocks")]
public sealed class Blocks(IBlockService blocks, ISessionManager sessions) : ControllerBase
{
    [HttpGet(Name = "GetBlocks")]
    public async Task<IActionResult> GetBlocks([FromRoute] Guid guid)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (session.PlayerId != guid)
            return StatusCode(StatusCodes.Status403Forbidden);

        return Ok(new
        {
            groupId = guid,
            profiles = (await blocks.GetAsync(guid)).Select(block => new
            {
                profileId = block.BlockedProfileId,
                addedAt = block.CreatedAt
            })
        });
    }

    [HttpPost]
    [RequestSizeLimit(1024)]
    public Task<IActionResult> Block([FromRoute] Guid guid, [FromBody] BlockProfileRequest request)
        => Change(guid, request.ProfileId, true);

    [HttpDelete("{blockedProfileId:guid}")]
    public Task<IActionResult> Unblock([FromRoute] Guid guid, [FromRoute] Guid blockedProfileId)
        => Change(guid, blockedProfileId, false);

    private async Task<IActionResult> Change(Guid owner, Guid target, bool blocked)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (session.PlayerId != owner)
            return StatusCode(StatusCodes.Status403Forbidden);

        return await blocks.SetAsync(owner, target, blocked)
            ? Ok(new { groupId = owner })
            : BadRequest("Invalid profile.");
    }
}

public sealed record BlockProfileRequest(Guid ProfileId, Guid? SpaceId = null);
