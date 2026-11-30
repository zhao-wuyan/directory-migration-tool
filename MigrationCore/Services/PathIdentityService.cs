using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Models;

namespace MigrationCore.Services;

public sealed class PathIdentityService
{
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());
    private static readonly SearchValues<char> DosPortDigits = SearchValues.Create("0123456789¹²³");

    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.Contains('/') || path.Length > 32760)
            throw new IOException($"需要本地绝对 DOS 路径：{path}");

        string result = path.Length == 3 ? path : path.TrimEnd('\\');
        if (result.Length == 3) return result;

        ReadOnlySpan<char> remaining = result.AsSpan(3);
        while (true)
        {
            int sep = remaining.IndexOf('\\');
            ReadOnlySpan<char> component = sep >= 0 ? remaining[..sep] : remaining;
            ValidatePathComponent(component, path);
            if (sep < 0) break;
            remaining = remaining[(sep + 1)..];
        }

        return result;
    }

    private static void ValidatePathComponent(ReadOnlySpan<char> component, string fullPath)
    {
        if (component.IsEmpty
            || component.IsWhiteSpace()
            || component.SequenceEqual(".")
            || component.SequenceEqual("..")
            || component[^1] == '.'
            || component[^1] == ' '
            || component.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            throw new IOException($"无效路径分量：{fullPath}");
        }

        int dot = component.IndexOf('.');
        ReadOnlySpan<char> stem = dot >= 0 ? component[..dot] : component;
        if (IsReservedDosDeviceName(stem))
        {
            throw new IOException($"保留的 DOS 名称：{fullPath}");
        }
    }

    private static bool IsReservedDosDeviceName(ReadOnlySpan<char> stem) =>
        stem.Length switch
        {
            3 => stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase),
            4 => (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                  || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                 && DosPortDigits.Contains(stem[3]),
            6 => stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase),
            7 => stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase),
            _ => false
        };

    public static bool IsWithin(string path, string root)
    {
        path = Normalize(path);
        root = Normalize(root);
        return IsWithinNormalized(path, root);
    }

    /// <summary>
    /// 零分配前缀包含判断（要求调用方保证入参均已通过 Normalize 规范化），用于高频文件过滤热路径。
    /// </summary>
    internal static bool IsWithinNormalized(string normalizedPath, string normalizedRoot)
    {
        if (normalizedPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)) return true;
        int rootLen = normalizedRoot.Length;
        if (rootLen == 0) return false;
        if (normalizedRoot[^1] == '\\')
        {
            return normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
        }

        return normalizedPath.Length > rootLen
            && normalizedPath[rootLen] == '\\'
            && normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    public DirectoryIdentity ReadDirectory(string path, bool followLink)
    {
        DirectoryIdentity identity = ReadEntry(path, followLink);
        if (!identity.IsDirectory) throw new IOException($"不是目录：{path}");
        return identity;
    }

    public DirectoryIdentity ReadEntry(string path, bool followLink = false) =>
        ReadEntryWithLinkCount(path, followLink).Identity;

    public (DirectoryIdentity Identity, uint LinkCount) ReadEntryWithLinkCount(string path, bool followLink = false)
    {
        path = Normalize(path);
        for (int end = 3; end < path.Length;)
        {
            DirectoryIdentity parent = ReadNative(path[..end], false);
            if (!parent.IsDirectory || parent.IsReparsePoint) throw new IOException($"未知重解析祖先：{path[..end]}");
            int next = path.IndexOf('\\', end + 1);
            if (next < 0) break;
            end = next;
        }
        return ReadNativeWithLinkCount(path, followLink);
    }

    public void RequireSame(string path, DirectoryIdentity? expected, bool followLink = false)
    {
        if (expected is null || ReadEntry(path, followLink) != expected)
            throw new IOException($"路径身份不符：{path}");
    }

    public DirectoryIdentity? ReadIfExists(string path)
    {
        try { return ReadEntry(path); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { return null; }
    }

    /// <summary>
    /// 仅读取单个路径自身身份（不重复向上遍历盘符祖先链）。
    /// 仅供调用方已确认父目录非重解析点且位于预期卷时复用，避免批量核验时重复触发数十万次祖先 CreateFileW。
    /// </summary>
    public DirectoryIdentity? ReadDirectIfExists(string path, bool followLink = false)
    {
        path = Normalize(path);
        try { return ReadNative(path, followLink); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { return null; }
    }

    /// <summary>
    /// 单次句柄读取单个路径自身身份、链接数、属性、逻辑大小与写入时间（不重复遍历祖先链）。
    /// 仅在调用方已核验根目录及全部已展开父目录为非重解析普通目录时使用；若对象为重解析点或卷序列号变化则自动回退读取完整卷 GUID。
    /// </summary>
    internal (DirectoryIdentity Identity, uint LinkCount, FileAttributes Attributes, long Length, DateTime LastWriteTimeUtc)
        ReadDirectMetadataWithLinkCount(
            string path,
            string expectedVolumeGuid,
            uint expectedVolumeSerial,
            bool followLink = false)
    {
        path = Normalize(path);
        using SafeFileHandle handle = CreateFileW(@"\\?\" + path, 0, 7, IntPtr.Zero, 3,
            0x02000000U | (followLink ? 0U : 0x00200000U), IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"读取对象身份失败：{path}");
        return ReadMetadataFromHandle(handle, path, expectedVolumeGuid, expectedVolumeSerial, followLink);
    }

    /// <summary>
    /// 直接从已打开的对象句柄读取身份、链接数、属性、逻辑大小与写入时间（零额外 CreateFileW / 祖先链遍历）。
    /// 用于已持锁句柄的 TOCTOU 复核，既更快又避免二次按路径重开句柄。
    /// </summary>
    internal (DirectoryIdentity Identity, uint LinkCount, FileAttributes Attributes, long Length, DateTime LastWriteTimeUtc)
        ReadMetadataFromHandle(
            SafeFileHandle handle,
            string path,
            string expectedVolumeGuid,
            uint expectedVolumeSerial,
            bool followLink = false)
    {
        if (!GetFileInformationByHandle(handle, out FileInformation info))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"读取文件 ID 失败：{path}");

        bool isReparse = (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0;
        bool isDirectory = (info.Attributes & (uint)FileAttributes.Directory) != 0;
        string volumeGuid;
        if (!followLink && !isReparse && info.VolumeSerialNumber == expectedVolumeSerial && !string.IsNullOrEmpty(expectedVolumeGuid))
        {
            volumeGuid = expectedVolumeGuid;
        }
        else
        {
            volumeGuid = ReadVolumeGuidFromHandle(handle, path);
        }

        var identity = new DirectoryIdentity(
            volumeGuid,
            info.VolumeSerialNumber,
            ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow,
            isReparse,
            isDirectory);
        long length = isDirectory ? 0 : ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        long fileTime = ((long)info.LastWriteTime.dwHighDateTime << 32) | (uint)info.LastWriteTime.dwLowDateTime;
        DateTime lastWriteUtc = DateTime.FromFileTimeUtc(fileTime);
        return (identity, Math.Max(1u, info.NumberOfLinks), (FileAttributes)info.Attributes, length, lastWriteUtc);
    }

    internal void RequireSameDirect(string path, DirectoryIdentity expected, string expectedVolumeGuid, uint expectedVolumeSerial)
    {
        var (actual, _, _, _, _) = ReadDirectMetadataWithLinkCount(path, expectedVolumeGuid, expectedVolumeSerial, followLink: false);
        if (actual != expected)
            throw new IOException($"路径身份不符：{path}");
    }

    private static string ReadVolumeGuidFromHandle(SafeFileHandle handle, string path)
    {
        var name = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1);
        if (length >= name.Capacity)
        {
            name = new StringBuilder(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1);
        }
        if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"读取最终卷路径失败：{path}");
        string final = name.ToString();
        const int rootLength = 49;
        if (length >= name.Capacity || final.Length < rootLength || !final.StartsWith(@"\\?\Volume{", StringComparison.Ordinal)
            || final[47] != '}' || final[48] != '\\' || !Guid.TryParseExact(final.AsSpan(11, 36), "D", out Guid volume) || volume == Guid.Empty)
            throw new IOException($"无法核对本地卷 GUID：{path}");
        return final[..rootLength].ToUpperInvariant();
    }

    /// <summary>
    /// 单次句柄读取文件自身身份、大小与修改时间（不重复遍历祖先链），用于极小目录或批量目录枚举回退探测。
    /// </summary>
    internal bool TryReadDirectFileMetadata(
        string path,
        out DirectoryIdentity? identity,
        out long length,
        out long lastWriteUtcTicks)
    {
        identity = null;
        length = 0;
        lastWriteUtcTicks = 0;
        try
        {
            path = Normalize(path);
            using SafeFileHandle handle = CreateFileW(@"\\?\" + path, 0, 7, IntPtr.Zero, 3,
                0x02000000U | 0x00200000U, IntPtr.Zero);
            if (handle.IsInvalid) return false;
            if (!GetFileInformationByHandle(handle, out FileInformation info)) return false;

            var name = new StringBuilder(512);
            uint nameLen = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1);
            if (nameLen >= name.Capacity)
            {
                name = new StringBuilder(checked((int)nameLen + 1));
                nameLen = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1);
            }
            if (nameLen == 0) return false;

            string final = name.ToString();
            const int rootLength = 49;
            if (nameLen >= name.Capacity || final.Length < rootLength || !final.StartsWith(@"\\?\Volume{", StringComparison.Ordinal)
                || final[47] != '}' || final[48] != '\\' || !Guid.TryParseExact(final.AsSpan(11, 36), "D", out Guid volume) || volume == Guid.Empty)
            {
                return false;
            }

            identity = new DirectoryIdentity(
                final[..rootLength].ToUpperInvariant(),
                info.VolumeSerialNumber,
                ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow,
                (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0,
                (info.Attributes & (uint)FileAttributes.Directory) != 0);
            length = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
            long fileTime = ((long)info.LastWriteTime.dwHighDateTime << 32) | (uint)info.LastWriteTime.dwLowDateTime;
            lastWriteUtcTicks = fileTime > 0 ? DateTime.FromFileTimeUtc(fileTime).Ticks : 0;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void RequireMissing(string path)
    {
        if (ReadIfExists(path) is not null) throw new IOException($"路径已存在，不得覆盖：{path}");
    }

    public void EnsureOrdinaryDirectory(string path)
    {
        path = Normalize(path);
        if (path.Length > 3)
        {
            string parent = Path.GetDirectoryName(path)!;
            EnsureOrdinaryDirectory(parent);
            if (ReadIfExists(path) is null) Directory.CreateDirectory(path);
        }
        DirectoryIdentity identity = ReadDirectory(path, false);
        if (identity.IsReparsePoint) throw new IOException($"状态目录不能是重解析点：{path}");
    }

    private static DirectoryIdentity ReadNative(string path, bool followLink) =>
        ReadNativeWithLinkCount(path, followLink).Identity;

    private static (DirectoryIdentity Identity, uint LinkCount) ReadNativeWithLinkCount(string path, bool followLink)
    {
        using SafeFileHandle handle = CreateFileW(@"\\?\" + path, 0, 7, IntPtr.Zero, 3,
            0x02000000U | (followLink ? 0U : 0x00200000U), IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"读取对象身份失败：{path}");
        if (!GetFileInformationByHandle(handle, out FileInformation info))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"读取文件 ID 失败：{path}");
        var name = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1);
        if (length >= name.Capacity)
        {
            name = new StringBuilder(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1);
        }
        if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"读取最终卷路径失败：{path}");
        string final = name.ToString();
        const int rootLength = 49;
        if (length >= name.Capacity || final.Length < rootLength || !final.StartsWith(@"\\?\Volume{", StringComparison.Ordinal)
            || final[47] != '}' || final[48] != '\\' || !Guid.TryParseExact(final.AsSpan(11, 36), "D", out Guid volume) || volume == Guid.Empty)
            throw new IOException($"无法核对本地卷 GUID：{path}");
        var identity = new DirectoryIdentity(final[..rootLength].ToUpperInvariant(), info.VolumeSerialNumber,
            ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow,
            (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0,
            (info.Attributes & (uint)FileAttributes.Directory) != 0);
        return (identity, Math.Max(1u, info.NumberOfLinks));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder name, uint capacity, uint flags);
}
