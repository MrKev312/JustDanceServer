using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.leaderboard.v1.map.mapid;

[ApiController]
[Route("leaderboard/v1/map/{mapId:guid}/around")]
public class Around(
    IUserDataService userDataService,
    ISessionManager sessionManager,
    IMapService mapService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromRoute] Guid mapId, [FromQuery] int limit = 3)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();

        if (!mapService.TryGetMapName(mapId, out string mapName))
            return NotFound();

        Leaderboard leaderboard = await userDataService.QueryMapAsync(mapName,
            new(Limit: limit, Around: session.PlayerId, Platform: LeaderboardQuery.RequestedPlatform(Request)));

        // Return the leaderboard
        return Ok(leaderboard);
    }
}
