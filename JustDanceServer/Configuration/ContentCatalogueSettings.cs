namespace JustDanceServer.Configuration;

public sealed class ContentCatalogueSettings
{
    // Exact build IDs, not edition prefixes: Addressables catalogues and bundles are
    // build-specific. Empty means no remote catalogue update has been installed.
    public Dictionary<string, ContentCatalogueLocation> Builds { get; set; } = [];

    public bool IsValid() => Builds.All(entry => !string.IsNullOrWhiteSpace(entry.Key)
        && entry.Value is not null && ValidUrl(entry.Value.CatalogFolderPath) && ValidUrl(entry.Value.BundlesPath));

    private static bool ValidUrl(string value)
        => Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            && uri.Scheme is "http" or "https"
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);
}

public sealed record ContentCatalogueLocation(string CatalogFolderPath, string BundlesPath);
