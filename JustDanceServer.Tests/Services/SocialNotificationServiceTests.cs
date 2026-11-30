using JustDanceServer.Configuration;
using JustDanceServer.Services;

using Microsoft.Extensions.Logging.Abstractions;

using Moq;

using System.Text.Json.Nodes;

namespace JustDanceServer.Tests.Services;

public sealed class SocialNotificationServiceTests
{
    private readonly UbiServicesNotificationHub hub = new();
    private readonly Mock<IFriendService> friends = new();
    private readonly PartyService parties;
    private readonly SocialNotificationService service;
    private readonly Session sender = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = Guid.NewGuid() };
    private readonly Guid friend = Guid.NewGuid();
    private readonly Guid member = Guid.NewGuid();

    public SocialNotificationServiceTests()
    {
        parties = new(hub, TimeProvider.System);
        var party = parties.Create(sender.PlayerId);
        parties.Invite(party.PartyId, sender.PlayerId, member);
        parties.AcceptInvitation(party.PartyId, member);
        friends.Setup(value => value.GetRelationshipsAsync(sender.PlayerId))
            .ReturnsAsync([new(friend, "Friends"), new(Guid.NewGuid(), "InviteSent")]);
        service = new(friends.Object, parties, hub, TimeProvider.System, NullLogger<SocialNotificationService>.Instance);
    }

    [Fact]
    public async Task CardUpdatesDeliverStringPayloadToFriendsAndGroupWithServerIdentity()
    {
        using var friendSocket = hub.Subscribe(friend, [], []);
        using var memberSocket = hub.Subscribe(member, [], []);
        using var outsider = hub.Subscribe(Guid.NewGuid(), [], []);
        await service.DancerCardChangedAsync(sender.PlayerId);
        Assert.True(friendSocket.Notifications.TryRead(out var friendEvent));
        Assert.True(memberSocket.Notifications.TryRead(out var groupEvent));
        Assert.Equal(SocialNotificationService.FriendDancerCard, friendEvent.NotificationType);
        Assert.Equal(SocialNotificationService.GroupDancerCard, groupEvent.NotificationType);
        Assert.Equal(sender.PlayerId.ToString(), groupEvent.Content.GetValue<string>());
        Assert.Equal(sender.PlayerId, groupEvent.SourceProfileId);
        Assert.False(outsider.Notifications.TryRead(out _));
    }

    [Fact]
    public async Task RelayValidatesWholeBatchAndRejectsSpoofedAndSystemEvents()
    {
        using var connection = hub.Subscribe(friend, [], []);
        JsonNode content = JsonValue.Create(sender.PlayerId.ToString())!;
        Assert.Equal(SocialRelayResult.Forbidden, await service.RelayAsync(sender, SocialNotificationService.FriendDancerCard,
            JdNextConstants.GameSpaceId, content, [friend, Guid.NewGuid()]));
        Assert.False(connection.Notifications.TryRead(out _));
        Assert.Equal(SocialRelayResult.Forbidden, await service.RelayAsync(sender, SocialNotificationService.FriendDancerCard,
            JdNextConstants.GameSpaceId, JsonValue.Create(friend.ToString()), [friend]));
        Assert.Equal(SocialRelayResult.InvalidRequest, await service.RelayAsync(sender, "JD_CUSTOM_GROUP_SERVER",
            JdNextConstants.GameSpaceId, content, [friend]));
        Assert.Equal(SocialRelayResult.InvalidRequest, await service.RelayAsync(sender, SocialNotificationService.FriendDancerCard,
            Guid.NewGuid(), content, [friend]));
        Assert.Equal(SocialRelayResult.Sent, await service.RelayAsync(sender, SocialNotificationService.FriendDancerCard,
            JdNextConstants.GameSpaceId, content, [friend, friend]));
        Assert.True(connection.Notifications.TryRead(out var notification));
        Assert.Equal(sender.UbiAppId, notification.SourceApplicationId);
        Assert.False(connection.Notifications.TryRead(out _));
    }

    [Fact]
    public async Task GroupRelayStopsWorkingAfterMemberLeaves()
    {
        Assert.Equal(SocialRelayResult.Sent, await service.RelayAsync(sender, SocialNotificationService.GroupDancerCard,
            JdNextConstants.GameSpaceId, JsonValue.Create(sender.PlayerId.ToString()), [member]));
        var party = parties.GetByProfileId(sender.PlayerId)!;
        parties.Leave(party.PartyId, member, member);
        Assert.Equal(SocialRelayResult.Forbidden, await service.RelayAsync(sender, SocialNotificationService.GroupDancerCard,
            JdNextConstants.GameSpaceId, JsonValue.Create(sender.PlayerId.ToString()), [member]));
    }
}
