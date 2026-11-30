using JustDanceServer.Configuration;
using JustDanceServer.Utilities;

using Microsoft.Extensions.Options;

using System.Text.Json;

namespace JustDanceServer.Services;

public interface ITagService : ILoadService
{
    TagDatabase TagDatabase { get; }
    Tag? GetTag(string text);
    Tag? GetTag(Guid tagGuid);
    Tag GetAddTag(string text, string category);
    List<Filter> GetFilters();
}

public class TagService(ILocalizedStringService localizedStringService,
    IServiceProvider serviceProvider,
    ILogger<TagService> logger,
    IFileSystem fileSystem) : ITagService, ILoadService
{
    private readonly Lock tagLock = new();

    // Writes happen only while hosted data loads, before requests are served.
    public TagDatabase TagDatabase { get; private set; } = new();

    public async Task LoadData()
    {
        IOptions<PathSettings> pathSettings = serviceProvider.GetRequiredService<IOptions<PathSettings>>();
        JsonSettingsService jsonSettingsService = serviceProvider.GetRequiredService<JsonSettingsService>();

        // Load the tags
        string tagsPath = Path.Combine(pathSettings.Value.JsonsPath, "tagdb.json");
        if (!fileSystem.FileExists(tagsPath))
        {
            logger.LogInformation("Tag database not found, creating a new one");
            return;
        }

        using Stream fileStream = fileSystem.OpenRead(tagsPath);
        TagDatabase? db = await JsonSerializer.DeserializeAsync<TagDatabase>(fileStream, jsonSettingsService.PrettyPascalFormat);

        if (db == null)
        {
            logger.LogWarning("Tag database could not be loaded");
            return;
        }

        foreach (KeyValuePair<Guid, Tag> kv in db.Tags.ToList())
        {
            Guid key = kv.Key;

            db.Tags[key] = kv.Value with { TagGuid = key };
        }

        TagDatabase = db;
        logger.LogInformation("Tag database loaded");
    }

    public Tag? GetTag(string text)
    {
        LocalizedString? localizedTag = localizedStringService.GetLocalizedTag(text);

        if (localizedTag == null)
            return null;

        lock (tagLock)
            return FindByLocIdLocked(localizedTag.OasisId);
    }

    public Tag? GetTag(Guid tagGuid)
    {
        lock (tagLock)
            return TagDatabase.Tags.GetValueOrDefault(tagGuid);
    }

    public Tag GetAddTag(string text, string category)
    {
        LocalizedString localizedTag = localizedStringService.GetAddLocalizedTag(text);

        // Map, playlist and activity-page JSON deserialize in parallel during startup
        // and all resolve tags here, so every dictionary access shares one lock.
        lock (tagLock)
        {
            Tag? tag = FindByLocIdLocked(localizedTag.OasisId);
            if (tag != null)
                return tag;

            // Generate an unused guid
            Guid tagGuid = Guid.NewGuid();
            while (TagDatabase.Tags.ContainsKey(tagGuid))
            {
                tagGuid = Guid.NewGuid();
            }

            Tag newTag = new()
            {
                TagGuid = tagGuid,
                TagName = localizedTag.DisplayString,
                LocId = new(localizedTag),
                Category = category
            };

            TagDatabase.Tags.Add(tagGuid, newTag);

            if (category != "artist")
            {
                TagDatabase.IsPresentInSongLibrary.Add(tagGuid);
                TagDatabase.IsPresentInSongPageDetails.Add(tagGuid);
            }

            return newTag;
        }
    }

    private Tag? FindByLocIdLocked(int oasisId)
        => TagDatabase.Tags.FirstOrDefault(x => x.Value.LocId == oasisId).Value;

    public List<Filter> GetFilters()
    {
        KeyValuePair<Guid, Tag>[] tags;
        lock (tagLock)
            tags = [.. TagDatabase.Tags];

        List<Filter> filters = [];

        // First we get the choreo filters
        string[] choreoFilters = ["Solo", "Duo", "Trio", "Quatuor", "Kids", "For Friends"];
        filters.Add(new()
        {
            LocId = 318,
            Order = [.. choreoFilters.Select(x => tags.FirstOrDefault(y => y.Value.TagName == x).Key)],
            Category = "choreoSettings"
        });

        // Musical genre filters
        filters.Add(new()
        {
            LocId = 317,
            Order = [.. tags.Where(x => x.Value.Category == "musicalGenre").OrderBy(x => x.Value.TagName).Select(x => x.Key)],
            Category = "musicalGenre"
        });

        // Mood filters
        filters.Add(new()
        {
            LocId = 319,
            Order = [.. tags.Where(x => x.Value.Category == "mood").OrderBy(x => x.Value.TagName).Select(x => x.Key)],
            Category = "mood"
        });

        // Decade filters
        filters.Add(new()
        {
            LocId = 320,
            Order = [.. tags.Where(x => x.Value.Category == "decades").OrderBy(x => x.Value.TagName).Select(x => x.Key)],
            Category = "decades"
        });

        // Accesibility filters
        filters.Add(new()
        {
            LocId = 321,
            Order = [.. tags.Where(x => x.Value.Category == "accessibility").OrderBy(x => x.Value.TagName).Select(x => x.Key)],
            Category = "accessibility"
        });

        return filters;
    }
}

public class TagDatabase
{
    public OrderedDictionary<Guid, Tag> Tags { get; set; } = [];
    public List<Guid> IsPresentInSongLibrary { get; set; } = [];
    public List<Guid> IsPresentInSongPageDetails { get; set; } = [];
}

public class Filter
{
    public int LocId { get; set; }
    public List<Guid> Order { get; set; } = [];
    public string Category { get; set; } = "";
}
