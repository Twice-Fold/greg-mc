using System.Text.Json;
using Spectre.Console;

namespace GregMc;

public static class Http
{
    public static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        // Modrinth requires a descriptive User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("greg-mc-cli/1.0 (Minecraft server manager)");
        return client;
    }

    public static async Task<JsonDocument> GetJsonAsync(string url)
    {
        using var response = await Client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    public static async Task<string> GetStringAsync(string url)
    {
        using var response = await Client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>Download a file with a progress bar.</summary>
    public static async Task DownloadAsync(string url, string destinationPath, string label)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        await AnsiConsole.Progress()
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new TransferSpeedColumn())
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask(label.EscapeMarkup());

                using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength;
                task.MaxValue = total ?? 1;
                task.IsIndeterminate = total is null;

                await using var source = await response.Content.ReadAsStreamAsync();
                await using var file = File.Create(destinationPath);

                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read));
                    if (total is not null)
                        task.Increment(read);
                }
                task.Value = task.MaxValue;
            });
    }
}
