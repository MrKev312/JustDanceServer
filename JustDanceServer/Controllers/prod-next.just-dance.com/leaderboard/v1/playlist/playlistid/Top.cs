using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.leaderboard.v1.playlist.playlistid;

[ApiController]
[Route("leaderboard/v1/playlist/{playlistId:guid}/top")]
public class Top(IUserDataService userDataService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromRoute] Guid playlistId, [FromQuery] int limit = 10, [FromQuery] int skip = 0)
    {
        // Get the leaderboard for the mapId
        Leaderboard leaderboard = await userDataService.QueryPlaylistAsync(playlistId,
            new(Limit: limit, Offset: skip, Platform: LeaderboardQuery.RequestedPlatform(Request)));

        // Return the leaderboard
        return Ok(leaderboard);
    }
}
