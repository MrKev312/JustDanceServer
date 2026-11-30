namespace JustDanceServer.Services;

public sealed record LeaderboardQuery(
    int Limit = 10,
    int Offset = 0,
    Guid? Around = null,
    IReadOnlyCollection<Guid>? Users = null,
    string? Platform = null)
{
    public static string? RequestedPlatform(HttpRequest request)
    {
        // NX2023's around-player URL contains this typo. Accept both spellings.
        string? value = request.Query["platform"].FirstOrDefault()
            ?? request.Query["plaform"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return NormalizePlatform(value)
            ?? throw new BadHttpRequestException("Unsupported leaderboard platform.");
    }

    public static string? NormalizePlatform(string value) => value.Trim().ToLowerInvariant() switch
    {
        "nx" or "switch" or "nintendo" => "NX",
        "ps5" or "psn" or "prospero" or "playstation" => "PS5",
        "xboxscarlett" or "xbox-series" or "xbl" or "xbox" or "xboxlive" => "XboxScarlett",
        "pc" or "uplay" or "uplaycn" or "win" or "windows" or "ubisoft" => "PC",
        "google" or "stadia" => "Stadia",
        _ => null
    };

    public static string? WirePlatform(string value) => NormalizePlatform(value) switch
    {
        "NX" => "switch",
        "PS5" => "psn",
        "XboxScarlett" => "xbl",
        "PC" => "uplay",
        "Stadia" => "google",
        _ => null
    };
}

public sealed record GhostOpponentRequest(List<Guid>? FriendsId = null, List<Guid>? BlockedProfilesId = null);
