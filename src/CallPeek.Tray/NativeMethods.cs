using System.Runtime.InteropServices;

namespace CallPeek.Tray;

/// <summary>
/// The only two Win32 calls CallPeek makes. Classic DllImport is used rather than
/// LibraryImport so the project does not have to enable unsafe code for two P/Invokes.
/// </summary>
internal static class NativeMethods
{
    /// <summary>Releases a GDI icon handle produced by Bitmap.GetHicon.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>
    /// Shows a window without stealing keyboard focus — the banner must never
    /// interrupt what someone is typing.
    /// </summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    internal const int SW_SHOWNOACTIVATE = 4;
}
