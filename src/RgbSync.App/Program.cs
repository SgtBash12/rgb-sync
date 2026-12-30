using System;
using System.Runtime.CompilerServices;

namespace RgbSync.App;

/// <summary>
/// The start of the program. Setup with administrator rights is handled before the window system loads: that part comes
/// with Windows libraries that are unpacked to the user's own Temp folder, where any program could have changed them.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Elevated.Handle(args) is { } exitCode) return exitCode;
        return RunApp();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
