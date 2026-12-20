using System.Text.Json;

namespace MediaDesk.Mobile;

internal enum LibraryKind { Videos, Music, Files }

internal sealed class MobileLibrary
{
#if IOS
    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MediaDesk");
#else
    private readonly string _root = Path.Combine(FileSystem.AppDataDirectory, "Library");
#endif
    private readonly string _favoritesPath = Path.Combine(FileSystem.AppDataDirectory, "favorites.json");
    private readonly HashSet<string> _favorites;

    public MobileLibrary()
    {
#if IOS
        string previous = Path.Combine(FileSystem.AppDataDirectory, "Library");
        if (!Directory.Exists(_root) && Directory.Exists(previous))
            Directory.Move(previous, _root);
#endif
        foreach (var kind in Enum.GetValues<LibraryKind>())
            Directory.CreateDirectory(Downloads(kind));

        try
        {
            _favorites = File.Exists(_favoritesPath)
                ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(_favoritesPath)) ?? []
                : [];
        }
        catch (JsonException)
        {
            _favorites = [];
        }
    }

    public string Folder(LibraryKind kind) => Path.Combine(_root, kind.ToString());
    public string Downloads(LibraryKind kind) => Path.Combine(Folder(kind), "Downloads");

    public static LibraryKind KindOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" or ".mkv" or ".mov" or ".avi" or ".webm" or ".3gp" or ".ts" => LibraryKind.Videos,
        ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".opus" or ".wma" => LibraryKind.Music,
        _ => LibraryKind.Files
    };

    public static string SafeName(string name)
    {
        name = string.Join("_", name.Split(Path.GetInvalidFileNameChars().Concat(['\\', ':']).Distinct().ToArray()));
        name = string.Concat(name.EnumerateRunes().Take(100).Select(rune => rune.ToString())).Trim().TrimEnd('.');
        return name.Length == 0 ? "download" : name;
    }

    public IEnumerable<string> Favorites() => _favorites.Select(path => Path.Combine(_root, path)).Where(File.Exists);

    public bool IsFavorite(string path) => _favorites.Contains(Path.GetRelativePath(_root, path));

    public void ToggleFavorite(string path)
    {
        var relative = Path.GetRelativePath(_root, path);
        if (!_favorites.Remove(relative))
            _favorites.Add(relative);
        SaveFavorites();
    }

    public void DeleteFile(string path)
    {
        File.Delete(path);
        if (_favorites.Remove(Path.GetRelativePath(_root, path)))
            SaveFavorites();
    }

    public void MoveFile(string source, string destination, bool copy)
    {
        if (copy)
            File.Copy(source, destination);
        else
        {
            File.Move(source, destination);
            if (_favorites.Remove(Path.GetRelativePath(_root, source)))
            {
                _favorites.Add(Path.GetRelativePath(_root, destination));
                SaveFavorites();
            }
        }
    }

    private void SaveFavorites()
    {
        string temporary = _favoritesPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_favorites));
        File.Move(temporary, _favoritesPath, overwrite: true);
    }
}

