using JustDanceServer.JustDanceClasses.Database.Profile;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Http;

namespace JustDanceServer.Tests.Services;

public sealed class NextLeaderboardTests
{
    [Fact]
    public async Task AllLeaderboardQueriesFilterBeforeRankingAndReturnWirePlatforms()
    {
        await using DiscoveryTestContext test = new();
        await test.InitializeAsync();
        Guid third = Guid.NewGuid();
        Guid playlist = Guid.NewGuid();
        test.Db.Profiles.Add(new() { Id = third, Dancercard = new() { Name = "Third" } });
        foreach (var (id, platform, score) in new[] { (test.Player, "nx", 9000), (test.OtherPlayer, "ps5", 13000), (third, "SWITCH", 11000) })
        {
            test.Db.MapScores.Add(new() { ProfileId = id, MapName = "Alpha", Platform = platform, HighScore = score });
            test.Db.PlaylistScores.Add(new() { ProfileId = id, PlaylistId = playlist, Platform = platform, HighScore = score });
        }
        await test.Db.SaveChangesAsync();
        LeaderboardService service = new(test.Db);

        var top = await service.QueryMapAsync("Alpha", new(Platform: "Nintendo"));
        Assert.Equal(2, top.Count);
        Assert.Equal([third, test.Player], top.Scores.Select(score => score.ProfileId));
        Assert.All(top.Scores, score => Assert.Equal("switch", score.Platform));
        Assert.Equal([1L, 2L], top.Scores.Select(score => score.Position));
        var around = await service.QueryMapAsync("Alpha", new(Around: test.Player, Platform: "switch"));
        Assert.Equal(top.Count, around.Count);
        Assert.Equal(top.Scores.ToArray(), around.Scores.ToArray());
        Assert.Equal(test.Player, Assert.Single((await service.QueryMapAsync("Alpha",
            new(Users: [test.Player, test.OtherPlayer], Platform: "NX"))).Scores).ProfileId);
        Assert.Equal(3, (await service.QueryMapAsync("Alpha", new())).Count);

        var playlistTop = await service.QueryPlaylistAsync(playlist, new(Platform: "NX"));
        Assert.Equal(top.Scores.ToArray(), playlistTop.Scores.ToArray());
        Assert.Equal(top.Scores.ToArray(), (await service.QueryPlaylistAsync(playlist, new(Around: test.Player, Platform: "NX"))).Scores.ToArray());
        Assert.Equal(test.Player, Assert.Single((await service.QueryPlaylistAsync(playlist,
            new(Users: [test.Player, test.OtherPlayer], Platform: "NX"))).Scores).ProfileId);
        Assert.Equal(test.Player, Assert.Single((await service.QueryMapAsync("Alpha", new(Limit: 1, Offset: 1, Platform: "NX"))).Scores).ProfileId);
    }

    [Fact]
    public async Task GhostSelectionPrefersFriendsButNeverSelectsEitherDirectionOfBlockOrSelf()
    {
        await using DiscoveryTestContext test = new();
        await test.InitializeAsync();
        Guid stranger = Guid.NewGuid();
        test.Db.Profiles.Add(new() { Id = stranger, Dancercard = new() { Name = "Stranger" } });
        foreach (Guid id in new[] { test.Player, test.OtherPlayer, stranger })
            test.Db.MapScores.Add(new() { ProfileId = id, MapName = "Alpha", Platform = "switch", HighScore = 10000 });
        await test.Db.SaveChangesAsync();
        LeaderboardService service = new(test.Db);

        Assert.Equal(test.OtherPlayer, Assert.Single((await service.GetChallengeOpponentAsync("Alpha", test.Player,
            new([test.OtherPlayer]), "NX")).Scores).ProfileId);
        Assert.Equal(stranger, Assert.Single((await service.GetChallengeOpponentAsync("Alpha", test.Player,
            new([test.OtherPlayer], [test.OtherPlayer]), "NX")).Scores).ProfileId);

        // The blocked player's request need not report a block made by somebody else.
        test.Db.PlayerBlocks.Add(new() { ProfileId = test.OtherPlayer, BlockedProfileId = test.Player });
        await test.Db.SaveChangesAsync();
        Assert.Equal(stranger, Assert.Single((await service.GetChallengeOpponentAsync("Alpha", test.Player,
            new([test.OtherPlayer]), "NX")).Scores).ProfileId);
        Assert.Empty((await service.GetChallengeOpponentAsync("Alpha", test.Player, new(BlockedProfilesId: [stranger]), "NX")).Scores);
        Assert.Empty((await service.GetChallengeOpponentAsync("Alpha", test.Player, new(), "PS5")).Scores);
        Assert.Empty((await service.GetChallengeOpponentAsync("Absent", test.Player, new(), null)).Scores);
    }

    [Theory]
    [InlineData("?platform=switch", "NX")]
    [InlineData("?plaform=Nintendo", "NX")]
    [InlineData("?platform=psn&plaform=switch", "PS5")]
    [InlineData("?platform=XBoxLive", "XboxScarlett")]
    [InlineData("?platform=google", "Stadia")]
    [InlineData("", null)]
    public void BothNxQuerySpellingsAreSupported(string query, string? expected)
    {
        DefaultHttpContext context = new();
        context.Request.QueryString = new(query);
        Assert.Equal(expected, LeaderboardQuery.RequestedPlatform(context.Request));
    }

    [Fact]
    public void InvalidPlatformIsNotSilentlyTreatedAsGlobal()
    {
        DefaultHttpContext context = new();
        context.Request.QueryString = new("?platform=madeup");
        Assert.Throws<BadHttpRequestException>(() => LeaderboardQuery.RequestedPlatform(context.Request));
    }
}
