using System.Collections.Concurrent;
using System.Text.Json;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.Books;

/// <summary>A bookmark, or a highlighted passage.</summary>
public class Mark
{
    public string Type { get; set; } = "bookmark";
    public int Chapter { get; set; }

    /// <summary>First and last character within the chapter's text. Comics and PDFs only use Chapter, as the page number.</summary>
    public int Start { get; set; }
    public int End { get; set; }
    public string? Text { get; set; }
    public string? Note { get; set; }
    public string? Colour { get; set; }
    public DateTime Added { get; set; } = DateTime.UtcNow;
}

public class Reading
{
    /// <summary>Chapter and character for books; page number for comics and PDFs.</summary>
    public int Chapter { get; set; }
    public int Offset { get; set; }

    /// <summary>0 to 1.</summary>
    public double Percent { get; set; }
    public bool Finished { get; set; }
    public DateTime Updated { get; set; }
    public List<Mark> Marks { get; set; } = [];
}

public class Person
{
    public Dictionary<Guid, Reading> Books { get; set; } = [];

    /// <summary>Suggestions marked "not interested".</summary>
    public HashSet<string> Hidden { get; set; } = [];
}

/// <summary>Each person's place, bookmarks and highlights, in one small file per person, so every device picks up where the last one stopped.</summary>
public class ReadingStore(IApplicationPaths paths)
{
    private readonly ConcurrentDictionary<Guid, Person> _people = new();
    private readonly Lock _lock = new();

    private string FileOf(Guid user) => Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.Books", user.ToString("N") + ".json");

    private Person Load(Guid user) => _people.GetOrAdd(user, u =>
    {
        try { return File.Exists(FileOf(u)) ? JsonSerializer.Deserialize<Person>(File.ReadAllText(FileOf(u))) ?? new() : new(); }
        catch (JsonException)
        {
            // Keep a damaged file for a look, rather than writing over it.
            File.Move(FileOf(u), FileOf(u) + ".damaged", true);
            return new();
        }
    });

    public T Read<T>(Guid user, Func<Person, T> look) { lock (_lock) return look(Load(user)); }

    public void Change(Guid user, Action<Person> edit)
    {
        lock (_lock)
        {
            var p = Load(user);
            edit(p);
            var file = FileOf(user);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(p));
            File.Move(file + ".tmp", file, true);
        }
    }
}
