using System.ComponentModel;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace GregMc.Commands;

public partial class CreateCommand : AsyncCommand<CreateCommand.Settings>
{
    public class Settings : CommandSettings
    {
        [CommandOption("-n|--name <NAME>")]
        [Description("Server name (prompted if omitted)")]
        public string? Name { get; set; }

        [CommandOption("-t|--type <TYPE>")]
        [Description("Server type: fabric, forge, neoforge, bedrock (prompted if omitted)")]
        public string? Type { get; set; }

        [CommandOption("-v|--version <VERSION>")]
        [Description("Minecraft version, e.g. 1.21.1 (prompted if omitted)")]
        public string? Version { get; set; }

        [CommandOption("-m|--memory <MEM>")]
        [Description("Max JVM memory for Java servers (default 4G)")]
        public string Memory { get; set; } = "4G";
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var config = ConfigStore.Load();

        // --- name
        var name = settings.Name ?? AnsiConsole.Ask<string>("Server [green]name[/]:");
        if (!NameRegex().IsMatch(name))
            throw new GregError("Names may only contain letters, digits, '-' and '_'.");
        if (ConfigStore.Find(config, name) is not null)
            throw new GregError($"A server named [bold]{name}[/] already exists.");

        // --- type
        ServerType type;
        if (settings.Type is not null)
        {
            if (!Enum.TryParse(settings.Type, ignoreCase: true, out type))
                throw new GregError($"Unknown type [bold]{settings.Type}[/]. Valid: fabric, forge, neoforge, bedrock.");
        }
        else
        {
            type = AnsiConsole.Prompt(new SelectionPrompt<ServerType>()
                .Title("Server [green]type[/]:")
                .AddChoices(ServerType.Fabric, ServerType.Forge, ServerType.NeoForge, ServerType.Bedrock));
        }

        // --- version
        var available = await AnsiConsole.Status().StartAsync("Fetching available versions...",
            _ => ServerInstaller.GetGameVersionsAsync(type));

        string version;
        if (type == ServerType.Bedrock)
        {
            version = available[0];
            AnsiConsole.MarkupLine($"Bedrock only publishes the latest dedicated server: [green]{version}[/]");
        }
        else if (settings.Version is not null)
        {
            if (!available.Contains(settings.Version))
                throw new GregError($"{type} has no build for Minecraft [bold]{settings.Version}[/].");
            version = settings.Version;
        }
        else
        {
            version = AnsiConsole.Prompt(new SelectionPrompt<string>()
                .Title("Minecraft [green]version[/]:")
                .PageSize(12)
                .EnableSearch()
                .AddChoices(available));
        }

        var instance = new ServerInstance
        {
            Name = name,
            Type = type,
            McVersion = version,
            Directory = Path.Combine(ConfigStore.ServersDir, name),
            RconPort = ConfigStore.NextRconPort(config),
            MaxMemory = settings.Memory,
        };

        // --- dependencies (Java servers need a JRE; the installer itself runs under Java too)
        var javaExe = "";
        if (type.IsJava())
        {
            instance.JavaMajor = await AnsiConsole.Status().StartAsync("Determining required Java version...",
                _ => JavaManager.RequiredJavaMajorAsync(version));
            javaExe = await JavaManager.EnsureJavaAsync(instance.JavaMajor);
        }

        // --- install
        await ServerInstaller.InstallAsync(instance, javaExe);

        config.Servers.Add(instance);
        config.CurrentServer ??= instance.Name;
        ConfigStore.Save(config);

        AnsiConsole.MarkupLine($"\n[green]Created[/] [bold]{name}[/] ({type} {instance.McVersion}" +
            (instance.LoaderVersion.Length > 0 ? $", loader {instance.LoaderVersion}" : "") + ")");
        AnsiConsole.MarkupLine($"Files: [grey]{instance.Directory.EscapeMarkup()}[/]");
        if (type.IsJava())
            AnsiConsole.MarkupLine("[grey]The EULA has been accepted automatically (eula.txt).[/]");
        AnsiConsole.MarkupLine($"Start it with: [bold]greg-mc start {name}[/]");
        return 0;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]+$")]
    private static partial Regex NameRegex();
}
