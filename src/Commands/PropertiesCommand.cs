using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace GregMc.Commands;

public class PropertiesCommand : Command<PropertiesCommand.Settings>
{
    public class Settings : CommandSettings
    {
        [CommandArgument(0, "[name]")]
        [Description("Server name (defaults to the current server)")]
        public string? Name { get; set; }

        [CommandOption("--set <KEY=VALUE>")]
        [Description("Set a property non-interactively (repeatable), e.g. --set max-players=10")]
        public string[] Sets { get; set; } = [];

        [CommandOption("--get <KEY>")]
        [Description("Print a single property value")]
        public string? Get { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, settings.Name);

        if (!File.Exists(instance.PropertiesPath))
            throw new GregError(
                $"No server.properties yet for [bold]{instance.Name}[/]. Start the server once to generate it.");

        var props = new PropertiesFile(instance.PropertiesPath);

        if (settings.Get is not null)
        {
            var value = props.Get(settings.Get);
            if (value is null)
            {
                AnsiConsole.MarkupLine($"[yellow]{settings.Get.EscapeMarkup()} is not set.[/]");
                return 1;
            }
            AnsiConsole.WriteLine(value);
            return 0;
        }

        if (settings.Sets.Length > 0)
        {
            foreach (var pair in settings.Sets)
            {
                var idx = pair.IndexOf('=');
                if (idx <= 0)
                    throw new GregError($"--set expects KEY=VALUE, got [bold]{pair.EscapeMarkup()}[/].");
                props.Set(pair[..idx].Trim(), pair[(idx + 1)..]);
                AnsiConsole.MarkupLine($"[green]{pair[..idx].Trim().EscapeMarkup()}[/] = {pair[(idx + 1)..].EscapeMarkup()}");
            }
            props.Save();
            NoteRestartIfRunning(instance);
            return 0;
        }

        // Interactive editor: pick a key, edit its value, repeat, then save.
        var dirty = false;
        while (true)
        {
            const string saveExit = "[ Save & exit ]";
            const string discardExit = "[ Exit without saving ]";

            var keys = props.Entries().Select(e => e.Key).ToList();
            var choice = AnsiConsole.Prompt(new SelectionPrompt<string>()
                .Title($"server.properties for [green]{instance.Name}[/] — pick a key to edit:")
                .PageSize(18)
                .EnableSearch()
                .AddChoices([saveExit, discardExit, .. keys]));

            if (choice == saveExit)
            {
                if (dirty)
                {
                    props.Save();
                    AnsiConsole.MarkupLine("[green]Saved.[/]");
                    NoteRestartIfRunning(instance);
                }
                return 0;
            }
            if (choice == discardExit)
            {
                if (dirty)
                    AnsiConsole.MarkupLine("[yellow]Changes discarded.[/]");
                return 0;
            }

            var current = props.Get(choice) ?? "";
            var newValue = AnsiConsole.Prompt(new TextPrompt<string>($"[green]{choice.EscapeMarkup()}[/] =")
                .DefaultValue(current)
                .AllowEmpty());
            if (newValue != current)
            {
                props.Set(choice, newValue);
                dirty = true;
            }
        }
    }

    private static void NoteRestartIfRunning(ServerInstance instance)
    {
        if (ProcessUtil.IsAlive(instance.Pid))
            AnsiConsole.MarkupLine($"[yellow]{instance.Name} is running; restart it for changes to take effect.[/]");
    }
}
