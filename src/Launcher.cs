using System.Diagnostics;
using System.Text.Json;
using Spectre.Console;

namespace GregMc;

/// <summary>
/// Pre-start checks shared by the CLI and the web host: single-port enforcement,
/// server-port migration, and Java resolution.
/// </summary>
public static class Launcher
{
    /// <summary>
    /// Validate that this instance may start and build its launch info.
    /// When <paramref name="interactive"/> is false (web host), missing Java is an error
    /// instead of an install prompt.
    /// </summary>
    public static async Task<ProcessStartInfo> PrepareAsync(GregConfig config, ServerInstance instance, bool interactive)
    {
        if (ProcessUtil.IsAlive(instance.Pid))
            throw new GregError($"[bold]{instance.Name}[/] is already running (PID {instance.Pid}).");

        // Everything shares the single forwarded port, so only one server can run at a time.
        var other = config.Servers.FirstOrDefault(s =>
            !s.Name.Equals(instance.Name, StringComparison.OrdinalIgnoreCase) && ProcessUtil.IsAlive(s.Pid));
        if (other is not null)
            throw new GregError(
                $"[bold]{other.Name}[/] is already running, and all servers share the forwarded port {ConfigStore.GamePort}. " +
                $"Stop it first: [bold]greg-mc stop {other.Name}[/]");

        EnsureSharedPort(instance);

        string? javaExe = null;
        if (instance.Type.IsJava())
        {
            javaExe = interactive
                ? await JavaManager.EnsureJavaAsync(instance.JavaMajor)
                : JavaManager.FindJava(instance.JavaMajor)
                    ?? throw new GregError($"Java {instance.JavaMajor} is not installed. Run [bold]greg-mc setup[/] on the host.");
        }

        return ServerInstaller.BuildLaunchInfo(instance, javaExe);
    }

    /// <summary>Force server-port to the shared forwarded port (covers pre-existing instances too).</summary>
    public static void EnsureSharedPort(ServerInstance instance)
    {
        if (!File.Exists(instance.PropertiesPath))
            return;
        var props = new PropertiesFile(instance.PropertiesPath);
        if (props.Get("server-port") != ConfigStore.GamePort.ToString())
        {
            props.Set("server-port", ConfigStore.GamePort.ToString());
            props.Save();
        }
    }
}

/// <summary>
/// Lets CLI commands hand start/stop/restart over to a running "greg-mc web" host, so the
/// server's console is captured and visible in the web GUI.
/// </summary>
public static class WebDelegate
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(90) };

    /// <summary>
    /// Try to run the action through the web host. Returns false if no web host is reachable
    /// (caller should act directly); throws GregError if the host rejected the action.
    /// </summary>
    public static async Task<bool> TryAsync(GregConfig config, string serverName, string action)
    {
        if (config.WebPort <= 0 || !ProcessUtil.IsAlive(config.WebPid))
            return false;

        string body;
        System.Net.HttpStatusCode status;
        try
        {
            var url = $"http://127.0.0.1:{config.WebPort}/api/servers/{Uri.EscapeDataString(serverName)}/{action}";
            using var response = await Client.PostAsync(url, null);
            body = await response.Content.ReadAsStringAsync();
            status = response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false; // web host not actually reachable; act directly
        }

        string? Field(string name)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if ((int)status >= 400)
            throw new GregError((Field("error") ?? $"web host returned {(int)status}").EscapeMarkup());

        var message = Field("message") ?? "done";
        AnsiConsole.MarkupLine($"[green]{message.EscapeMarkup()}[/] [grey](via the web host - console visible in the GUI)[/]");
        return true;
    }
}
