using System.ComponentModel;
using System.Runtime.InteropServices;

namespace CodexLimitsWidget;

// Keep this utility's own windows out of the taskbar and the Alt+Tab switcher.
internal static class AuxiliaryWindowPolicy
{
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const long WsExAppWindow = 0x40000;

    internal static bool IsToolWindow(nint handle) => handle != 0 &&
        (ReadStyle(handle) & WsExToolWindow) != 0 && (ReadStyle(handle) & WsExAppWindow) == 0;

    internal static void Apply(nint handle)
    {
        if (handle == 0) return;
        GetWindowThreadProcessId(handle, out var pid);
        if (pid != Environment.ProcessId) throw new InvalidOperationException("Only this widget's own HWND may be changed.");
        var current = ReadStyle(handle);
        var updated = (current | WsExToolWindow) & ~WsExAppWindow;
        if (updated == current) return;
        Marshal.SetLastPInvokeError(0);
        var previous = IntPtr.Size == 8 ? SetWindowLongPtrW(handle, GwlExStyle, new nint(updated))
            : new nint(SetWindowLongW(handle, GwlExStyle, unchecked((int)updated)));
        var error = Marshal.GetLastWin32Error();
        if (previous == 0 && error != 0) throw new Win32Exception(error);
        // Commit cached frame data without changing position, activation, size or z-order.
        if (!SetWindowPos(handle, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020 | 0x0200))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static long ReadStyle(nint handle) => IntPtr.Size == 8 ? GetWindowLongPtrW(handle, GwlExStyle).ToInt64()
        : unchecked((uint)GetWindowLongW(handle, GwlExStyle));
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowLongW(nint window, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
