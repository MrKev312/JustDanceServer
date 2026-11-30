using JustDanceServer.Configuration;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustDanceServer.Controllers.prod_next.just_dance.com.content_catalogue.v1;

[ApiController]
[Route("content-catalogue/v1/catalog-info/buildid/{buildId}")]
public sealed class ContentCatalogueController(IOptions<ContentCatalogueSettings> settings) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromRoute] string buildId)
    {
        // Never return another edition's catalogue or use the song database here.
        // An unconfigured build retains the previous not-found behavior.
        return settings.Value.Builds.TryGetValue(buildId, out ContentCatalogueLocation? location)
            ? Ok(location)
            : NotFound();
    }
}
