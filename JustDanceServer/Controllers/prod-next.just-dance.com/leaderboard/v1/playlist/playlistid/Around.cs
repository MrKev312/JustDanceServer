using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.leaderboard.playlist.playlistid;

[ApiController]
[Route("leaderboard/v1/playlist/{playlistId:guid}/around")]
public class Around(IUserDataService userDataService, ISessionManager sessionManager) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromRoute] Guid playlistId, [FromQuery] int limit = 3)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessionManager, out Session? session))
            return Unauthorized();

        // Get the leaderboard for the mapId
        Leaderboard leaderboard = await userDataService.QueryPlaylistAsync(playlistId,
            new(Limit: limit, Around: session.PlayerId, Platform: LeaderboardQuery.RequestedPlatform(Request)));

        // Return the leaderboard
        return Ok(leaderboard);
    }
}
