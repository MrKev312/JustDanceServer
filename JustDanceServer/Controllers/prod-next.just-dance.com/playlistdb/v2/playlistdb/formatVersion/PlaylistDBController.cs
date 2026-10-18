using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.playlistdb.v2.playlistdb.formatVersion;

[ApiController]
[Route("playlistdb/v2/playlistdb/formatVersion/v0")]
public class PlaylistDBController(IJdNextDiscoveryService discovery, ISessionManager sessions) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetFormatVersion()
    {
        string platform = ClientPlatform.FromRequest(Request);
        PlayerRequestContext context = PlayerRequestContextResolver.FromRequest(Request, sessions);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(await discovery.GetPlaylistDBAsync(platform, context.ProfileId));
    }
}
