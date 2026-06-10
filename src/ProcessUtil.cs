using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GregMc;

public static partial class ProcessUtil
{
    public static bool IsAlive(int? pid)
    {
        if (pid is null)
            return false;
        try
        {
            return !Process.GetProcessById(pid.Value).HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            return Process.GetProcessById(pid).WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException)
        {
            return true; // already gone
        }
    }

    public static void Kill(int pid)
    {
        try
        {
            Process.GetProcessById(pid).Kill(entireProcessTree: true);
        }
        catch (ArgumentException)
        {
            // already exited
        }
    }

    /// <summary>
    /// Attempt a graceful shutdown by attaching to the target's console and sending Ctrl+C
    /// (Bedrock and Java dedicated servers both save and exit on Ctrl+C). Detaches our own
    /// console to do so, so call this only when the CLI is about to finish its work.
    /// </summary>
    public static bool TrySendCtrlC(int pid, TimeSpan waitForExit)
    {
        try
        {
            FreeConsole();
            if (!AttachConsole((uint)pid))
                return false;
            // Ignore the Ctrl+C in our own process; it is broadcast to everything on the console.
            SetConsoleCtrlHandler(IntPtr.Zero, add: true);
            GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0);

            var exited = WaitForExit(pid, waitForExit);
            FreeConsole();
            return exited;
        }
        catch
        {
            return false;
        }
    }

    private const uint CTRL_C_EVENT = 0;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(IntPtr handlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool add);
}
