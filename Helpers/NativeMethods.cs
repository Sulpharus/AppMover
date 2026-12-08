using System.Runtime.InteropServices;

namespace AppMover.Helpers;

/// <summary>Thin P/Invoke wrappers used by the custom title bar.</summary>
internal static class NativeMethods
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags,
        int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint TPM_LEFTBUTTON = 0x0000;
    private const uint TPM_RETURNCMD  = 0x0100;
    private const uint WM_SYSCOMMAND  = 0x0112;

    /// <summary>Displays the system window menu at the given screen coordinates.</summary>
    public static void ShowSystemMenu(IntPtr hwnd, int x, int y)
    {
        var menu = GetSystemMenu(hwnd, false);
        if (menu == IntPtr.Zero) return;

        int cmd = TrackPopupMenu(menu, TPM_LEFTBUTTON | TPM_RETURNCMD, x, y, 0, hwnd, IntPtr.Zero);
        if (cmd != 0)
            PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)cmd, IntPtr.Zero);
    }
}
