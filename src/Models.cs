using System.Text.Json.Serialization;

namespace GregMc;

public enum ServerType
{
    Fabric,
    Forge,
    NeoForge,
    Bedrock,
}

public static class ServerTypeExtensions
{
    public static bool IsJava(this ServerType type) => type != ServerType.Bedrock;

    /// <summary>Modrinth loader facet name (Java loaders only).</summary>
    public static string ModrinthLoader(this ServerType type) => type switch
    {
        ServerType.Fabric => "fabric",
        ServerType.Forge => "forge",
        ServerType.NeoForge => "neoforge",
        _ => throw new InvalidOperationException("Bedrock servers do not support mods."),
    };
}

public class ServerInstance
{
    public required string Name { get; set; }
    public ServerType Type { get; set; }
    /// <summary>Minecraft game version, e.g. "1.21.1". For Bedrock, the bedrock server version.</summary>
    public string McVersion { get; set; } = "";
    /// <summary>Loader/installer version (fabric loader, forge build, neoforge build). Empty for Bedrock.</summary>
    public string LoaderVersion { get; set; } = "";
    public required string Directory { get; set; }
    public int RconPort { get; set; }
    public string RconPassword { get; set; } = "";
    /// <summary>PID of the running server process, or null when stopped.</summary>
    public int? Pid { get; set; }
    /// <summary>Java major version required (Java servers only).</summary>
    public int JavaMajor { get; set; }
    /// <summary>Extra JVM memory setting, e.g. "4G".</summary>
    public string MaxMemory { get; set; } = "4G";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string ModsDir => Path.Combine(Directory, "mods");

    [JsonIgnore]
    public string PropertiesPath => Path.Combine(Directory, "server.properties");
}

public class GregConfig
{
    public List<ServerInstance> Servers { get; set; } = [];
    public string? CurrentServer { get; set; }
    public bool FirstRunCompleted { get; set; }
    /// <summary>PID/port of a running "greg-mc web" host, so CLI commands can delegate to it.</summary>
    public int? WebPid { get; set; }
    public int WebPort { get; set; }
}
