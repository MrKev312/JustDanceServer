using JustDanceServer.Configuration;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.me.populations;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.me;

[ApiController]
[Route("v1/profiles/me/populations")]
public class Populations(IClassicJduDiscoveryService classicDiscoveryService, TimeProvider timeProvider) : ControllerBase
{
    [HttpGet]
    public IActionResult GetPopulations([FromQuery] string? spaceIds)
    {
        List<object> populations = [];
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;

        foreach (Guid spaceId in ParseSpaceIds(spaceIds))
        {
            if (spaceId == Jdu2020ClientProfiles.SwitchSessionSpaceId
                || spaceId == Jdu2020ClientProfiles.SwitchJmcsConfigurationSpaceId)
            {
                populations.AddRange(Data.CreateJdu2020Populations(spaceId, now));
                continue;
            }

            if (spaceId == Jdu2022ClientProfiles.Game.TargetSpaceId)
            {
                populations.AddRange(Data.CreateJdu2022Populations(now));
                continue;
            }

            if (ModernJduClientProfiles.IsKnownSpaceId(spaceId))
            {
                populations.Add(Data.CreateJdu2019Population(spaceId, now));
                continue;
            }

            if (ClassicJduClientProfiles.TryGetBySpaceId(
                spaceId,
                out ClassicJduClientProfile? classicProfile))
            {
                populations.Add(classicDiscoveryService.CreatePopulation(classicProfile));
            }
        }

        return Ok(new { populations });
    }

    private static IEnumerable<Guid> ParseSpaceIds(string? spaceIds)
        => spaceIds?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Guid.TryParse(value, out Guid parsed) ? parsed : (Guid?)null)
            .OfType<Guid>()
            .Distinct()
            ?? [];
}
