using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Spectre.Console;

namespace GregMc;

/// <summary>
/// Detects installed Java runtimes and installs missing ones (via WinGet, or a direct
/// Adoptium Temurin download into %USERPROFILE%\.greg-mc\runtime as a fallback).
/// </summary>
public static partial class JavaManager
{
    /// <summary>
    /// Java major version required for a given Minecraft version. Asks Mojang's version
    /// manifest (authoritative) and falls back to a heuristic table when offline.
    /// </summary>
    public static async Task<int> RequiredJavaMajorAsync(string mcVersion)
    {
        try
        {
            using var manifest = await Http.GetJsonAsync("https://launchermeta.mojang.com/mc/game/version_manifest_v2.json");
            foreach (var entry in manifest.RootElement.GetProperty("versions").EnumerateArray())
            {
                if (entry.GetProperty("id").GetString() != mcVersion)
                    continue;
                using var pkg = await Http.GetJsonAsync(entry.GetProperty("url").GetString()!);
                if (pkg.RootElement.TryGetProperty("javaVersion", out var javaVersion))
                    return javaVersion.GetProperty("majorVersion").GetInt32();
                break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // fall through to the heuristic
        }
        return RequiredJavaMajorHeuristic(mcVersion);
    }

    /// <summary>Java major needed for the latest Minecraft release (used by setup for new servers).</summary>
    public static async Task<int> DefaultJavaMajorAsync()
    {
        try
        {
            using var manifest = await Http.GetJsonAsync("https://launchermeta.mojang.com/mc/game/version_manifest_v2.json");
            var latest = manifest.RootElement.GetProperty("latest").GetProperty("release").GetString()!;
            return await RequiredJavaMajorAsync(latest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            return 21;
        }
    }

    private static int RequiredJavaMajorHeuristic(string mcVersion)
    {
        var v = ParseVersion(mcVersion);
        if (v.Major >= 22) return 25;                 // year-named versions (25.x, 26.x, ...)
        if (v >= new Version(1, 20, 5)) return 21;
        if (v >= new Version(1, 17, 0)) return 17;
        return 8;
    }

    public static Version ParseVersion(string mcVersion)
    {
        // Tolerate snapshots / odd formats by falling back to "very new".
        var match = VersionRegex().Match(mcVersion);
        if (!match.Success)
            return new Version(99, 0, 0);
        var parts = match.Value.Split('.');
        return new Version(
            int.Parse(parts[0]),
            parts.Length > 1 ? int.Parse(parts[1]) : 0,
            parts.Length > 2 ? int.Parse(parts[2]) : 0);
    }

    [GeneratedRegex(@"^\d+(\.\d+){0,2}")]
    private static partial Regex VersionRegex();

    /// <summary>Find a java.exe for the given major version, or null if none is installed.</summary>
    public static string? FindJava(int major)
    {
        // 1. Runtimes managed by greg-mc.
        var managed = FindManagedJava(major);
        if (managed is not null)
            return managed;

        // 2. java on PATH.
        if (GetJavaMajor("java") == major)
            return "java";

        // 3. JAVA_HOME.
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (javaHome is not null)
        {
            var exe = Path.Combine(javaHome, "bin", "java.exe");
            if (File.Exists(exe) && GetJavaMajor(exe) == major)
                return exe;
        }

        // 4. Common install locations (Temurin, Microsoft, Oracle, Zulu).
        foreach (var root in new[] { @"C:\Program Files\Eclipse Adoptium", @"C:\Program Files\Microsoft", @"C:\Program Files\Java", @"C:\Program Files\Zulu" })
        {
            if (!Directory.Exists(root))
                continue;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var exe = Path.Combine(dir, "bin", "java.exe");
                if (File.Exists(exe) && GetJavaMajor(exe) == major)
                    return exe;
            }
        }

        return null;
    }

    private static string? FindManagedJava(int major)
    {
        var dir = Path.Combine(ConfigStore.RuntimeDir, $"java-{major}");
        if (!Directory.Exists(dir))
            return null;
        // Archive extracts to a single jdk-xx subfolder.
        return Directory.GetFiles(dir, "java.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    /// <summary>Run "java -version" and parse the major version. Returns null if it can't be run.</summary>
    public static int? GetJavaMajor(string javaExe)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(javaExe, "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
                return null;
            var output = process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);

            // e.g. openjdk version "21.0.4"  /  java version "1.8.0_402"
            var match = Regex.Match(output, "version \"(\\d+)(?:\\.(\\d+))?");
            if (!match.Success)
                return null;
            var first = int.Parse(match.Groups[1].Value);
            if (first == 1 && match.Groups[2].Success)
                return int.Parse(match.Groups[2].Value); // 1.8 -> 8
            return first;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Ensure a Java of the given major version is available, prompting the user to install it
    /// if missing. Returns the path to java.exe.
    /// </summary>
    public static async Task<string> EnsureJavaAsync(int major, bool assumeYes = false)
    {
        var existing = FindJava(major);
        if (existing is not null)
            return existing;

        AnsiConsole.MarkupLine($"[yellow]Java {major} is required but was not found on this machine.[/]");
        if (!assumeYes && !AnsiConsole.Confirm($"Install Eclipse Temurin JRE {major} now?"))
            throw new GregError($"Java {major} is required. Install it manually or re-run [bold]greg-mc setup[/].");

        // Prefer WinGet (system-wide, gets updates); fall back to a direct Adoptium download.
        if (IsWinGetAvailable())
        {
            AnsiConsole.MarkupLine($"[grey]Installing via WinGet (EclipseAdoptium.Temurin.{major}.JRE)...[/]");
            if (InstallViaWinGet(major))
            {
                var found = FindJava(major);
                if (found is not null)
                {
                    AnsiConsole.MarkupLine($"[green]Java {major} installed.[/]");
                    return found;
                }
                AnsiConsole.MarkupLine("[yellow]WinGet reported success but java.exe was not found; falling back to direct download.[/]");
            }
            else
            {
                AnsiConsole.MarkupLine("[yellow]WinGet install failed; falling back to direct download.[/]");
            }
        }

        return await InstallFromAdoptiumAsync(major);
    }

    public static bool IsWinGetAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("winget", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            process?.WaitForExit(15_000);
            return process?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool InstallViaWinGet(int major)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("winget",
                $"install --id EclipseAdoptium.Temurin.{major}.JRE -e --accept-source-agreements --accept-package-agreements")
            {
                UseShellExecute = false,
            });
            process?.WaitForExit();
            return process?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Download a Temurin JRE zip from the Adoptium API and extract it into the managed runtime dir.</summary>
    private static async Task<string> InstallFromAdoptiumAsync(int major)
    {
        var apiUrl = $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?os=windows&architecture=x64&image_type=jre";
        using var doc = await Http.GetJsonAsync(apiUrl);
        var assets = doc.RootElement.EnumerateArray().ToList();
        if (assets.Count == 0)
            throw new GregError($"Adoptium has no Java {major} JRE build for Windows x64.");

        var link = assets[0].GetProperty("binary").GetProperty("package").GetProperty("link").GetString()!;
        var zipPath = Path.Combine(ConfigStore.RuntimeDir, $"temurin-{major}.zip");
        await Http.DownloadAsync(link, zipPath, $"Downloading Temurin JRE {major}");

        var targetDir = Path.Combine(ConfigStore.RuntimeDir, $"java-{major}");
        if (Directory.Exists(targetDir))
            Directory.Delete(targetDir, recursive: true);
        AnsiConsole.MarkupLine("[grey]Extracting...[/]");
        ZipFile.ExtractToDirectory(zipPath, targetDir);
        File.Delete(zipPath);

        var exe = FindManagedJava(major)
            ?? throw new GregError($"Extraction succeeded but java.exe was not found in {targetDir}.");
        AnsiConsole.MarkupLine($"[green]Java {major} installed to {targetDir.EscapeMarkup()}[/]");
        return exe;
    }
}
