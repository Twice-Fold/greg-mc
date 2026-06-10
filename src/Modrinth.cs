using System.Text.Json;
using Spectre.Console;

namespace GregMc;

public record ModSearchHit(string Slug, string Title, string Description, long Downloads, string Author);

/// <summary>Thin client for the Modrinth v2 API (search, version resolution, downloads).</summary>
public static class Modrinth
{
    private const string BaseUrl = "https://api.modrinth.com/v2";

    public static async Task<List<ModSearchHit>> SearchAsync(string query, string loader, string gameVersion, int limit = 15)
    {
        var facets = Uri.EscapeDataString(
            $"[[\"project_type:mod\"],[\"categories:{loader}\"],[\"versions:{gameVersion}\"]]");
        var url = $"{BaseUrl}/search?query={Uri.EscapeDataString(query)}&limit={limit}&facets={facets}";

        using var doc = await Http.GetJsonAsync(url);
        return doc.RootElement.GetProperty("hits").EnumerateArray()
            .Select(hit => new ModSearchHit(
                hit.GetProperty("slug").GetString()!,
                hit.GetProperty("title").GetString() ?? "",
                hit.GetProperty("description").GetString() ?? "",
                hit.GetProperty("downloads").GetInt64(),
                hit.GetProperty("author").GetString() ?? ""))
            .ToList();
    }

    /// <summary>
    /// Install the newest compatible version of a mod (and its required dependencies) into the
    /// instance's mods folder. Returns the file names that were installed.
    /// </summary>
    public static async Task<List<string>> InstallAsync(ServerInstance instance, string slugOrId)
    {
        if (!instance.Type.IsJava())
            throw new GregError("Bedrock servers do not support Modrinth mods.");

        Directory.CreateDirectory(instance.ModsDir);
        var installed = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await InstallRecursiveAsync(instance, slugOrId, installed, visited);
        return installed;
    }

    private static async Task InstallRecursiveAsync(
        ServerInstance instance, string slugOrId, List<string> installed, HashSet<string> visited)
    {
        if (!visited.Add(slugOrId))
            return;

        var loader = instance.Type.ModrinthLoader();
        var loadersParam = Uri.EscapeDataString($"[\"{loader}\"]");
        var versionsParam = Uri.EscapeDataString($"[\"{instance.McVersion}\"]");
        var url = $"{BaseUrl}/project/{Uri.EscapeDataString(slugOrId)}/version?loaders={loadersParam}&game_versions={versionsParam}";

        JsonDocument doc;
        try
        {
            doc = await Http.GetJsonAsync(url);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new GregError($"Modrinth has no project named [bold]{slugOrId.EscapeMarkup()}[/]. Try [bold]greg-mc mod search[/].");
        }

        using (doc)
        {
            var versions = doc.RootElement.EnumerateArray().ToList();
            if (versions.Count == 0)
                throw new GregError(
                    $"[bold]{slugOrId.EscapeMarkup()}[/] has no {loader} build for Minecraft {instance.McVersion}.");

            // Versions are returned newest-first; prefer a release over alpha/beta builds.
            var version = versions.FirstOrDefault(v => v.GetProperty("version_type").GetString() == "release");
            if (version.ValueKind == JsonValueKind.Undefined)
                version = versions[0];

            var file = version.GetProperty("files").EnumerateArray()
                .FirstOrDefault(f => f.GetProperty("primary").GetBoolean());
            if (file.ValueKind == JsonValueKind.Undefined)
                file = version.GetProperty("files").EnumerateArray().First();

            var fileName = file.GetProperty("filename").GetString()!;
            var fileUrl = file.GetProperty("url").GetString()!;
            var destination = Path.Combine(instance.ModsDir, fileName);

            if (File.Exists(destination))
            {
                AnsiConsole.MarkupLine($"[grey]{fileName.EscapeMarkup()} is already installed; skipping.[/]");
            }
            else
            {
                await Http.DownloadAsync(fileUrl, destination, $"Downloading {fileName}");
                installed.Add(fileName);
            }

            // Pull in required dependencies (e.g. Fabric API).
            foreach (var dep in version.GetProperty("dependencies").EnumerateArray())
            {
                if (dep.GetProperty("dependency_type").GetString() != "required")
                    continue;
                var projectId = dep.TryGetProperty("project_id", out var pid) ? pid.GetString() : null;
                if (projectId is null)
                    continue;
                try
                {
                    await InstallRecursiveAsync(instance, projectId, installed, visited);
                }
                catch (GregError ex)
                {
                    AnsiConsole.MarkupLine($"[yellow]Skipped a required dependency ({projectId}): {ex.Message}[/]");
                }
            }
        }
    }
}
