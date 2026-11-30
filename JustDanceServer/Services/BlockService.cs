using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;

using Microsoft.EntityFrameworkCore;

using System.Text.Json.Nodes;

namespace JustDanceServer.Services;

public interface IBlockService
{
    Task<IReadOnlyList<PlayerBlock>> GetAsync(Guid profileId);
    Task<HashSet<Guid>> GetExcludedAsync(Guid profileId);
    Task<bool> SetAsync(Guid profileId, Guid target, bool blocked);
    Task<bool> CanJoinAsync(Guid profileId, PartySnapshot party);
}

public sealed class BlockService(UserDataContext db, IPartyService parties,
    IUbiServicesNotificationHub notifications, TimeProvider clock) : IBlockService
{
    public async Task<IReadOnlyList<PlayerBlock>> GetAsync(Guid profileId)
        => await db.PlayerBlocks.AsNoTracking().Where(block => block.ProfileId == profileId)
            .OrderBy(block => block.CreatedAt).ThenBy(block => block.BlockedProfileId).ToListAsync();

    public async Task<HashSet<Guid>> GetExcludedAsync(Guid profileId)
        => await db.PlayerBlocks.AsNoTracking()
            .Where(block => block.ProfileId == profileId || block.BlockedProfileId == profileId)
            .Select(block => block.ProfileId == profileId ? block.BlockedProfileId : block.ProfileId)
            .ToHashSetAsync();

    public async Task<bool> CanJoinAsync(Guid profileId, PartySnapshot party)
    {
        HashSet<Guid> excluded = await GetExcludedAsync(profileId);
        return !party.Members.Any(member => excluded.Contains(member.ProfileId));
    }

    public async Task<bool> SetAsync(Guid profileId, Guid target, bool blocked)
    {
        if (profileId == Guid.Empty || target == Guid.Empty || profileId == target)
            return false;

        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Profiles.CountAsync(profile => profile.Id == profileId || profile.Id == target) != 2)
            return false;

        PlayerBlock? entry = await db.PlayerBlocks.FindAsync(profileId, target);
        bool changed = blocked != (entry is not null);
        DateTime now = clock.GetUtcNow().UtcDateTime;
        if (blocked && entry is null)
            db.PlayerBlocks.Add(new() { ProfileId = profileId, BlockedProfileId = target, CreatedAt = now });
        else if (!blocked && entry is not null)
            db.PlayerBlocks.Remove(entry);

        Friendship? relationship = blocked ? await db.Friendships.SingleOrDefaultAsync(friend =>
            (friend.FirstProfileId == profileId && friend.SecondProfileId == target)
            || (friend.FirstProfileId == target && friend.SecondProfileId == profileId)) : null;
        if (relationship is not null)
            db.Friendships.Remove(relationship);

        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        if (blocked)
            SeparateParties(profileId, target);

        if (relationship is not null)
        {
            PublishRelationshipRemoved(profileId, target, now);
            PublishRelationshipRemoved(target, profileId, now);
        }

        if (changed)
        {
            JsonObject content = new()
            {
                ["profileId"] = profileId,
                [blocked ? "blockedProfileId" : "unblockedProfileId"] = target
            };
            notifications.Publish([profileId], new(blocked ? "BLOCKLIST_ADD" : "BLOCKLIST_REMOVE", content, now));
        }

        return true;
    }

    private void SeparateParties(Guid profileId, Guid target)
    {
        PartySnapshot? ownParty = parties.GetByProfileId(profileId);
        PartySnapshot? targetParty = parties.GetByProfileId(target);
        if (ownParty is not null)
            parties.RemoveInvitation(ownParty.PartyId, ownParty.OwnerProfileId, target);
        if (targetParty is not null)
            parties.RemoveInvitation(targetParty.PartyId, targetParty.OwnerProfileId, profileId);

        // Leave rather than letting a non-leader eject another player. Join and invite
        // checks also reject old access tokens while either direction remains blocked.
        if (ownParty is not null && ownParty.PartyId == targetParty?.PartyId)
            parties.Leave(ownParty.PartyId, profileId, profileId);
    }

    private void PublishRelationshipRemoved(Guid recipient, Guid other, DateTime now)
        => notifications.Publish([recipient], new("FRIENDS_RELATIONSHIP_UPDATE", new JsonObject
        {
            ["fromProfileId"] = other,
            ["state"] = "NoRelationship",
            ["lastModified"] = now
        }, now));
}
