using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustDanceServer.Tests.Services;

public sealed class BlockServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Pooling=False");
    private UserDataContext db = null!;
    private readonly UbiServicesNotificationHub hub = new();
    private PartyService parties = null!;
    private BlockService blocks = null!;
    private FriendService friends = null!;
    private readonly Guid first = Guid.NewGuid();
    private readonly Guid second = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        db = new(new DbContextOptionsBuilder<UserDataContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Profiles.AddRange(NewProfile(first), NewProfile(second));
        await db.SaveChangesAsync();
        parties = new(hub, TimeProvider.System);
        blocks = new(db, parties, hub, TimeProvider.System);
        friends = new(db, hub, TimeProvider.System);
    }

    [Fact]
    public async Task BlockingIsPersistentIdempotentAndPreventsInvitesInBothDirections()
    {
        Assert.True(await friends.SendInviteAsync(first, second));
        Assert.True(await friends.AcceptInviteAsync(second, first));
        Assert.True(await blocks.SetAsync(first, second, true));
        Assert.True(await blocks.SetAsync(first, second, true));
        Assert.Empty(await friends.GetRelationshipsAsync(first));
        Assert.False(await friends.SendInviteAsync(first, second));
        Assert.False(await friends.SendInviteAsync(second, first));
        Assert.False(await friends.AcceptInviteAsync(second, first));

        await using var fresh = new UserDataContext(new DbContextOptionsBuilder<UserDataContext>().UseSqlite(connection).Options);
        var persisted = await fresh.PlayerBlocks.SingleAsync();
        Assert.Equal(first, persisted.ProfileId);
        Assert.Equal(second, persisted.BlockedProfileId);
        Assert.Equal([second], await blocks.GetExcludedAsync(first));
        Assert.Equal([first], await blocks.GetExcludedAsync(second));
        Assert.Empty(await blocks.GetAsync(second));

        Assert.True(await blocks.SetAsync(first, second, false));
        Assert.Empty(await friends.GetRelationshipsAsync(first));
        Assert.True(await friends.SendInviteAsync(second, first));
    }

    [Fact]
    public async Task BlockingSeparatesMembersAndHidesPresenceAndCardRelays()
    {
        await friends.SendInviteAsync(first, second);
        await friends.AcceptInviteAsync(second, first);
        var party = parties.Create(first);
        var token = parties.IssueAccessToken(party.PartyId, first, second)!;
        Assert.True(parties.Join(party.PartyId, second, token.Value));
        Assert.True(await blocks.SetAsync(first, second, true));
        Assert.Null(parties.GetByProfileId(first));
        Assert.False(await blocks.CanJoinAsync(first, parties.GetByProfileId(second)!));

        var social = new SocialNotificationService(friends, parties, hub, TimeProvider.System,
            NullLogger<SocialNotificationService>.Instance, blocks);
        Assert.DoesNotContain(second, await social.GetVisibleProfilesAsync(first));
        Assert.DoesNotContain(first, await social.GetVisibleProfilesAsync(second));
        Assert.Equal(SocialRelayResult.Forbidden, await social.RelayAsync(new()
            { PlayerId = first, SessionId = Guid.NewGuid(), UbiAppId = Guid.NewGuid() },
            SocialNotificationService.FriendDancerCard, JustDanceServer.Configuration.JdNextConstants.GameSpaceId,
            System.Text.Json.Nodes.JsonValue.Create(first.ToString()), [second]));
    }

    [Fact]
    public async Task InvalidTargetsCannotCreateStateAndDeletingProfilesCascades()
    {
        Assert.False(await blocks.SetAsync(first, first, true));
        Assert.False(await blocks.SetAsync(first, Guid.NewGuid(), true));
        Assert.Empty(await db.PlayerBlocks.ToListAsync());
        await blocks.SetAsync(first, second, true);
        db.Profiles.Remove(await db.Profiles.SingleAsync(profile => profile.Id == second));
        await db.SaveChangesAsync();
        Assert.Empty(await db.PlayerBlocks.ToListAsync());
    }

    [Fact]
    public void MigrationSnapshotMatchesCurrentModel()
        => Assert.False(db.Database.HasPendingModelChanges());

    private static Profile NewProfile(Guid id) => new()
    {
        Id = id,
        Dancercard = new() { Id = Guid.NewGuid(), Name = id.ToString() }
    };

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }
}
