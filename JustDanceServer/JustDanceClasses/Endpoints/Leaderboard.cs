using System.Collections.Immutable;

namespace JustDanceServer.JustDanceClasses.Endpoints;

public record Leaderboard
{
    public ImmutableArray<ScoreDetails> Scores { get; init; } = [];
    public long Count { get; init; }
}

public record ScoreDetails
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Platform { get; init; }
    public Guid ProfileId { get; init; }
    public int Score { get; init; }
    public long Position { get; init; }
}
