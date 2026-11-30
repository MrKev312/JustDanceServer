using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.EntityFrameworkCore;

using System.Text.Json;

namespace JustDanceServer.Tests.Services;

public sealed class FriendServiceTests
{
    [Fact]
    public async Task InvitationAcceptanceAndRemovalAreSharedByBothPlayers()
    {
        await using UserDataContext context = CreateContext();
        Profile jduPlayer = CreateProfile("JDU Player");
        Profile jdPlusPlayer = CreateProfile("JD+ Player");
        context.Profiles.AddRange(jduPlayer, jdPlusPlayer);
        await context.SaveChangesAsync();

        FriendService service = new(context, new UbiServicesNotificationHub(), TimeProvider.System);
        Assert.True(await service.SendInviteAsync(jduPlayer.Id, jdPlusPlayer.Id));

        FriendRelationship sent = Assert.Single(
            await service.GetRelationshipsAsync(jduPlayer.Id));
        FriendRelationship received = Assert.Single(
            await service.GetRelationshipsAsync(jdPlusPlayer.Id));
        Assert.Equal("PendingSentInvite", sent.State);
        Assert.Equal("PendingReceivedInvite", received.State);

        Assert.True(await service.AcceptInviteAsync(jdPlusPlayer.Id, jduPlayer.Id));
        Assert.Equal("Friends", Assert.Single(
            await service.GetRelationshipsAsync(jduPlayer.Id)).State);
        Assert.Equal("Friends", Assert.Single(
            await service.GetRelationshipsAsync(jdPlusPlayer.Id)).State);

        Assert.True(await service.RemoveRelationshipAsync(jduPlayer.Id, jdPlusPlayer.Id));
        Assert.Empty(await service.GetRelationshipsAsync(jduPlayer.Id));
        Assert.Empty(await service.GetRelationshipsAsync(jdPlusPlayer.Id));
    }

    [Fact]
    public async Task CrossingInvitationsBecomeFriends()
    {
        await using UserDataContext context = CreateContext();
        Profile first = CreateProfile("First");
        Profile second = CreateProfile("Second");
        context.Profiles.AddRange(first, second);
        await context.SaveChangesAsync();

        FriendService service = new(context, new UbiServicesNotificationHub(), TimeProvider.System);
        Assert.True(await service.SendInviteAsync(first.Id, second.Id));
        Assert.True(await service.SendInviteAsync(second.Id, first.Id));

        Assert.Equal("Friends", Assert.Single(
            await service.GetRelationshipsAsync(first.Id)).State);
    }

    [Fact]
    public async Task RelationshipNotificationsContainTheOtherProfileAndRecipientSpecificState()
    {
        await using UserDataContext context = CreateContext();
        Profile sender = CreateProfile("Sender");
        Profile recipient = CreateProfile("Recipient");
        context.Profiles.AddRange(sender, recipient);
        await context.SaveChangesAsync();

        UbiServicesNotificationHub hub = new();
        using var sent = hub.Subscribe(sender.Id, ["FRIENDS_RELATIONSHIP_UPDATE"], []);
        using var received = hub.Subscribe(recipient.Id, ["FRIENDS_RELATIONSHIP_UPDATE"], []);
        using var unrelated = hub.Subscribe(Guid.NewGuid(), [], []);
        FriendService service = new(context, hub, TimeProvider.System);

        Assert.True(await service.SendInviteAsync(sender.Id, recipient.Id));
        AssertNotification(sent, recipient.Id, "PendingSentInvite");
        AssertNotification(received, sender.Id, "PendingReceivedInvite");

        Assert.True(await service.SendInviteAsync(sender.Id, recipient.Id));
        Assert.False(sent.Notifications.TryRead(out _));
        Assert.False(received.Notifications.TryRead(out _));

        Assert.True(await service.AcceptInviteAsync(recipient.Id, sender.Id));
        AssertNotification(sent, recipient.Id, "Friends");
        AssertNotification(received, sender.Id, "Friends");

        Assert.True(await service.RemoveRelationshipAsync(sender.Id, recipient.Id));
        AssertNotification(sent, recipient.Id, "NoRelationship");
        AssertNotification(received, sender.Id, "NoRelationship");
        Assert.False(unrelated.Notifications.TryRead(out _));
    }

    private static void AssertNotification(UbiServicesNotificationSubscription subscription, Guid otherProfileId, string state)
    {
        Assert.True(subscription.Notifications.TryRead(out UbiServicesNotification? notification));
        Assert.Equal("FRIENDS_RELATIONSHIP_UPDATE", notification.NotificationType);

        // Exercise the wire JSON: the native SDK requires all three content fields.
        JsonElement content = JsonSerializer.SerializeToElement(notification.Content, JsonSerializerOptions.Web);
        Assert.Equal(otherProfileId, content.GetProperty("fromProfileId").GetGuid());
        Assert.Equal(state, content.GetProperty("state").GetString());
        Assert.Equal(notification.DatePosted, content.GetProperty("lastModified").GetDateTime());
    }

    private static UserDataContext CreateContext()
    {
        DbContextOptions<UserDataContext> options = new DbContextOptionsBuilder<UserDataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new UserDataContext(options);
    }

    private static Profile CreateProfile(string name)
    {
        Guid id = Guid.NewGuid();
        return new Profile
        {
            Id = id,
            Dancercard = new DancerCard { Id = id, Name = name }
        };
    }
}
