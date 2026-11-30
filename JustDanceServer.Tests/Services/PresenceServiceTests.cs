using JustDanceServer.Configuration;
using JustDanceServer.Services;

using System.Text.Json.Nodes;

namespace JustDanceServer.Tests.Services;

public sealed class PresenceServiceTests
{
    private readonly SocialTestClock clock = new();
    private readonly PartyService parties;
    private readonly PresenceService presence;
    private readonly Session session = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = JdNextConstants.SwitchApplicationId };

    public PresenceServiceTests()
    {
        parties = new(new UbiServicesNotificationHub(), clock);
        presence = new(parties, clock);
    }

    [Fact]
    public void OnlyLiveConnectionsCountAndLastSocketGetsReconnectGrace()
    {
        var party = parties.Create(session.PlayerId);
        parties.SetAutoRemove(party.PartyId, session.PlayerId, true);
        Assert.Equal("offline", presence.GetStatus(session.PlayerId).OnlineStatus);
        using var first = presence.Connect(session, Guid.NewGuid(), "https://next.test/one", []);
        using var second = presence.Connect(session, Guid.NewGuid(), "https://next.test/two", []);
        Assert.Equal(2, presence.GetStatus(session.PlayerId).Connections.Count);
        first.Dispose();
        Assert.Equal("online", presence.GetStatus(session.PlayerId).OnlineStatus);
        second.Dispose();
        Assert.Equal("offline", presence.GetStatus(session.PlayerId).OnlineStatus);
        presence.SweepDisconnected();
        Assert.NotNull(parties.Get(party.PartyId));

        clock.Advance(PresenceService.ReconnectGrace + TimeSpan.FromSeconds(1));
        presence.SweepDisconnected();
        Assert.Null(parties.Get(party.PartyId));
    }

    [Fact]
    public void AnotherGamesSocketDoesNotKeepAJdNextGroupMemberOnline()
    {
        var party = parties.Create(session.PlayerId);
        parties.SetAutoRemove(party.PartyId, session.PlayerId, true);
        using var next = presence.Connect(session, Guid.NewGuid(), "https://next.test/next", []);
        using var otherGame = presence.Connect(session with { UbiAppId = Guid.NewGuid() }, Guid.NewGuid(), "https://next.test/other", []);
        next.Dispose();
        clock.Advance(PresenceService.ReconnectGrace + TimeSpan.FromSeconds(1));
        presence.SweepDisconnected();
        Assert.Null(parties.Get(party.PartyId));
        Assert.Equal("online", presence.GetStatus(session.PlayerId).OnlineStatus);
        Assert.Single(presence.GetStatus(session.PlayerId).Connections);
    }

    [Fact]
    public void ReconnectingCancelsPendingGroupRemoval()
    {
        var party = parties.Create(session.PlayerId);
        parties.SetAutoRemove(party.PartyId, session.PlayerId, true);
        presence.Connect(session, Guid.NewGuid(), "https://next.test/one", []).Dispose();
        clock.Advance(TimeSpan.FromSeconds(10));
        using var restored = presence.Connect(session, Guid.NewGuid(), "https://next.test/two", []);
        clock.Advance(TimeSpan.FromSeconds(10));
        presence.SweepDisconnected();
        Assert.NotNull(parties.Get(party.PartyId));
    }

    [Fact]
    public void RevocationAffectsOnlyItsSessionAndCancelsItsSocket()
    {
        using var first = presence.Connect(session, Guid.NewGuid(), "https://next.test/one", []);
        using var second = presence.Connect(session with { SessionId = Guid.NewGuid() }, Guid.NewGuid(), "https://next.test/two", []);
        presence.RemoveSession(session.SessionId);
        Assert.True(first.Revoked.IsCancellationRequested);
        Assert.False(second.Revoked.IsCancellationRequested);
        Assert.Single(presence.GetStatus(session.PlayerId).Connections);
    }

    [Fact]
    public void MetadataIsOwnerOnlyClonedAndSubscriptionsCanChange()
    {
        Guid id = Guid.NewGuid();
        using var live = presence.Connect(session, id, "https://next.test/one", ["old"]);
        JsonObject metadata = new() { ["status"] = "dancing" };
        Assert.False(presence.UpdateMetadata(Guid.NewGuid(), id, metadata));
        Assert.True(presence.UpdateMetadata(session.PlayerId, id, metadata));
        metadata["status"] = "tampered";
        presence.UpdateMessageTypes(session.PlayerId, id, ["new"]);
        var connection = Assert.Single(presence.GetConnections(new HashSet<Guid> { session.PlayerId }, session.PlayerId));
        Assert.Equal("dancing", connection.Obj["status"]!.GetValue<string>());
        Assert.Equal(["new"], connection.MessageTypes);
        connection.Obj["status"] = "another tamper";
        Assert.Equal("dancing", Assert.Single(presence.GetConnections(new HashSet<Guid> { session.PlayerId }, session.PlayerId)).Obj["status"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("away")]
    [InlineData("dnd")]
    [InlineData("offline")]
    public void ManualStatusRespectsConnectivityAndOfflinePrivacy(string status)
    {
        using var live = presence.Connect(session, Guid.NewGuid(), "https://next.test/one", []);
        Assert.True(presence.SetManualStatus(session.PlayerId, status));
        Assert.Equal(status, presence.GetStatus(session.PlayerId).OnlineStatus);
        Assert.True(presence.GetStatus(session.PlayerId).ManuallySet);
        if (status == "offline")
        {
            Assert.Empty(presence.GetStatus(session.PlayerId).Connections);
            Assert.Empty(presence.GetConnections(new HashSet<Guid> { session.PlayerId }, Guid.NewGuid()));
        }
        presence.SetManualStatus(session.PlayerId, null);
        Assert.Equal("online", presence.GetStatus(session.PlayerId).OnlineStatus);
        live.Dispose();
        presence.SetManualStatus(session.PlayerId, "away");
        Assert.Equal("offline", presence.GetStatus(session.PlayerId).OnlineStatus);
    }
}
