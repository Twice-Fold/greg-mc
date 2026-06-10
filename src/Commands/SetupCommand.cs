using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace GregMc.Commands;

/// <summary>
/// Checks for required dependencies (Java for each registered server, plus default Java 21,
/// scp for mod sending) and offers to install whatever is missing.
/// </summary>
public class SetupCommand : AsyncCommand<SetupCommand.Settings>
{
    public class Settings : CommandSettings
    {
        [CommandOption("-y|--yes")]
        [Description("Install missing dependencies without prompting")]
        public bool Yes { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var config = ConfigStore.Load();
        await RunAsync(config, settings.Yes);
        config.FirstRunCompleted = true;
        ConfigStore.Save(config);
        return 0;
    }

    public static async Task RunAsync(GregConfig config, bool assumeYes)
    {
        AnsiConsole.MarkupLine("[bold]Greg-MC dependency check[/]\n");

        // Java versions needed: one per registered Java server, plus whatever the
        // latest Minecraft release requires (for servers created in the future).
        var defaultJava = await AnsiConsole.Status().StartAsync("Checking the latest Minecraft release...",
            _ => JavaManager.DefaultJavaMajorAsync());
        var requiredJavas = config.Servers
            .Where(s => s.Type.IsJava())
            .Select(s => s.JavaMajor)
            .Append(defaultJava)
            .Distinct()
            .OrderDescending()
            .ToList();

        var missing = new List<int>();
        foreach (var major in requiredJavas)
        {
            var found = JavaManager.FindJava(major);
            if (found is not null)
                AnsiConsole.MarkupLine($"  [green]ok[/]      Java {major}  [grey]({found.EscapeMarkup()})[/]");
            else
            {
                AnsiConsole.MarkupLine($"  [red]missing[/] Java {major}");
                missing.Add(major);
            }
        }

        // WinGet (used as the preferred installer).
        var winget = JavaManager.IsWinGetAvailable();
        AnsiConsole.MarkupLine(winget
            ? "  [green]ok[/]      WinGet"
            : "  [yellow]absent[/]  WinGet [grey](will fall back to direct Adoptium downloads)[/]");

        // scp for "mod send".
        var scp = ModSendCommand.FindScp();
        AnsiConsole.MarkupLine(scp is not null
            ? $"  [green]ok[/]      scp  [grey]({scp.EscapeMarkup()})[/]"
            : "  [yellow]absent[/]  scp [grey](needed for 'greg-mc mod send')[/]");

        if (scp is null)
        {
            AnsiConsole.MarkupLine("[yellow]To enable mod send, install the OpenSSH client:[/] " +
                "[grey]Settings > System > Optional Features > OpenSSH Client, or:[/]");
            AnsiConsole.MarkupLine("[grey]  Add-WindowsCapability -Online -Name OpenSSH.Client~~~~0.0.1.0  (admin PowerShell)[/]");
        }

        if (missing.Count == 0)
        {
            AnsiConsole.MarkupLine("\n[green]All required dependencies are present.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"\n[yellow]Missing Java versions: {string.Join(", ", missing)}.[/]");
        AnsiConsole.MarkupLine("[grey]Java 21 covers Minecraft 1.20.5+; Java 17 covers 1.17-1.20.4; Java 8 covers older versions.[/]");
        foreach (var major in missing)
        {
            if (assumeYes || AnsiConsole.Confirm($"Install Java {major} now?"))
                await JavaManager.EnsureJavaAsync(major, assumeYes: true);
            else
                AnsiConsole.MarkupLine($"[yellow]Skipped Java {major}.[/]");
        }
    }
}
