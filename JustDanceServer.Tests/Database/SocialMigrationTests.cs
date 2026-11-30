using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace JustDanceServer.Tests.Database;

public sealed class SocialMigrationTests
{
    private const string BeforeSocial = "20261011125628_SavedDancerCards";

    [Fact]
    public async Task UpgradeAddsSocialTablesAndDowngradePreservesProfiles()
    {
        await using SqliteConnection connection = new("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        MapIdentityMigrationFunctions.Register(connection, new Dictionary<Guid, string>());
        await using UserDataContext db = new(new DbContextOptionsBuilder<UserDataContext>().UseSqlite(connection).Options);
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeSocial);

        Profile first = new() { Id = Guid.NewGuid(), Ticket = "synthetic-first" };
        Profile second = new() { Id = Guid.NewGuid(), Ticket = "synthetic-second" };
        db.Profiles.AddRange(first, second);
        await db.SaveChangesAsync();

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        db.PlayerBlocks.Add(new() { ProfileId = first.Id, BlockedProfileId = second.Id, CreatedAt = DateTime.UtcNow });
        db.PlayerSocialPreferences.Add(new() { ProfileId = first.Id, CrossPlayEnabled = false });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(second.Id, (await db.PlayerBlocks.SingleAsync()).BlockedProfileId);
        Assert.False((await db.PlayerSocialPreferences.SingleAsync()).CrossPlayEnabled);

        // Deleting a profile cascades to both block directions and its preferences.
        db.Profiles.Remove(await db.Profiles.SingleAsync(profile => profile.Id == second.Id));
        await db.SaveChangesAsync();
        Assert.Empty(await db.PlayerBlocks.ToListAsync());

        await migrator.MigrateAsync(BeforeSocial);
        db.ChangeTracker.Clear();
        Assert.Equal("synthetic-first", (await db.Profiles.SingleAsync()).Ticket);
        Assert.Equal(BeforeSocial, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }
}
