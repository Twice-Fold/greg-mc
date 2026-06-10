using System.Diagnostics;
using GregMc.Commands;

namespace GregMc;

/// <summary>
/// Owns server processes started through the web host: stdio is redirected so the GUI can
/// show the live console and send commands. Servers started from the CLI (own window) are
/// still controllable, but their console is read from logs/latest.log (Java only).
/// </summary>
public sealed class Supervisor
{
    private const int MaxBufferedLines = 4000;

    private sealed class Session
    {
        public required Process Process { get; init; }
        private readonly List<string> _lines = [];
        private long _start; // running index of _lines[0]
        private readonly Lock _lock = new();

        public void Append(string line)
        {
            lock (_lock)
            {
                _lines.Add(line);
                if (_lines.Count > MaxBufferedLines)
                {
                    var drop = _lines.Count - MaxBufferedLines;
                    _lines.RemoveRange(0, drop);
                    _start += drop;
                }
            }
        }

        public (long next, List<string> lines) Read(long since)
        {
            lock (_lock)
            {
                var from = Math.Max(0, (int)(since - _start));
                return (_start + _lines.Count, _lines.Skip(from).ToList());
            }
        }
    }

    private readonly Dictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    private Session? GetSession(string name)
    {
        lock (_lock)
            return _sessions.TryGetValue(name, out var session) && !session.Process.HasExited ? session : null;
    }

    public bool IsSupervised(string name) => GetSession(name) is not null;

    public async Task<string> StartAsync(string name)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, name);

        var psi = await Launcher.PrepareAsync(config, instance, interactive: false);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;

        var process = Process.Start(psi) ?? throw new GregError($"Failed to start {name}.");
        var session = new Session { Process = process };
        process.EnableRaisingEvents = true;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) session.Append(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) session.Append(e.Data); };
        process.Exited += (_, _) =>
        {
            session.Append($"[greg-mc] server process exited (code {process.ExitCode})");
            ClearPid(instance.Name, process.Id);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (_lock)
            _sessions[instance.Name] = session;

        instance.Pid = process.Id;
        ConfigStore.Save(config);
        return $"Started {instance.Name} (PID {process.Id}) on port {ConfigStore.GamePort}";
    }

    public async Task<string> StopAsync(string name)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, name);

        var session = GetSession(name);
        if (session is not null)
        {
            // We own stdin: "stop" works for Java and Bedrock alike.
            try
            {
                session.Process.StandardInput.WriteLine("stop");
            }
            catch (IOException)
            {
                // process died between the check and the write
            }
            if (!session.Process.WaitForExit(60_000))
            {
                session.Append("[greg-mc] graceful stop timed out; killing the process");
                session.Process.Kill(entireProcessTree: true);
                session.Process.WaitForExit(10_000);
            }
            ClearPid(instance.Name, instance.Pid ?? -1);
            return $"Stopped {instance.Name}";
        }

        if (!ProcessUtil.IsAlive(instance.Pid))
        {
            instance.Pid = null;
            ConfigStore.Save(config);
            return $"{instance.Name} is not running";
        }

        // Started outside the web host: RCON for Java, kill as a last resort.
        // No Ctrl+C here - that trick would detach the web host's own console.
        await StopCommand.StopAsync(config, instance, allowCtrlC: false);
        return $"Stopped {instance.Name}";
    }

    public async Task<string> SendCommandAsync(string name, string command)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, name);

        var session = GetSession(name);
        if (session is not null)
        {
            session.Append($"> {command}");
            session.Process.StandardInput.WriteLine(command);
            return "";
        }

        if (instance.Type.IsJava() && ProcessUtil.IsAlive(instance.Pid) && instance.RconPassword.Length > 0)
        {
            using var rcon = await RconClient.ConnectAsync("127.0.0.1", instance.RconPort, instance.RconPassword, TimeSpan.FromSeconds(5));
            return await rcon.SendCommandAsync(command);
        }

        throw new GregError(ProcessUtil.IsAlive(instance.Pid)
            ? $"{name} was started outside the web host and has no command channel. Restart it from the GUI."
            : $"{name} is not running.");
    }

    /// <summary>Console lines. live=true means an incremental supervised buffer; otherwise a log-file tail.</summary>
    public (bool live, long next, List<string> lines) ReadConsole(string name, long since)
    {
        var session = GetSession(name);
        if (session is not null)
        {
            var (next, lines) = session.Read(since);
            return (true, next, lines);
        }

        var config = ConfigStore.Load();
        var instance = ConfigStore.Require(config, name);
        return (false, 0, TailLogFile(instance));
    }

    private static List<string> TailLogFile(ServerInstance instance, int maxLines = 300)
    {
        var path = Path.Combine(instance.Directory, "logs", "latest.log");
        if (!File.Exists(path))
            return [];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new Queue<string>(maxLines);
            while (reader.ReadLine() is { } line)
            {
                if (lines.Count == maxLines)
                    lines.Dequeue();
                lines.Enqueue(line);
            }
            return [.. lines];
        }
        catch (IOException)
        {
            return [];
        }
    }

    public async Task StopAllAsync()
    {
        List<string> names;
        lock (_lock)
            names = _sessions.Keys.ToList();
        foreach (var name in names)
        {
            try
            {
                await StopAsync(name);
            }
            catch (Exception)
            {
                // best effort during shutdown
            }
        }
    }

    private static void ClearPid(string name, int pid)
    {
        var config = ConfigStore.Load();
        var instance = ConfigStore.Find(config, name);
        if (instance is not null && instance.Pid == pid)
        {
            instance.Pid = null;
            ConfigStore.Save(config);
        }
    }
}
