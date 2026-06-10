using GregMc;
using GregMc.Commands;
using Spectre.Console;
using Spectre.Console.Cli;

// First-run dependency check (skipped when the user is explicitly running setup,
// and in non-interactive contexts where we can't prompt).
var bootConfig = ConfigStore.Load();
if (!bootConfig.FirstRunCompleted
    && args.FirstOrDefault() != "setup"
    && AnsiConsole.Profile.Capabilities.Interactive)
{
    AnsiConsole.MarkupLine("[bold]Welcome to Greg-MC![/] Running the first-time dependency check...\n");
    try
    {
        await SetupCommand.RunAsync(bootConfig, assumeYes: false);
    }
    catch (Exception ex)
    {
        AnsiConsole.MarkupLine($"[yellow]Dependency check failed ({ex.Message.EscapeMarkup()}); " +
            "re-run it later with [bold]greg-mc setup[/].[/]");
    }
    bootConfig.FirstRunCompleted = true;
    ConfigStore.Save(bootConfig);
    AnsiConsole.WriteLine();
}

var app = new CommandApp();
app.Configure(config =>
{
    config.SetApplicationName("greg-mc");

    config.AddCommand<CreateCommand>("create")
        .WithDescription("Create a new server instance (Fabric, Forge, NeoForge or Bedrock)")
        .WithExample("create", "--name", "survival", "--type", "fabric", "--version", "1.21.1");

    config.AddCommand<StartCommand>("start")
        .WithDescription("Start a server in its own console window")
        .WithExample("start", "survival");

    config.AddCommand<StopCommand>("stop")
        .WithDescription("Stop a server gracefully (RCON for Java, Ctrl+C for Bedrock)");

    config.AddCommand<RestartCommand>("restart")
        .WithDescription("Restart a server");

    config.AddCommand<ListCommand>("list")
        .WithDescription("List all server instances and their status");

    config.AddCommand<UseCommand>("use")
        .WithDescription("Switch the current server");

    config.AddCommand<DeleteCommand>("delete")
        .WithDescription("Stop a server and delete all of its files");

    config.AddCommand<PropertiesCommand>("properties")
        .WithDescription("View and edit server.properties")
        .WithExample("properties", "survival", "--set", "max-players=10");

    config.AddCommand<SetupCommand>("setup")
        .WithDescription("Check for and install missing dependencies (Java, etc.)");

    config.AddCommand<WebCommand>("web")
        .WithDescription("Host the web GUI (live console, start/stop, properties editor)")
        .WithExample("web", "--port", "8080");

    config.AddBranch("mod", mod =>
    {
        mod.SetDescription("Search, install, list and send mods (Java servers only)");

        mod.AddCommand<ModSearchCommand>("search")
            .WithDescription("Search Modrinth for mods compatible with the current server")
            .WithExample("mod", "search", "performance");

        mod.AddCommand<ModInstallCommand>("install")
            .WithDescription("Install a mod (and required dependencies) by Modrinth slug or ID")
            .WithExample("mod", "install", "lithium");

        mod.AddCommand<ModListCommand>("list")
            .WithDescription("List installed mods");

        mod.AddCommand<ModSendCommand>("send")
            .WithDescription("Send a mod file to a remote server via SCP")
            .WithExample("mod", "send", "lithium.jar", "greg@example.com:/srv/minecraft/mods/");
    });

    config.SetExceptionHandler((exception, _) =>
    {
        if (exception is GregError gregError)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {gregError.Message}");
        }
        else if (exception is HttpRequestException http)
        {
            AnsiConsole.MarkupLine($"[red]Network error:[/] {http.Message.EscapeMarkup()}");
            AnsiConsole.MarkupLine("[grey]Check your internet connection and try again.[/]");
        }
        else
        {
            AnsiConsole.WriteException(exception, ExceptionFormats.ShortenEverything);
        }
        return 1;
    });
});

return await app.RunAsync(args);
