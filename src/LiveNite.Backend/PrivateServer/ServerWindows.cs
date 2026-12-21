using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LiveNite.Backend.PrivateServer;

// A headless host can still open a window and take focus before ShowWindowAsync
// runs. Give only the host its own desktop for the duration of the session.
// Never switch the user's desktop or forward input between the two.
[SupportedOSPlatform("windows")]
internal sealed class ServerDesktop : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
{
    public string Name { get; } = $"LiveNite-Host-{Guid.NewGuid():N}";

    private ServerDesktop() : base(true)
    {
        const uint createWindow = 0x0002;
        SetHandle(CreateDesktopW(Name, 0, 0, 0, createWindow, 0));
    }

    public static ServerDesktop? TryCreate()
    {
        var result = new ServerDesktop();
        if (!result.IsInvalid) return result;
        result.Dispose();
        return null;
    }

    protected override bool ReleaseHandle() => CloseDesktop(handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);
}

// Fallback for systems where Windows denies desktop creation.
// Unreal can create a game window even with -nullrhi. Only hide windows of our
// server process. There is no separate control panel or input forwarding.
[SupportedOSPlatform("windows")]
internal sealed class ServerWindows(int processId)
{
    public void Hide() => EnumWindows((window, _) =>
    {
        GetWindowThreadProcessId(window, out int owner);
        if (owner == processId && IsWindowVisible(window))
            ShowWindowAsync(window, 0);
        return true;
    }, 0);

    private delegate bool WindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
}
