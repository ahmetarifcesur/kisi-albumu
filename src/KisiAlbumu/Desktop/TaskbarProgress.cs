using System.Runtime.InteropServices;

namespace KisiAlbumu.Desktop;

/// <summary>
/// Görev çubuğundaki uygulama simgesinde ilerleme çubuğu (Windows'un ITaskbarList3 arayüzü).
/// Tarama ya da yedekleme sürerken pencere küçültülmüş olsa bile ne kadarının bittiği görünür.
/// </summary>
internal sealed class TaskbarProgress
{
    public enum State { None = 0, Indeterminate = 1, Normal = 2, Error = 4, Paused = 8 }

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        // ITaskbarList2
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        // ITaskbarList3 (yalnızca kullandıklarımız; sıra önemli)
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, State state);
    }

    [ComImport, Guid("56fdf344-fd6d-11d0-958a-006097c9a090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarList;

    private readonly ITaskbarList3? _taskbar;

    public TaskbarProgress()
    {
        try
        {
            _taskbar = (ITaskbarList3)new TaskbarList();
            _taskbar.HrInit();
        }
        catch { _taskbar = null; } // desteklenmiyorsa sessizce vazgeç; yalnızca görsel bir kolaylık
    }

    public void Set(IntPtr hwnd, State state, long done = 0, long total = 0)
    {
        if (_taskbar is null || hwnd == IntPtr.Zero) return;
        try
        {
            _taskbar.SetProgressState(hwnd, state);
            if (state is State.Normal or State.Error && total > 0)
                _taskbar.SetProgressValue(hwnd, (ulong)Math.Max(0, done), (ulong)total);
        }
        catch { }
    }
}
