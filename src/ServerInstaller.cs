using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Spectre.Console;

namespace GregMc;

/// <summary>
/// Fetches available versions and installs server files for each supported server type.
/// </summary>
public static partial class ServerInstaller
{
    // ---------------------------------------------------------------- versions

    /// <summary>Stable Minecraft release versions (newest first) for the given server type.</summary>
    public static async Task<List<string>> GetGameVersionsAsync(ServerType type)
    {
        switch (type)
        {
            case ServerType.Fabric:
            {
                using var doc = await Http.GetJsonAsync("https://meta.fabricmc.net/v2/versions/game");
                return doc.RootElement.EnumerateArray()
                    .Where(v => v.GetProperty("stable").GetBoolean())
                    .Select(v => v.GetProperty("version").GetString()!)
                    .ToList();
            }
            case ServerType.Forge:
            {
                using var doc = await Http.GetJsonAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
                var versions = doc.RootElement.GetProperty("promos").EnumerateObject()
                    .Where(p => p.Name.EndsWith("-latest"))
                    .Select(p => p.Name[..^"-latest".Length])
                    .ToList();
                versions.Sort((a, b) => JavaManager.ParseVersion(b).CompareTo(JavaManager.ParseVersion(a)));
                return versions;
            }
            case ServerType.NeoForge:
            {
                var versions = (await GetNeoForgeVersionsAsync())
                    .Select(NeoForgeToMcVersion)
                    .OfType<string>()
                    .Distinct()
                    .ToList();
                versions.Sort((a, b) => JavaManager.ParseVersion(b).CompareTo(JavaManager.ParseVersion(a)));
                return versions;
            }
            case ServerType.Bedrock:
            {
                var (_, version) = await GetBedrockDownloadAsync();
                return [version]; // only the latest dedicated server is published
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }

    /// <summary>
    /// Map a NeoForge build to its Minecraft version. Two schemes exist:
    /// "21.1.233" => MC 1.21.1 (old "1.x" naming, ".0" patch = base release, e.g. 21.0.x => 1.21)
    /// "26.1.2.75" => MC 26.1.2 (year naming, four segments with a trailing build number).
    /// </summary>
    private static string? NeoForgeToMcVersion(string neoVersion)
    {
        var parts = neoVersion.Split('-')[0].Split('.'); // strip "-beta" style suffixes
        return parts.Length switch
        {
            4 => parts[2] == "0" ? $"{parts[0]}.{parts[1]}" : $"{parts[0]}.{parts[1]}.{parts[2]}",
            3 => parts[1] == "0" ? $"1.{parts[0]}" : $"1.{parts[0]}.{parts[1]}",
            _ => null,
        };
    }

    private static async Task<List<string>> GetNeoForgeVersionsAsync()
    {
        var xml = await Http.GetStringAsync("https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml");
        return XDocument.Parse(xml)
            .Descendants("version")
            .Select(v => v.Value)
            .ToList();
    }

    /// <summary>Bedrock dedicated server download URL + version for Windows.</summary>
    private static async Task<(string url, string version)> GetBedrockDownloadAsync()
    {
        using var doc = await Http.GetJsonAsync("https://net-secondary.web.minecraft-services.net/api/v1.0/download/links");
        foreach (var link in doc.RootElement.GetProperty("result").GetProperty("links").EnumerateArray())
        {
            if (link.GetProperty("downloadType").GetString() == "serverBedrockWindows")
            {
                var url = link.GetProperty("downloadUrl").GetString()!;
                var match = BedrockVersionRegex().Match(url);
                return (url, match.Success ? match.Groups[1].Value : "latest");
            }
        }
        throw new GregError("Could not find a Bedrock server download link in the Minecraft services API.");
    }

    [GeneratedRegex(@"bedrock-server-([\d.]+)\.zip")]
    private static partial Regex BedrockVersionRegex();

    // ---------------------------------------------------------------- install

    /// <summary>Install server files into <c>instance.Directory</c>; fills in LoaderVersion/McVersion.</summary>
    public static async Task InstallAsync(ServerInstance instance, string javaExe)
    {
        Directory.CreateDirectory(instance.Directory);
        switch (instance.Type)
        {
            case ServerType.Fabric: await InstallFabricAsync(instance); break;
            case ServerType.Forge: await InstallForgeLikeAsync(instance, javaExe, neo: false); break;
            case ServerType.NeoForge: await InstallForgeLikeAsync(instance, javaExe, neo: true); break;
            case ServerType.Bedrock: await InstallBedrockAsync(instance); break;
        }

        if (instance.Type.IsJava())
        {
            // Accept the EULA and pre-seed RCON settings; the server keeps existing keys
            // when it fills out server.properties on first boot.
            File.WriteAllText(Path.Combine(instance.Directory, "eula.txt"),
                $"# Accepted by greg-mc on {DateTime.UtcNow:u}\neula=true\n");

            instance.RconPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var props = new PropertiesFile(instance.PropertiesPath);
            props.Set("server-port", ConfigStore.GamePort.ToString()); // the one forwarded port
            props.Set("enable-rcon", "true");
            props.Set("rcon.port", instance.RconPort.ToString());
            props.Set("rcon.password", instance.RconPassword);
            props.Save();

            Directory.CreateDirectory(instance.ModsDir);
        }
    }

    private static async Task InstallFabricAsync(ServerInstance instance)
    {
        using var loaders = await Http.GetJsonAsync($"https://meta.fabricmc.net/v2/versions/loader/{instance.McVersion}");
        var loader = loaders.RootElement.EnumerateArray()
            .Select(e => e.GetProperty("loader"))
            .FirstOrDefault(l => l.GetProperty("stable").GetBoolean());
        if (loader.ValueKind == System.Text.Json.JsonValueKind.Undefined)
            throw new GregError($"Fabric has no stable loader for Minecraft {instance.McVersion}.");
        instance.LoaderVersion = loader.GetProperty("version").GetString()!;

        using var installers = await Http.GetJsonAsync("https://meta.fabricmc.net/v2/versions/installer");
        var installer = installers.RootElement.EnumerateArray()
            .First(i => i.GetProperty("stable").GetBoolean())
            .GetProperty("version").GetString()!;

        var url = $"https://meta.fabricmc.net/v2/versions/loader/{instance.McVersion}/{instance.LoaderVersion}/{installer}/server/jar";
        await Http.DownloadAsync(url, Path.Combine(instance.Directory, "fabric-server.jar"),
            $"Downloading Fabric server (MC {instance.McVersion}, loader {instance.LoaderVersion})");
    }

    private static async Task InstallForgeLikeAsync(ServerInstance instance, string javaExe, bool neo)
    {
        string installerUrl, label;
        if (neo)
        {
            var candidates = (await GetNeoForgeVersionsAsync())
                .Where(v => NeoForgeToMcVersion(v) == instance.McVersion)
                .ToList();
            if (candidates.Count == 0)
                throw new GregError($"NeoForge has no builds for Minecraft {instance.McVersion}.");
            // Prefer the latest stable build over betas.
            instance.LoaderVersion = candidates.LastOrDefault(v => !v.Contains('-')) ?? candidates[^1];
            installerUrl = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{instance.LoaderVersion}/neoforge-{instance.LoaderVersion}-installer.jar";
            label = $"Downloading NeoForge {instance.LoaderVersion} installer";
        }
        else
        {
            using var doc = await Http.GetJsonAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
            var promos = doc.RootElement.GetProperty("promos");
            if (!promos.TryGetProperty($"{instance.McVersion}-recommended", out var build) &&
                !promos.TryGetProperty($"{instance.McVersion}-latest", out build))
                throw new GregError($"Forge has no builds for Minecraft {instance.McVersion}.");
            instance.LoaderVersion = build.GetString()!;
            var full = $"{instance.McVersion}-{instance.LoaderVersion}";
            installerUrl = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{full}/forge-{full}-installer.jar";
            label = $"Downloading Forge {full} installer";
        }

        var installerPath = Path.Combine(instance.Directory, "installer.jar");
        await Http.DownloadAsync(installerUrl, installerPath, label);

        AnsiConsole.MarkupLine("[grey]Running the server installer (this can take a few minutes)...[/]");
        var psi = new ProcessStartInfo(javaExe, $"-jar \"{installerPath}\" --installServer \"{instance.Directory}\"")
        {
            WorkingDirectory = instance.Directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi)!;
        // Drain output so the installer never blocks on a full pipe.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            AnsiConsole.WriteLine(await stdout);
            AnsiConsole.WriteLine(await stderr);
            throw new GregError($"The {(neo ? "NeoForge" : "Forge")} installer exited with code {process.ExitCode}.");
        }

        File.Delete(installerPath);
        var installerLog = installerPath + ".log";
        if (File.Exists(installerLog))
            File.Delete(installerLog);
    }

    private static async Task InstallBedrockAsync(ServerInstance instance)
    {
        var (url, version) = await GetBedrockDownloadAsync();
        instance.McVersion = version;

        var zipPath = Path.Combine(instance.Directory, "bedrock-server.zip");
        await Http.DownloadAsync(url, zipPath, $"Downloading Bedrock dedicated server {version}");
        AnsiConsole.MarkupLine("[grey]Extracting...[/]");
        ZipFile.ExtractToDirectory(zipPath, instance.Directory, overwriteFiles: true);
        File.Delete(zipPath);

        // Bedrock listens on UDP; point it at the shared forwarded port.
        var props = new PropertiesFile(instance.PropertiesPath);
        props.Set("server-port", ConfigStore.GamePort.ToString());
        props.Save();

        AnsiConsole.MarkupLine("[grey]Note: use of the Bedrock dedicated server is subject to the Minecraft EULA (https://minecraft.net/eula).[/]");
    }

    // ---------------------------------------------------------------- launch

    /// <summary>Build the process start info that launches this server in its own console window.</summary>
    public static ProcessStartInfo BuildLaunchInfo(ServerInstance instance, string? javaExe)
    {
        if (instance.Type == ServerType.Bedrock)
        {
            var exe = Path.Combine(instance.Directory, "bedrock_server.exe");
            if (!File.Exists(exe))
                throw new GregError($"bedrock_server.exe not found in {instance.Directory.EscapeMarkup()}.");
            return NewWindow(exe, "", instance);
        }

        if (javaExe is null)
            throw new GregError($"Java {instance.JavaMajor} not found. Run [bold]greg-mc setup[/].");

        var memoryArgs = $"-Xms1G -Xmx{instance.MaxMemory}";

        if (instance.Type == ServerType.Fabric)
        {
            var jar = Path.Combine(instance.Directory, "fabric-server.jar");
            return NewWindow(javaExe, $"{memoryArgs} -jar \"{jar}\" nogui", instance);
        }

        // Forge / NeoForge. Modern installs launch via @argfiles; old Forge ships a runnable jar.
        var argsFile = Directory.Exists(Path.Combine(instance.Directory, "libraries"))
            ? Directory.GetFiles(Path.Combine(instance.Directory, "libraries"), "win_args.txt", SearchOption.AllDirectories).FirstOrDefault()
            : null;
        if (argsFile is not null)
        {
            // Keep memory settings in user_jvm_args.txt where users expect them.
            File.WriteAllText(Path.Combine(instance.Directory, "user_jvm_args.txt"), memoryArgs + "\n");
            var relative = Path.GetRelativePath(instance.Directory, argsFile);
            return NewWindow(javaExe, $"@user_jvm_args.txt @\"{relative}\" nogui", instance);
        }

        var serverJar = Directory.GetFiles(instance.Directory, "*.jar")
            .FirstOrDefault(f => Path.GetFileName(f).StartsWith("forge", StringComparison.OrdinalIgnoreCase) ||
                                 Path.GetFileName(f).Contains("universal", StringComparison.OrdinalIgnoreCase));
        if (serverJar is null)
            throw new GregError($"No server jar found in {instance.Directory.EscapeMarkup()}. Try recreating the server.");
        return NewWindow(javaExe, $"{memoryArgs} -jar \"{serverJar}\" nogui", instance);
    }

    private static ProcessStartInfo NewWindow(string fileName, string arguments, ServerInstance instance) => new()
    {
        FileName = fileName,
        Arguments = arguments,
        WorkingDirectory = instance.Directory,
        UseShellExecute = true, // gives the server its own console window
    };
}
