using System.Runtime.InteropServices;

namespace LiveNite;

// Remembers the window's size, position, monitor and maximised state, the way Windows apps usually do.
// Windows keeps the restored size while maximised and moves a window back on screen if its monitor is gone.
public sealed partial class MainWindow
{
    private static string PlacementFile => Path.Combine(App.Home, "Data", "window.bin");

    private bool RestorePlacement(nint window)
    {
        try
        {
            var bytes = File.ReadAllBytes(PlacementFile);
            if (bytes.Length != Marshal.SizeOf<WindowPlacement>()) return false;
            var placement = MemoryMarshal.Read<WindowPlacement>(bytes);
            if (placement.Length != bytes.Length) return false;
            // A window closed while minimised opens as it was before minimising.
            if (placement.Show is ShowMinimized or ShowMinimizedNoActivate)
                placement.Show = (placement.Flags & RestoreToMaximized) != 0 ? ShowMaximized : ShowNormal;
            placement.Flags = 0;
            return SetWindowPlacement(window, ref placement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void SavePlacement()
    {
        try
        {
            var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id), ref placement)) return;
            var bytes = new byte[placement.Length];
            MemoryMarshal.Write(bytes, in placement);
            Directory.CreateDirectory(Path.GetDirectoryName(PlacementFile)!);
            File.WriteAllBytes(PlacementFile, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private const int ShowNormal = 1, ShowMinimized = 2, ShowMaximized = 3, ShowMinimizedNoActivate = 7, RestoreToMaximized = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length, Flags, Show;
        public int MinX, MinY, MaxX, MaxY;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(nint window, ref WindowPlacement placement);
}
