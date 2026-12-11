using System.Runtime.InteropServices;

namespace Flooxfluid;

// Only used while a full-screen saver owns its message loop, never in Settings or preview.
internal sealed class MediaKeyBlocker : IDisposable
{
    private const int LowLevelKeyboard = 13;
    private readonly KeyboardCallback callback;
    private nint hook;
    internal bool Installed => hook != 0;

    public MediaKeyBlocker()
    {
        callback = OnKey;
        hook = SetWindowsHookEx(LowLevelKeyboard, callback, GetModuleHandle(null), 0);
        if (hook == 0) DebugLog.Warning("Input", $"Media key blocker could not start (Win32 {Marshal.GetLastWin32Error()}).");
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code >= 0 && data != 0 && FluxScreenForm.IsMediaKey((Keys)Marshal.ReadInt32(data))) return 1;
        return CallNextHookEx(0, code, message, data);
    }

    public void Dispose()
    {
        if (hook == 0) return;
        UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private delegate nint KeyboardCallback(int code, nint message, nint data);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int kind, KeyboardCallback callback, nint module, uint thread);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint handle, int code, nint message, nint data);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint handle);
}
