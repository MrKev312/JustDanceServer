using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustDanceServer.Tests.Services;

// The raw SQLite score upserts must store UpdatedAt exactly as EF Core does:
// the leaderboard index orders by it as text, and EF must read it back as UTC.
public sealed class ScoreTimestampFormatTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 18, 45, 12, 345, TimeSpan.Zero);

    [Fact]
    public async Task RawMapAndPlaylistUpsertsStoreTheSameTextAsEf()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        await using UserDataContext db = new(new DbContextOptionsBuilder<UserDataContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        Guid playerId = Guid.NewGuid();
        Guid efPlayerId = Guid.NewGuid();
        db.Profiles.AddRange(
            new Profile { Id = playerId, Dancercard = new DancerCard { Id = playerId, Name = "Raw" } },
            new Profile { Id = efPlayerId, Dancercard = new DancerCard { Id = efPlayerId, Name = "Ef" } });
        db.MapScores.Add(new MapStats { ProfileId = efPlayerId, MapName = "SyntheticSong", HighScore = 1, UpdatedAt = Now.UtcDateTime });
        await db.SaveChangesAsync();

        FixedClock clock = new(Now);
        ScoreService scores = new(db, NullLogger<ScoreService>.Instance, clock);
        Guid playlistId = Guid.NewGuid();
        Assert.True((await scores.RecordMapPlayAsync(new(), 9000, playerId, "SyntheticSong", "NX")).IsNewHighScore);
        Assert.True((await scores.UpdatePlaylistHighScoreAsync(new() { Platform = "NX" }, 9000, playerId, playlistId)).IsNewHighScore);

        string efText = await ReadTextAsync(connection, "MapScores", efPlayerId);
        Assert.Equal(efText, await ReadTextAsync(connection, "MapScores", playerId));
        Assert.Equal(efText, await ReadTextAsync(connection, "PlaylistScores", playerId));

        db.ChangeTracker.Clear();
        DateTime stored = (await db.MapScores.SingleAsync(score => score.ProfileId == playerId)).UpdatedAt;
        Assert.Equal(Now.UtcDateTime, DateTime.SpecifyKind(stored, DateTimeKind.Utc));
        Assert.NotEqual(DateTimeKind.Local, stored.Kind);

        // A later, lower score keeps the original timestamp and is not a new high score.
        clock.Now = Now.AddMinutes(5);
        Assert.False((await scores.RecordMapPlayAsync(new(), 100, playerId, "SyntheticSong", "NX")).IsNewHighScore);
        Assert.Equal(efText, await ReadTextAsync(connection, "MapScores", playerId));
    }

    [Fact]
    public async Task MigrationRewritesLegacyIsoTimestampsToEfFormat()
    {
        await using SqliteConnection connection = new("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        MapIdentityMigrationFunctions.Register(connection, new Dictionary<Guid, string>());
        await using UserDataContext db = new(new DbContextOptionsBuilder<UserDataContext>().UseSqlite(connection).Options);
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261019120000_PlayerBlocks");

        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), playlistId = Guid.NewGuid();
        db.Profiles.AddRange(
            new Profile { Id = first, Dancercard = new DancerCard { Id = first, Name = "First" } },
            new Profile { Id = second, Dancercard = new DancerCard { Id = second, Name = "Second" } });
        await db.SaveChangesAsync();
        await ExecuteAsync(connection, $$"""
            INSERT INTO "MapScores" ("MapName", "ProfileId", "HighScore", "PlayCount", "Platform", "UpdatedAt",
                "IsCoopHighScore", "HighScorePerformance")
            VALUES ('SyntheticSong', '{{first.ToString().ToUpperInvariant()}}', 1, 1, 'NX', '2026-08-13T13:12:32.2326785Z', 0, '{}'),
                   ('SyntheticSong', '{{second.ToString().ToUpperInvariant()}}', 1, 1, 'NX', '2026-08-13T13:12:32.0000000Z', 0, '{}');
            INSERT INTO "PlaylistScores" ("PlaylistId", "ProfileId", "HighScore", "PlayCount", "Platform", "UpdatedAt", "HighScorePerMap")
            VALUES ('{{playlistId.ToString().ToUpperInvariant()}}', '{{first.ToString().ToUpperInvariant()}}', 1, 1, 'NX', '2026-08-13T13:12:32.1200000Z', '{}');
            """);

        await migrator.MigrateAsync();

        Assert.Equal("2026-08-13 13:12:32.2326785", await ReadTextAsync(connection, "MapScores", first));
        Assert.Equal("2026-08-13 13:12:32", await ReadTextAsync(connection, "MapScores", second));
        Assert.Equal("2026-08-13 13:12:32.12", await ReadTextAsync(connection, "PlaylistScores", first));
        db.ChangeTracker.Clear();
        DateTime stored = (await db.MapScores.SingleAsync(score => score.ProfileId == first)).UpdatedAt;
        Assert.Equal(new DateTime(2026, 8, 13, 13, 12, 32, DateTimeKind.Utc).AddTicks(2326785),
            DateTime.SpecifyKind(stored, DateTimeKind.Utc));
        Assert.NotEqual(DateTimeKind.Local, stored.Kind);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadTextAsync(SqliteConnection connection, string table, Guid profileId)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""SELECT "UpdatedAt" FROM "{table}" WHERE "ProfileId" = $id""";
        command.Parameters.AddWithValue("$id", profileId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
