using JustDanceServer.Configuration;

using System.Text.Json.Nodes;

namespace JustDanceServer.Services;

public enum SocialRelayResult { Sent, InvalidRequest, Forbidden }

public interface ISocialNotificationService
{
    Task<HashSet<Guid>> GetVisibleProfilesAsync(Guid profileId);
    Task<SocialRelayResult> RelayAsync(Session sender, string type, Guid spaceId, JsonNode? content, IReadOnlyList<Guid> recipients);
    Task DancerCardChangedAsync(Guid profileId);
}

public sealed class SocialNotificationService(
    IFriendService friends,
    IPartyService parties,
    IUbiServicesNotificationHub notifications,
    TimeProvider clock,
    ILogger<SocialNotificationService> logger,
    IBlockService? blocks = null) : ISocialNotificationService
{
    public const string FriendDancerCard = "JD_CUSTOM_FRIEND_DANCER_CARD";
    public const string GroupDancerCard = "JD_CUSTOM_GROUP_DANCER_CARD";

    public async Task<HashSet<Guid>> GetVisibleProfilesAsync(Guid profileId)
    {
        HashSet<Guid> peers = await GetFriendsAsync(profileId);
        peers.UnionWith(GetGroupMembers(profileId));
        if (blocks is not null)
            peers.ExceptWith(await blocks.GetExcludedAsync(profileId));
        peers.Add(profileId);
        return peers;
    }

    public async Task<SocialRelayResult> RelayAsync(
        Session sender, string type, Guid spaceId, JsonNode? content, IReadOnlyList<Guid> recipients)
    {
        // This is not a generic broker: client-authored system notifications, rewards,
        // and dedicated-server assignments must never be accepted here.
        if (type is not (FriendDancerCard or GroupDancerCard)
            || spaceId != JdNextConstants.GameSpaceId
            || recipients.Count is 0 or > 50
            || recipients.Any(id => id == Guid.Empty)
            || content is not JsonValue value || !value.TryGetValue(out string? text)
            || !Guid.TryParse(text, out Guid changedProfile))
            return SocialRelayResult.InvalidRequest;

        if (changedProfile != sender.PlayerId)
            return SocialRelayResult.Forbidden;

        HashSet<Guid> allowed = type == FriendDancerCard
            ? await GetFriendsAsync(sender.PlayerId) : GetGroupMembers(sender.PlayerId);
        if (blocks is not null)
            allowed.ExceptWith(await blocks.GetExcludedAsync(sender.PlayerId));
        if (recipients.Any(id => !allowed.Contains(id)))
            return SocialRelayResult.Forbidden;

        // Validate the whole batch before delivering anything. Source identities come
        // from the authenticated session, never from client-supplied JSON.
        Publish(sender.PlayerId, type, recipients.Distinct(), sender.UbiAppId);
        return SocialRelayResult.Sent;
    }

    public async Task DancerCardChangedAsync(Guid profileId)
    {
        try
        {
            HashSet<Guid> excluded = blocks is null ? [] : await blocks.GetExcludedAsync(profileId);
            Publish(profileId, FriendDancerCard, (await GetFriendsAsync(profileId)).Except(excluded));
            Publish(profileId, GroupDancerCard, GetGroupMembers(profileId).Except(excluded));
        }
        catch (Exception exception)
        {
            // The card has already committed; a delivery failure must not undo it.
            logger.LogWarning(exception, "Could not broadcast dancer-card change for {ProfileId}.", profileId);
        }
    }

    private async Task<HashSet<Guid>> GetFriendsAsync(Guid profileId)
        => [.. (await friends.GetRelationshipsAsync(profileId)).Where(friend => friend.State == "Friends").Select(friend => friend.ProfileId)];

    private HashSet<Guid> GetGroupMembers(Guid profileId)
        => [.. parties.GetByProfileId(profileId)?.Members.Where(member => member.ProfileId != profileId).Select(member => member.ProfileId) ?? []];

    private void Publish(Guid profileId, string type, IEnumerable<Guid> recipients, Guid? applicationId = null)
        => notifications.Publish(recipients, new(type, JsonValue.Create(profileId.ToString())!,
            clock.GetUtcNow().UtcDateTime, JdNextConstants.GameSpaceId, profileId, applicationId));
}
