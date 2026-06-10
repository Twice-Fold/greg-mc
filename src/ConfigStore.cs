using System.Text.Json;

namespace GregMc;

/// <summary>
/// Persists the server registry and tool settings under %USERPROFILE%\.greg-mc.
/// Kept outside the working directory so instances survive wherever the CLI is run from.
/// </summary>
public static class ConfigStore
{
    /// <summary>
    /// The single externally forwarded game port. Every instance is configured to listen here,
    /// which also means only one server can run at a time.
    /// </summary>
    public const int GamePort = 25565;

    public static string RootDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".greg-mc");

    public static string ServersDir => Path.Combine(RootDir, "servers");
    public static string RuntimeDir => Path.Combine(RootDir, "runtime");
    private static string ConfigPath => Path.Combine(RootDir, "config.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static GregConfig Load()
    {
        if (!File.Exists(ConfigPath))
            return new GregConfig();
        try
        {
            return JsonSerializer.Deserialize<GregConfig>(File.ReadAllText(ConfigPath), JsonOpts) ?? new GregConfig();
        }
        catch (JsonException)
        {
            return new GregConfig();
        }
    }

    public static void Save(GregConfig config)
    {
        System.IO.Directory.CreateDirectory(RootDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonOpts));
    }

    public static ServerInstance? Find(GregConfig config, string? name)
    {
        name ??= config.CurrentServer;
        if (string.IsNullOrWhiteSpace(name))
            return null;
        return config.Servers.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resolve a server by name, or fall back to the current server. Throws a friendly error otherwise.</summary>
    public static ServerInstance Require(GregConfig config, string? name)
    {
        var server = Find(config, name);
        if (server is not null)
            return server;

        if (config.Servers.Count == 0)
            throw new GregError("No servers exist yet. Run [bold]greg-mc create[/] first.");
        if (name is null)
            throw new GregError("No server selected. Pass a name or run [bold]greg-mc use <name>[/].");
        throw new GregError($"No server named [bold]{name}[/]. Run [bold]greg-mc list[/] to see servers.");
    }

    public static int NextRconPort(GregConfig config)
    {
        var used = config.Servers.Select(s => s.RconPort).ToHashSet();
        var port = 25575;
        while (used.Contains(port))
            port++;
        return port;
    }
}

/// <summary>Error with a user-facing (Spectre markup) message; printed without a stack trace.</summary>
public class GregError(string markupMessage) : Exception(markupMessage);
