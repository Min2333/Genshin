using System;
using System.Runtime.InteropServices;

// Only DPI setup, visibility and ownership of a requested capture source.
internal static class WindowSupport {
 [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
 [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
 public static int ProcessId(IntPtr window){uint process;GetWindowThreadProcessId(window,out process);return (int)process;}
#if VERIFY
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
#endif
}
