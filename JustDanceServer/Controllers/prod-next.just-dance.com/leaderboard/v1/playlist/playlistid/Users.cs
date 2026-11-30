using JustDanceServer.JustDanceClasses.Endpoints;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

using System.Text.Json.Serialization;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.leaderboard.playlist.playlistid;

[ApiController]
[Route("leaderboard/v1/playlist/{playlistId:guid}/users")]
public class Users(IUserDataService userDataService) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Post([FromRoute] Guid playlistId, [FromBody] RequestBody userIds)
    {
        // Get the profiles of the users
        if (userIds.Users is null || userIds.Users.Count > 100)
            return BadRequest();

        Leaderboard leaderboard = await userDataService.QueryPlaylistAsync(playlistId,
            new(Limit: 100, Users: userIds.Users, Platform: LeaderboardQuery.RequestedPlatform(Request)));

        // Return the profiles
        return Ok(leaderboard);
    }

    public class RequestBody
    {
        [JsonPropertyName("users")]
        public List<Guid> Users { get; set; } = [];
    }
}
