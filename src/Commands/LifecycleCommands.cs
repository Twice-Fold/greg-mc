using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;

namespace GregMc.Commands;

public class ServerNameSettings : CommandSettings
{
    [CommandArgument(0, "[name]")]
    [Description("Server name (defaults to the current server)")]
    public string? Name { get; set; }
}

public class StartCommand : AsyncCommand<ServerNameSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ServerNameSettings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Name);
        // Prefer the web host so the console shows up in the GUI.
        if (await WebDelegate.TryAsync(config, instance.Name, "start"))
            return 0;
        await StartAsync(config, instance);
        return 0;
    }

    public static async Task StartAsync(GregConfig config, ServerInstance instance)
    {
        if (ProcessUtil.IsAlive(instance.Pid))
        {
            AnsiConsole.MarkupLine($"[yellow]{instance.Name}[/] is already running (PID {instance.Pid}).");
            return;
        }

        var psi = await Launcher.PrepareAsync(config, instance, interactive: true);
        var process = Process.Start(psi)
            ?? throw new GregError($"Failed to start {instance.Name}.");

        instance.Pid = process.Id;
        ConfigStore.Save(config);

        AnsiConsole.MarkupLine($"[green]Started[/] [bold]{instance.Name}[/] (PID {process.Id}) on port {ConfigStore.GamePort}, in its own console window.");
        AnsiConsole.MarkupLine($"[grey]Stop it with greg-mc stop {instance.Name}, or type 'stop' in its window.[/]");
    }
}

public class StopCommand : AsyncCommand<ServerNameSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ServerNameSettings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Name);
        // The web host may be supervising this server (it can stop it via stdin).
        if (await WebDelegate.TryAsync(config, instance.Name, "stop"))
            return 0;
        await StopAsync(config, instance);
        return 0;
    }

    public static async Task StopAsync(GregConfig config, ServerInstance instance, bool allowCtrlC = true)
    {
        if (!ProcessUtil.IsAlive(instance.Pid))
        {
            AnsiConsole.MarkupLine($"[yellow]{instance.Name}[/] is not running.");
            instance.Pid = null;
            ConfigStore.Save(config);
            return;
        }

        var pid = instance.Pid!.Value;
        var stopped = false;

        // Preferred path for Java servers: a clean "stop" over RCON so the world saves.
        if (instance.Type.IsJava() && instance.RconPassword.Length > 0)
        {
            try
            {
                await AnsiConsole.Status().StartAsync($"Sending 'stop' to {instance.Name} via RCON...", async _ =>
                {
                    using var rcon = await RconClient.ConnectAsync("127.0.0.1", instance.RconPort, instance.RconPassword, TimeSpan.FromSeconds(5));
                    await rcon.SendCommandAsync("stop");
                });
                stopped = ProcessUtil.WaitForExit(pid, TimeSpan.FromSeconds(60));
            }
            catch (Exception ex) when (ex is not GregError)
            {
                AnsiConsole.MarkupLine($"[yellow]RCON stop failed ({ex.Message.EscapeMarkup()}); trying Ctrl+C...[/]");
            }
        }

        // Bedrock (no RCON) and Java fallback: Ctrl+C triggers a graceful save-and-exit.
        // (Skipped inside the web host, which must keep its own console attached.)
        if (!stopped && allowCtrlC)
            stopped = ProcessUtil.TrySendCtrlC(pid, TimeSpan.FromSeconds(30));

        if (!stopped)
        {
            AnsiConsole.MarkupLine("[yellow]Graceful shutdown failed; killing the process. Recent world changes may be lost.[/]");
            ProcessUtil.Kill(pid);
            ProcessUtil.WaitForExit(pid, TimeSpan.FromSeconds(10));
        }

        instance.Pid = null;
        ConfigStore.Save(config);
        AnsiConsole.MarkupLine($"[green]Stopped[/] [bold]{instance.Name}[/].");
    }
}

public class RestartCommand : AsyncCommand<ServerNameSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ServerNameSettings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Name);
        if (await WebDelegate.TryAsync(config, instance.Name, "restart"))
            return 0;
        await StopCommand.StopAsync(config, instance);
        await StartCommand.StartAsync(config, instance);
        return 0;
    }
}

public class ListCommand : Command
{
    public override int Execute(CommandContext context)
    {
        var config = ConfigStore.Load();
        if (config.Servers.Count == 0)
        {
            AnsiConsole.MarkupLine("No servers yet. Run [bold]greg-mc create[/].");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumns("", "Name", "Type", "MC Version", "Status", "Directory");
        foreach (var server in config.Servers)
        {
            var current = server.Name.Equals(config.CurrentServer, StringComparison.OrdinalIgnoreCase) ? "[green]*[/]" : "";
            var status = ProcessUtil.IsAlive(server.Pid)
                ? $"[green]running[/] (PID {server.Pid})"
                : "[grey]stopped[/]";
            table.AddRow(current, server.Name.EscapeMarkup(), server.Type.ToString(), server.McVersion, status, $"[grey]{server.Directory.EscapeMarkup()}[/]");
        }
        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[grey]* = current server (switch with greg-mc use <name>)[/]");
        return 0;
    }
}

public class UseCommand : Command<UseCommand.Settings>
{
    public class Settings : CommandSettings
    {
        [CommandArgument(0, "<name>")]
        [Description("Server to make current")]
        public string Name { get; set; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Name);
        config.CurrentServer = instance.Name;
        ConfigStore.Save(config);
        AnsiConsole.MarkupLine($"Current server is now [bold green]{instance.Name}[/].");
        return 0;
    }
}

public class DeleteCommand : AsyncCommand<ServerNameSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ServerNameSettings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Name);

        if (!AnsiConsole.Confirm($"Delete [bold red]{instance.Name}[/] and ALL of its files (including worlds)?", defaultValue: false))
            return 0;

        if (ProcessUtil.IsAlive(instance.Pid))
            await StopCommand.StopAsync(config, instance);

        if (Directory.Exists(instance.Directory))
            Directory.Delete(instance.Directory, recursive: true);

        config.Servers.Remove(instance);
        if (instance.Name.Equals(config.CurrentServer, StringComparison.OrdinalIgnoreCase))
            config.CurrentServer = config.Servers.FirstOrDefault()?.Name;
        ConfigStore.Save(config);

        AnsiConsole.MarkupLine($"[green]Deleted[/] {instance.Name}.");
        return 0;
    }
}
