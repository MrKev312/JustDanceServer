using JustDanceServer.Configuration;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.recommendation.v3;

[ApiController]
[Route("recommendation/v3")]
public sealed class RelatedSongsController(IRelatedSongService recommendations, IOptions<UrlSettings> urls,
    IJdNextDiscoveryService discovery, ISessionManager sessions) : ControllerBase
{
    [HttpGet("related-songs")]
    public IActionResult GetRelatedSongsUrl()
    {
        string host = urls.Value.HostUrl.Trim().TrimEnd('/');
        if (!host.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && !host.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            host = $"https://{host}";

        return Content($"{host}/recommendation/v3/related-songs/database", "text/plain");
    }

    [HttpGet("related-songs/database")]
    public IActionResult GetRelatedSongsDatabase() => Ok(recommendations.RelatedSongs);

    [HttpPost("next-steps")]
    public async Task<IActionResult> GetNextSteps()
    {
        PlayerRequestContext context = PlayerRequestContextResolver.FromRequest(Request, sessions);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(new { mapnames = await discovery.GetNextStepsAsync(context.ProfileId) });
    }
}
