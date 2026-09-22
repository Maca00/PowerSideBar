using System;
using System.Runtime.InteropServices;
using PowerSideBar.Interop;
using PowerSideBar.Services;
using Velopack;

namespace PowerSideBar;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Before any HWND / WinForms / WPF init — otherwise 125% monitors reserve the
        // wrong AppBar thickness (gap between tab and maximized windows).
        try
        {
            NativeMethods.SetProcessDpiAwarenessContext(
                NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Older Windows — fall back to csproj ApplicationHighDpiMode.
        }

        // Must run before WPF so install/update hooks exit quickly.
        VelopackApp.Build().Run();

        // Default to English before loading config (SyncBuiltInShortcuts uses Loc.T).
        Loc.SetLanguage(Loc.English);
        var config = ConfigService.Load();
        Loc.SetLanguage(config.Language);

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
