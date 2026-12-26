using System.Runtime.InteropServices;

namespace TacitContext.Cli.Service;

/// <summary>
/// Hides a newly allocated standalone Windows console window when `tacit serve --managed` is launched by Task Scheduler,
/// without touching interactive terminal windows that host multiple processes.
/// </summary>
internal static class WindowsConsole
{
    private const int SwHide = 0;

    public static void HideIfStandalone()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var pids = new uint[2];
            if (GetConsoleProcessList(pids, (uint)pids.Length) != 1)
                return;
            var hwnd = GetConsoleWindow();
            if (hwnd != IntPtr.Zero)
                ShowWindow(hwnd, SwHide);
        }
        catch
        {
            // Best effort only: never block service startup if console APIs are unavailable.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetConsoleProcessList([Out] uint[] lpdwProcessList, uint dwProcessCount);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
