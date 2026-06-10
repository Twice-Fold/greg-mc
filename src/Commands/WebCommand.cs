using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Cli;

namespace GregMc.Commands;

/// <summary>
/// Hosts the web GUI. Servers started through it run as supervised child processes with
/// captured consoles; CLI start/stop commands delegate here automatically while it runs.
/// </summary>
public class WebCommand : AsyncCommand<WebCommand.Settings>
{
    public class Settings : CommandSettings
    {
        [CommandOption("-p|--port <PORT>")]
        [Description("HTTP port for the GUI (default 8080)")]
        public int Port { get; set; } = 8080;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var supervisor = new Supervisor();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();
        app.Urls.Add($"http://*:{settings.Port}");

        app.MapGet("/", () => Results.Content(WebAssets.IndexHtml, "text/html; charset=utf-8"));

        app.MapGet("/api/servers", () =>
        {
            var config = ConfigStore.Load();
            return Results.Json(config.Servers.Select(s => new
            {
                name = s.Name,
                type = s.Type.ToString(),
                version = s.McVersion,
                running = ProcessUtil.IsAlive(s.Pid),
                supervised = supervisor.IsSupervised(s.Name),
                current = s.Name.Equals(config.CurrentServer, StringComparison.OrdinalIgnoreCase),
                port = ConfigStore.GamePort,
            }));
        });

        app.MapPost("/api/servers/{name}/start", (string name) =>
            ApiAsync(async () => await supervisor.StartAsync(name)));

        app.MapPost("/api/servers/{name}/stop", (string name) =>
            ApiAsync(async () => await supervisor.StopAsync(name)));

        app.MapPost("/api/servers/{name}/restart", (string name) =>
            ApiAsync(async () =>
            {
                await supervisor.StopAsync(name);
                return await supervisor.StartAsync(name);
            }));

        app.MapGet("/api/servers/{name}/console", (string name, long since) =>
            Api(() =>
            {
                var (live, next, lines) = supervisor.ReadConsole(name, since);
                var config = ConfigStore.Load();
                var instance = ConfigStore.Require(config, name);
                return (object)new { live, next, lines, running = ProcessUtil.IsAlive(instance.Pid) };
            }));

        app.MapPost("/api/servers/{name}/command", async (string name, HttpRequest request) =>
        {
            var body = await request.ReadFromJsonAsync<Dictionary<string, string>>();
            var command = body?.GetValueOrDefault("command")?.Trim();
            if (string.IsNullOrEmpty(command))
                return Results.Json(new { error = "command is required" }, statusCode: 400);
            return await ApiAsync(async () => await supervisor.SendCommandAsync(name, command));
        });

        app.MapGet("/api/servers/{name}/properties", (string name) =>
            Api(() =>
            {
                var config = ConfigStore.Load();
                var instance = ConfigStore.Require(config, name);
                if (!File.Exists(instance.PropertiesPath))
                    throw new GregError("No server.properties yet - start the server once to generate it.");
                var props = new PropertiesFile(instance.PropertiesPath);
                return (object)new { entries = props.Entries().ToDictionary(e => e.Key, e => e.Value) };
            }));

        app.MapPut("/api/servers/{name}/properties", async (string name, HttpRequest request) =>
        {
            var entries = await request.ReadFromJsonAsync<Dictionary<string, string>>();
            if (entries is null)
                return Results.Json(new { error = "expected a JSON object of key/value pairs" }, statusCode: 400);
            return Api(() =>
            {
                var config = ConfigStore.Load();
                var instance = ConfigStore.Require(config, name);
                var props = new PropertiesFile(instance.PropertiesPath);
                foreach (var (key, value) in entries)
                    props.Set(key, value);
                // The game port is managed by greg-mc; don't let the GUI break the forwarding.
                props.Set("server-port", ConfigStore.GamePort.ToString());
                props.Save();
                return (object)new { message = $"Saved {entries.Count} properties" };
            });
        });

        // Register so CLI commands delegate to us; stop supervised servers cleanly on shutdown.
        var bootConfig = ConfigStore.Load();
        bootConfig.WebPid = Environment.ProcessId;
        bootConfig.WebPort = settings.Port;
        ConfigStore.Save(bootConfig);

        app.Lifetime.ApplicationStopping.Register(() =>
        {
            AnsiConsole.MarkupLine("[yellow]Shutting down - stopping supervised servers...[/]");
            supervisor.StopAllAsync().GetAwaiter().GetResult();
            var config = ConfigStore.Load();
            if (config.WebPid == Environment.ProcessId)
            {
                config.WebPid = null;
                config.WebPort = 0;
                ConfigStore.Save(config);
            }
        });

        AnsiConsole.MarkupLine($"[green]Greg-MC web GUI[/] listening on [bold]http://0.0.0.0:{settings.Port}/[/]");
        AnsiConsole.MarkupLine("[grey]Servers started here (or via the CLI while this runs) get a live console in the GUI. Ctrl+C to quit.[/]");
        await app.RunAsync();
        return 0;
    }

    /// <summary>Run an API handler, converting GregError into a JSON 400 (markup stripped).</summary>
    private static IResult Api(Func<object> action)
    {
        try
        {
            return Results.Json(action());
        }
        catch (GregError ex)
        {
            return Results.Json(new { error = Markup.Remove(ex.Message) }, statusCode: 400);
        }
    }

    private static async Task<IResult> ApiAsync(Func<Task<string>> action)
    {
        try
        {
            return Results.Json(new { message = await action() });
        }
        catch (GregError ex)
        {
            return Results.Json(new { error = Markup.Remove(ex.Message) }, statusCode: 400);
        }
    }
}
