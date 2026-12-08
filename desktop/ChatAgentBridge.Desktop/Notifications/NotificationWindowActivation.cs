using System.Runtime.InteropServices;

namespace ChatAgentBridge_Desktop.Notifications;

internal static class NotificationWindowActivation
{
    public static void Present()
    {
        // The owner route restores/activates its WinUI window first. Request normal
        // Windows foreground activation; if denied, signal via the taskbar instead
        // of moving focus with input injection or changing topmost state.
        if (App.Window is not { } window || !window.AppWindow.IsVisible) return;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (handle == 0 || GetForegroundWindow() == handle || SetForegroundWindow(handle) ||
            GetForegroundWindow() == handle) return;

        var flash = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = 0x00000002, // FLASHW_TRAY
            Count = 3
        };
        FlashWindowEx(ref flash);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo flash);
}
