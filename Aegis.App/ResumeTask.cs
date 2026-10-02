using System.Diagnostics;

namespace Aegis.App;

/// <summary>
/// REQ-1: keep Marvin available after the PC wakes from sleep. The HKCU Run key (TASK-25)
/// only fires at sign-in, never on resume — so a process that died before sleep would stay
/// dead until the next login. This registers a Task Scheduler task triggered on the
/// system-resume event that re-launches Aegis.exe with --minimized.
///
/// "Ensure running", not "relaunch": single-instance makes the resume launch idempotent —
/// if Marvin is already up, the new process exits silently (no window re-pop, no startup
/// routines, because the --minimized ensure-launch returns before any of that). Only when
/// Marvin is actually gone does it come back, minimized and quiet.
///
/// Created as a current-user task that runs only while logged on, so no elevation is needed.
/// </summary>
internal static class ResumeTask
{
    private const string TaskName = "Marvin Resume";

    public static void Register()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;

        // ONEVENT on System / Microsoft-Windows-Power-Troubleshooter / EventID 107 =
        // "the system has resumed from sleep". /IT = run only when the user is logged on.
        Run(
            "/Create", "/F",
            "/TN", TaskName,
            "/TR", $"\"{exe}\" --minimized",
            "/SC", "ONEVENT",
            "/EC", "System",
            "/MO", "*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=107]]",
            "/IT");
    }

    public static void Unregister() => Run("/Delete", "/F", "/TN", TaskName);

    public static bool Exists() => Run("/Query", "/TN", TaskName) == 0;

    private static int Run(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a); // ArgumentList quotes each correctly
            using var p = Process.Start(psi);
            if (p is null) return -1;
            if (!p.WaitForExit(8000)) return -1;
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
