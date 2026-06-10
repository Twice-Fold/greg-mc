namespace GregMc;

/// <summary>
/// Reads and writes Minecraft server.properties files, preserving comments and key order.
/// </summary>
public class PropertiesFile
{
    private readonly List<string> _lines;

    public string Path { get; }

    public PropertiesFile(string path)
    {
        Path = path;
        _lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
    }

    public IEnumerable<KeyValuePair<string, string>> Entries()
    {
        foreach (var line in _lines)
        {
            if (TryParse(line, out var key, out var value))
                yield return new(key, value);
        }
    }

    public string? Get(string key)
    {
        foreach (var entry in Entries())
        {
            if (entry.Key == key)
                return entry.Value;
        }
        return null;
    }

    public void Set(string key, string value)
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            if (TryParse(_lines[i], out var existingKey, out _) && existingKey == key)
            {
                _lines[i] = $"{key}={value}";
                return;
            }
        }
        _lines.Add($"{key}={value}");
    }

    public void Save() => File.WriteAllLines(Path, _lines);

    private static bool TryParse(string line, out string key, out string value)
    {
        key = value = "";
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith('!'))
            return false;
        var idx = trimmed.IndexOf('=');
        if (idx < 0)
            return false;
        key = trimmed[..idx].Trim();
        value = trimmed[(idx + 1)..];
        return key.Length > 0;
    }
}
