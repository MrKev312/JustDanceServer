using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.leaderboard.v1.map.mapid.ghostmode;

[ApiController]
[Route("leaderboard/v1/map/{mapId:guid}/ghostmode/opponent")]
public class Opponent(
    IUserDataService userDataService,
    ISessionManager sessionManager,
    IMapService mapService) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(262144)]
    public async Task<IActionResult> Post([FromRoute] Guid mapId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] GhostOpponentRequest? request = null)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();

        request ??= new();
        if (request.FriendsId?.Count > 2000 || request.BlockedProfilesId?.Count > 2000)
            return BadRequest();

        if (!mapService.TryGetMapName(mapId, out string mapName))
            return NotFound();

        Leaderboard leaderboard = await userDataService.GetChallengeOpponentAsync(mapName, session.PlayerId,
            request, LeaderboardQuery.RequestedPlatform(Request));

        // Return the leaderboard
        return Ok(leaderboard);
    }
}
