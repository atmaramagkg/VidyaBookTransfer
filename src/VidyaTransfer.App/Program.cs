using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using VidyaTransfer.Core;

namespace VidyaTransfer.App;

internal static class Program
{
    private const int SwHide = 0;

    [STAThread]
    public static int Main(string[] args)
    {
        // Any argument except "gui" is command-line mode.
        if (args.Length > 0 && !string.Equals(args[0], "gui", StringComparison.OrdinalIgnoreCase))
            return RunCommandLine(args);

        HideOwnedConsoleWindow();

        var application = new System.Windows.Application
        {
            ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose,
        };
        return application.Run(new MainWindow());
    }

    private static int RunCommandLine(string[] args)
    {
        // The executable is a console app, so list/export/import behave like a normal CLI tool.
        // Use an explicit UTF-8 writer so redirected output is stable regardless of the
        // console code page.
        var stdout = OpenStandardStream(Console.OpenStandardOutput, Console.Out);
        var stderr = OpenStandardStream(Console.OpenStandardError, Console.Error);
        try
        {
            return CommandLine.Run(args, stdout, stderr);
        }
        finally
        {
            stdout.Flush();
            stderr.Flush();
        }
    }

    private static TextWriter OpenStandardStream(Func<Stream> open, TextWriter fallback)
    {
        try
        {
            return new StreamWriter(open(), new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// When the app was started from Explorer (double-click), Windows creates a console for this
    /// console-subsystem process. Hide it, but leave a console alone when it belongs to the shell
    /// that launched us.
    /// </summary>
    private static void HideOwnedConsoleWindow()
    {
        var window = GetConsoleWindow();
        if (window == IntPtr.Zero)
            return;

        var processes = new uint[4];
        var count = GetConsoleProcessList(processes, (uint)processes.Length);
        if (count <= 1)
            ShowWindow(window, SwHide);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
}
