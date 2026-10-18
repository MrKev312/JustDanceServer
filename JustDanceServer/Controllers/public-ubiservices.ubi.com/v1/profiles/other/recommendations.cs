using JustDanceServer.Configuration;
using JustDanceServer.Services;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Utilities;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;

[ApiController]
[Route("v1/profiles/{guid:guid}/recommendations")]
public class Recommendations(IOptions<PathSettings> pathSettings,
    IFileSystem fileSystem, IJdNextDiscoveryService discovery, ISessionManager sessions) : ControllerBase
{
    [HttpGet(Name = "GetRecommendations")]
    public async Task<IActionResult> GetRecommendations([FromRoute] Guid guid)
    {
        PlayerRequestContext context = PlayerRequestContextResolver.FromRequest(Request, sessions);
        if (context.Family == ProgressionFamily.JDPlus)
        {
            if (context.ProfileId is null)
                return Unauthorized();

            if (context.ProfileId != guid)
                return StatusCode(StatusCodes.Status403Forbidden);

            Response.Headers.CacheControl = "private, no-store";
            return Ok(await discovery.GetRecommendationsAsync(context));
        }

        // Older JDU callers retain their existing static response contract.
        string recommendationsJson = Path.Combine(pathSettings.Value.JsonsPath, "recommendations.json");

        return fileSystem.FileExists(recommendationsJson)
            ? File(fileSystem.OpenRead(recommendationsJson), "application/json")
            : Ok(new RecommendationsResponse());
    }
}

public class RecommendationsResponse
{
    public Dictionary<string, List<Recommendation>> Recommendations { get; set; } = [];
}

public class Recommendation
{
    public Guid Id { get; set; }
    [JsonDateFormat("yyyy-MM-dd HH:mm:ss")]
    public DateTime ModifiedAt { get; set; }
}
