using JustDanceServer.Services;

using System.Text.Json.Nodes;

namespace JustDanceServer.Tests.Services;

public sealed class SocialPartyTests
{
    private readonly UbiServicesNotificationHub hub = new();
    private readonly SocialTestClock clock = new();

    [Fact]
    public void InvitationAcceptanceMovesOnlyInviteeAndBroadcastsBothEvents()
    {
        PartyService parties = new(hub, clock);
        Guid owner = Guid.NewGuid(), member = Guid.NewGuid();
        PartySnapshot target = parties.Create(owner), solo = parties.Create(member);
        using var ownerSocket = hub.Subscribe(owner, [], []);
        using var memberSocket = hub.Subscribe(member, [], []);

        Assert.True(parties.Invite(target.PartyId, owner, member));
        Assert.Equal(target.PartyId, Assert.Single(parties.GetInvitations(member)).PartyId);
        Assert.Equal(PartyMutationResult.Success, parties.AcceptInvitation(target.PartyId, member));
        Assert.Null(parties.Get(solo.PartyId));
        Assert.Equal(2, parties.Get(target.PartyId)!.Members.Count);
        Assert.Empty(parties.GetInvitations(member));

        var events = Drain(ownerSocket);
        Assert.Equal(["PARTY_INVITATION_SENT", "PARTY_INVITATION_ACCEPTED", "PARTY_MEMBER_ADDED"], events.Select(e => e.NotificationType));
        Assert.Equal(member, events[2].Content["content"]!["profileId"]!.GetValue<Guid>());
        Assert.Equal(target.PartyId, events[2].Content["content"]!["partyId"]!.GetValue<Guid>());
        Assert.Equal(PartyMutationResult.Success, parties.AcceptInvitation(target.PartyId, member));
        Assert.Empty(Drain(ownerSocket)); // Retried acceptance is idempotent.
    }

    [Fact]
    public void InvalidAcceptanceDoesNotDestroyCurrentGroupAndExpiredInvitesDoNotJoin()
    {
        PartyService parties = new(hub, clock);
        Guid owner = Guid.NewGuid(), member = Guid.NewGuid();
        PartySnapshot target = parties.Create(owner), solo = parties.Create(member);
        Assert.Equal(PartyMutationResult.Forbidden, parties.AcceptInvitation(target.PartyId, member));
        Assert.Equal(solo.PartyId, parties.GetByProfileId(member)!.PartyId);
        Assert.True(parties.Invite(target.PartyId, owner, member));
        clock.Advance(TimeSpan.FromMinutes(29));
        parties.ExtendExpiry(target.PartyId, owner, TimeSpan.FromMinutes(30), out _);
        parties.ExtendExpiry(solo.PartyId, member, TimeSpan.FromMinutes(30), out _);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(PartyMutationResult.Forbidden, parties.AcceptInvitation(target.PartyId, member));
        Assert.Equal(solo.PartyId, parties.GetByProfileId(member)!.PartyId);
    }

    [Fact]
    public void LeaderTransferChecksRevisionAndRevokesOldAccessTokens()
    {
        PartyService parties = new(hub, clock);
        Guid owner = Guid.NewGuid(), member = Guid.NewGuid();
        var party = parties.Create(owner);
        parties.Invite(party.PartyId, owner, member);
        parties.AcceptInvitation(party.PartyId, member);
        string token = parties.IssueAccessToken(party.PartyId, owner, null)!.Value;
        string revision = parties.Get(party.PartyId)!.Revision.ToString();
        Assert.Equal(PartyMutationResult.Conflict, parties.Update(party.PartyId, owner, member, "0", null));
        Assert.Equal(PartyMutationResult.Forbidden, parties.Update(party.PartyId, member, member, revision, null));
        Assert.Equal(PartyMutationResult.Success, parties.Update(party.PartyId, owner, member, revision, null));
        Assert.False(parties.Join(party.PartyId, Guid.NewGuid(), token));
        Assert.False(parties.Delete(party.PartyId, owner));
        Assert.True(parties.Delete(party.PartyId, member));
    }

    [Fact]
    public void MetadataIsSelfOwnedRevisionCheckedAndDetachedFromSnapshots()
    {
        PartyService parties = new(hub, clock);
        Guid owner = Guid.NewGuid();
        var party = parties.Create(owner);
        JsonObject metadata = new() { ["state"] = "menu", ["nested"] = new JsonObject { ["ready"] = true } };
        Assert.Equal(PartyMutationResult.Forbidden, parties.UpdateMember(party.PartyId, Guid.NewGuid(), owner, 1, metadata));
        Assert.Equal(PartyMutationResult.Success, parties.UpdateMember(party.PartyId, owner, owner, 1, metadata));
        Assert.Equal(PartyMutationResult.Conflict, parties.UpdateMember(party.PartyId, owner, owner, 1, metadata));
        metadata["state"] = "spoof";
        var snapshot = parties.Get(party.PartyId)!;
        Assert.Equal("menu", snapshot.Members[0].Obj["state"]!.GetValue<string>());
        snapshot.Members[0].Obj["nested"]!["ready"] = false;
        Assert.True(parties.Get(party.PartyId)!.Members[0].Obj["nested"]!["ready"]!.GetValue<bool>());
    }

    [Fact]
    public void MemberCanInviteButCannotKickAndCapacityIncludesPendingInvitations()
    {
        PartyService parties = new(hub, clock);
        Guid owner = Guid.NewGuid(), member = Guid.NewGuid();
        var party = parties.Create(owner);
        parties.Invite(party.PartyId, owner, member);
        parties.AcceptInvitation(party.PartyId, member);
        Assert.False(parties.Leave(party.PartyId, owner, member));
        for (int i = 2; i < PartyService.MaximumMembers; i++)
            Assert.True(parties.Invite(party.PartyId, member, Guid.NewGuid()));
        Assert.False(parties.Invite(party.PartyId, owner, Guid.NewGuid()));
        Assert.True(parties.Leave(party.PartyId, member, owner));
        Assert.Empty(parties.Get(party.PartyId)!.Invitations);
    }

    [Fact]
    public void WrongRecipientCannotConsumeAnAccessToken()
    {
        PartyService parties = new(hub, clock);
        Guid owner = Guid.NewGuid(), member = Guid.NewGuid();
        var party = parties.Create(owner);
        var token = parties.IssueAccessToken(party.PartyId, owner, member)!;
        Assert.False(parties.Join(party.PartyId, Guid.NewGuid(), token.Value));
        Assert.True(parties.Join(party.PartyId, member, token.Value));
    }

    internal static List<UbiServicesNotification> Drain(UbiServicesNotificationSubscription subscription)
    {
        List<UbiServicesNotification> result = [];
        while (subscription.Notifications.TryRead(out var notification))
            result.Add(notification);
        return result;
    }
}

internal sealed class SocialTestClock : TimeProvider
{
    private DateTimeOffset now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan duration) => now += duration;
}
