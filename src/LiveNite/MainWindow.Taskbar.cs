using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace LiveNite;

// Mirrors the progress bar on the taskbar icon, and keeps it moving while Fortnite is starting.
public sealed partial class MainWindow
{
    private readonly ITaskbarList3? taskbar = CreateTaskbar();
    private DispatcherQueueTimer? taskbarDelay;
    private TaskbarState taskbarState;
    private bool pickingFolder;

    private void SetupTaskbar()
    {
        // Most work finishes at once. Wait a moment so the icon does not flash.
        taskbarDelay = DispatcherQueue.CreateTimer();
        taskbarDelay.Interval = TimeSpan.FromMilliseconds(400);
        taskbarDelay.IsRepeating = false;
        taskbarDelay.Tick += (_, _) => ShowTaskbar(WantedTaskbarState());
        Gauge.RegisterPropertyChangedCallback(ProgressBar.IsIndeterminateProperty, (_, _) => UpdateTaskbar());
        Gauge.ValueChanged += (_, _) => UpdateTaskbar();
    }

    private TaskbarState WantedTaskbarState()
        => closing || pickingFolder ? TaskbarState.None
            : IsBusy ? Gauge.IsIndeterminate ? TaskbarState.Indeterminate : TaskbarState.Normal
            : session is { Loading: true } ? TaskbarState.Indeterminate
            : TaskbarState.None;

    private void UpdateTaskbar()
    {
        var wanted = WantedTaskbarState();
        if (wanted != TaskbarState.None && taskbarState == TaskbarState.None)
        {
            if (taskbarDelay is { IsRunning: false } delay) delay.Start();
            return;
        }
        taskbarDelay?.Stop();
        ShowTaskbar(wanted);
    }

    private void ShowTaskbar(TaskbarState wanted)
    {
        if (taskbar == null) return;
        var window = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        if (wanted != taskbarState) taskbar.SetProgressState(window, wanted);
        taskbarState = wanted;
        if (wanted == TaskbarState.Normal) taskbar.SetProgressValue(window, (ulong)Math.Clamp(Gauge.Value, 0, 100), 100);
    }

    // Waiting for a folder to be chosen is not loading.
    private async Task<string?> PickFolderAsync(string title, string commit)
    {
        pickingFolder = true;
        UpdateTaskbar();
        try
        {
            var picker = new FolderPicker(AppWindow.Id) { Title = title, CommitButtonText = commit };
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        finally
        {
            pickingFolder = false;
            UpdateTaskbar();
        }
    }

    private async Task<string?> PickVideoAsync()
    {
        pickingFolder = true;
        UpdateTaskbar();
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { CommitButtonText = "Use video", SuggestedStartLocation = PickerLocationId.VideosLibrary };
            foreach (var type in new[] { ".mp4", ".m4v", ".mov", ".wmv" }) picker.FileTypeFilter.Add(type);
            return (await picker.PickSingleFileAsync())?.Path;
        }
        finally
        {
            pickingFolder = false;
            UpdateTaskbar();
        }
    }

    private static ITaskbarList3? CreateTaskbar()
    {
        try
        {
            var list = (ITaskbarList3)new TaskbarList();
            return list.HrInit() >= 0 ? list : null;
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            // Windows can run without its usual taskbar.
            return null;
        }
    }

    private enum TaskbarState { None = 0, Indeterminate = 1, Normal = 2 }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarList;

    // The order of these methods is fixed by Windows.
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(nint window);
        [PreserveSig] int DeleteTab(nint window);
        [PreserveSig] int ActivateTab(nint window);
        [PreserveSig] int SetActiveAlt(nint window);
        [PreserveSig] int MarkFullscreenWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        [PreserveSig] int SetProgressValue(nint window, ulong completed, ulong total);
        [PreserveSig] int SetProgressState(nint window, TaskbarState state);
    }
}
