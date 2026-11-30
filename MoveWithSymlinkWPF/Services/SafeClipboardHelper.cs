using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MoveWithSymlinkWPF.Services;

/// <summary>
/// 非阻塞 Win32 剪贴板写入原语：
/// 1. 绕开 WPF Clipboard.SetText 底层 OleSetClipboard + OleFlushClipboard 二次抢锁竞态，
///    直接通过 OpenClipboard -> EmptyClipboard -> SetClipboardData(CF_UNICODETEXT) -> CloseClipboard
///    一步写入系统全局内存（应用关闭后内容仍持久保留）；
/// 2. 遇到第三方剪贴板历史/远程桌面/输入法瞬时占锁时，使用异步 Task.Delay 退避重试，
///    彻底杜绝 WPF 内置 Thread.Sleep(100) × 10 造成的 UI 线程卡顿。
/// </summary>
public static class SafeClipboardHelper
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const uint GmemZeroInit = 0x0040;

    public readonly record struct ClipboardWriteResult(bool Succeeded, string? ErrorMessage = null);

    /// <summary>
    /// 异步写入纯文本到 Windows 剪贴板（UI 线程零阻塞，内置短暂异步退避重试）。
    /// </summary>
    public static async Task<ClipboardWriteResult> TrySetTextAsync(
        string text,
        int maxAttempts = 10,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new ClipboardWriteResult(false, "复制内容为空。");
        }

        int attempts = Math.Clamp(maxAttempts, 1, 20);
        int lastWin32Error = 0;

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TrySetTextOnceWin32(text, out int win32Error))
            {
                return new ClipboardWriteResult(true);
            }

            lastWin32Error = win32Error;
            if (attempt + 1 < attempts)
            {
                int delayMs = Math.Min(15 + attempt * 15, 80);
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }
        }

        string detail = lastWin32Error != 0
            ? new Win32Exception(lastWin32Error).Message
            : "无法打开系统剪贴板";
        return new ClipboardWriteResult(false, $"剪贴板正被其他程序占用，请稍后重试（{detail}）");
    }

    private static bool TrySetTextOnceWin32(string text, out int win32Error)
    {
        win32Error = 0;
        if (!OpenClipboard(nint.Zero))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        nint hGlobal = nint.Zero;
        bool ownershipTransferred = false;
        try
        {
            if (!EmptyClipboard())
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            nuint byteCount = (nuint)((text.Length + 1) * sizeof(char));
            hGlobal = GlobalAlloc(GmemMoveable | GmemZeroInit, byteCount);
            if (hGlobal == nint.Zero)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            nint lockedPtr = GlobalLock(hGlobal);
            if (lockedPtr == nint.Zero)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, lockedPtr, text.Length);
                Marshal.WriteInt16(lockedPtr, text.Length * sizeof(char), 0);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(CfUnicodeText, hGlobal) == nint.Zero)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            // SetClipboardData 成功后由系统接管 hGlobal 内存所有权，严禁再调用 GlobalFree
            ownershipTransferred = true;
            return true;
        }
        finally
        {
            CloseClipboard();
            if (hGlobal != nint.Zero && !ownershipTransferred)
            {
                GlobalFree(hGlobal);
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);
}
