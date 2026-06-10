using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;

namespace GregMc.Commands;

public class ModServerSettings : CommandSettings
{
    [CommandOption("-s|--server <NAME>")]
    [Description("Server to operate on (defaults to the current server)")]
    public string? Server { get; set; }
}

public class ModSearchCommand : AsyncCommand<ModSearchCommand.Settings>
{
    public class Settings : ModServerSettings
    {
        [CommandArgument(0, "<query>")]
        [Description("Search text")]
        public string Query { get; set; } = "";
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Server);
        if (!instance.Type.IsJava())
            throw new GregError($"[bold]{instance.Name}[/] is a Bedrock server; Modrinth mods only work with Fabric/Forge/NeoForge.");

        var loader = instance.Type.ModrinthLoader();
        var hits = await AnsiConsole.Status().StartAsync(
            $"Searching Modrinth ({loader}, MC {instance.McVersion})...",
            _ => Modrinth.SearchAsync(settings.Query, loader, instance.McVersion));

        if (hits.Count == 0)
        {
            AnsiConsole.MarkupLine($"No {loader} mods found for [bold]{settings.Query.EscapeMarkup()}[/] on MC {instance.McVersion}.");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumns("Slug", "Title", "Downloads", "Description");
        foreach (var hit in hits)
        {
            var description = hit.Description.Length > 70 ? hit.Description[..67] + "..." : hit.Description;
            table.AddRow($"[green]{hit.Slug.EscapeMarkup()}[/]", hit.Title.EscapeMarkup(), hit.Downloads.ToString("N0"), description.EscapeMarkup());
        }
        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[grey]Install with: greg-mc mod install <slug>[/]");
        return 0;
    }
}

public class ModInstallCommand : AsyncCommand<ModInstallCommand.Settings>
{
    public class Settings : ModServerSettings
    {
        [CommandArgument(0, "<slug>")]
        [Description("Modrinth slug or project ID, e.g. 'lithium'")]
        public string Slug { get; set; } = "";
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Server);

        var installed = await Modrinth.InstallAsync(instance, settings.Slug);
        if (installed.Count == 0)
        {
            AnsiConsole.MarkupLine("Nothing new to install.");
        }
        else
        {
            foreach (var file in installed)
                AnsiConsole.MarkupLine($"[green]Installed[/] {file.EscapeMarkup()}");
            AnsiConsole.MarkupLine($"[grey]-> {instance.ModsDir.EscapeMarkup()}[/]");
            if (ProcessUtil.IsAlive(instance.Pid))
                AnsiConsole.MarkupLine($"[yellow]{instance.Name} is running; restart it to load the new mods.[/]");
        }
        return 0;
    }
}

public class ModListCommand : Command<ModServerSettings>
{
    public override int Execute(CommandContext context, ModServerSettings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Server);
        if (!instance.Type.IsJava())
            throw new GregError($"[bold]{instance.Name}[/] is a Bedrock server and has no mods folder.");

        var files = Directory.Exists(instance.ModsDir)
            ? Directory.GetFiles(instance.ModsDir, "*.jar").OrderBy(f => f).ToList()
            : [];

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine($"No mods installed on [bold]{instance.Name}[/].");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded).Title($"Mods on {instance.Name}");
        table.AddColumns("File", "Size", "Modified");
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            table.AddRow(info.Name.EscapeMarkup(), $"{info.Length / 1024.0 / 1024.0:0.00} MB", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
        }
        AnsiConsole.Write(table);
        return 0;
    }
}

public class ModSendCommand : AsyncCommand<ModSendCommand.Settings>
{
    public class Settings : ModServerSettings
    {
        [CommandArgument(0, "<file>")]
        [Description("Mod file: a path, or a file name from the current server's mods folder")]
        public string File { get; set; } = "";

        [CommandArgument(1, "<destination>")]
        [Description("SCP destination, e.g. user@host:/path/to/mods/")]
        public string Destination { get; set; } = "";

        [CommandOption("-P|--port <PORT>")]
        [Description("SSH port (default 22)")]
        public int Port { get; set; } = 22;

        [CommandOption("-i|--identity <KEYFILE>")]
        [Description("SSH identity (private key) file")]
        public string? Identity { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        // Destination must look like user@host:path for scp.
        if (!settings.Destination.Contains('@') || !settings.Destination.Contains(':'))
            throw new GregError("Destination must look like [bold]user@host:/path[/].");

        // Resolve the file: explicit path first, then the current server's mods folder.
        var filePath = settings.File;
        if (!File.Exists(filePath))
        {
            var config = ConfigStore.Load();
            var instance = ConfigStore.Find(config, settings.Server);
            if (instance is not null)
            {
                var candidate = Path.Combine(instance.ModsDir, settings.File);
                if (File.Exists(candidate))
                    filePath = candidate;
            }
        }
        if (!File.Exists(filePath))
            throw new GregError($"File not found: [bold]{settings.File.EscapeMarkup()}[/] (checked the path and the current server's mods folder).");

        var scp = FindScp() ?? throw new GregError(
            "scp.exe not found. Install the Windows OpenSSH client (Settings > Optional Features) or run [bold]greg-mc setup[/].");

        var args = $"-P {settings.Port} ";
        if (settings.Identity is not null)
            args += $"-i \"{settings.Identity}\" ";
        args += $"\"{filePath}\" \"{settings.Destination}\"";

        AnsiConsole.MarkupLine($"[grey]scp {args.EscapeMarkup()}[/]");
        var psi = new ProcessStartInfo(scp, args) { UseShellExecute = false };
        using var process = Process.Start(psi)!;
        await process.WaitForExitAsync();

        if (process.ExitCode != 0)
            throw new GregError($"scp exited with code {process.ExitCode}.");
        AnsiConsole.MarkupLine($"[green]Sent[/] {Path.GetFileName(filePath).EscapeMarkup()} -> {settings.Destination.EscapeMarkup()}");
        return 0;
    }

    public static string? FindScp()
    {
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "scp.exe");
        if (File.Exists(system))
            return system;
        // Fall back to PATH.
        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(';') ?? [];
        foreach (var dir in paths)
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "scp.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // malformed PATH entry
            }
        }
        return null;
    }
}
