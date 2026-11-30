using JustDanceServer.Configuration;
using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;

[ApiController]
[Route("v1/profiles/{profileId:guid}/standardpreferences")]
public sealed class StandardPreferencesController(UserDataContext db, ISessionManager sessions) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid profileId, [FromQuery] Guid spaceId)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (session.PlayerId != profileId)
            return StatusCode(StatusCodes.Status403Forbidden);
        if (spaceId != JdNextConstants.GameSpaceId)
            return NotFound();

        if (!await db.Profiles.AnyAsync(value => value.Id == profileId))
            return NotFound();

        bool enabled = await db.PlayerSocialPreferences.Where(value => value.ProfileId == profileId)
            .Select(value => (bool?)value.CrossPlayEnabled).SingleOrDefaultAsync() ?? true;
        return Ok(new { crossPlayEnabled = enabled });
    }

    [HttpPut]
    public async Task<IActionResult> Update(Guid profileId, [FromQuery] Guid spaceId, [FromBody] StandardPreferencesRequest request)
    {
        if (!RequestSessionResolver.TryResolve(Request, sessions, out Session? session))
            return Unauthorized();
        if (session.PlayerId != profileId)
            return StatusCode(StatusCodes.Status403Forbidden);
        if (spaceId != JdNextConstants.GameSpaceId)
            return NotFound();

        if (!await db.Profiles.AnyAsync(value => value.Id == profileId))
            return NotFound();

        if (request.CrossPlayEnabled is bool enabled)
        {
            if (db.Database.IsSqlite())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "PlayerSocialPreferences" ("ProfileId", "CrossPlayEnabled") VALUES ({profileId}, {enabled})
                    ON CONFLICT ("ProfileId") DO UPDATE SET "CrossPlayEnabled" = excluded."CrossPlayEnabled";
                    """);
            }
            else
            {
                PlayerSocialPreferences? saved = await db.PlayerSocialPreferences.FindAsync(profileId);
                if (saved is null)
                {
                    saved = new() { ProfileId = profileId };
                    db.PlayerSocialPreferences.Add(saved);
                }

                saved.CrossPlayEnabled = enabled;
                await db.SaveChangesAsync();
            }
        }

        return await Get(profileId, spaceId);
    }

    [HttpGet("/v1/spaces/{spaceId:jdnext}/standardpreferences")]
    public IActionResult GetDefaults([FromRoute] Guid spaceId)
        => RequestSessionResolver.TryResolve(Request, sessions, out _)
            ? Ok(new { crossPlayEnabled = true }) : Unauthorized();
}

public sealed record StandardPreferencesRequest(bool? CrossPlayEnabled);
