using System.IO;

namespace MigrationCore.Services;

/// <summary>
/// 目录原子改名辅助器：针对 Windows NTFS 上杀毒软件（如 Defender）、搜索索引或资源管理器
/// 在批量写入后瞬时打开子文件句柄导致的 ERROR_ACCESS_DENIED / 共享冲突，提供短退避重试与占用进程诊断。
/// </summary>
public static class DirectoryMoveHelper
{
    private const int HResultAccessDenied = unchecked((int)0x80070005);
    private const int HResultSharingViolation = unchecked((int)0x80070020);
    private const int HResultLockViolation = unchecked((int)0x80070021);

    private static readonly int[] DefaultBackoffMs = [150, 250, 400, 600, 800, 800, 800];

    public static async Task MoveWithRetryAsync(
        string sourcePath,
        string destinationPath,
        Action? beforeAttempt = null,
        Action<string>? onRetryLog = null,
        CancellationToken cancellationToken = default,
        int maxAttempts = 8,
        int[]? backoffDelaysMs = null,
        Action<string, string>? moveAction = null,
        Func<string, CancellationToken, Task<HandleDiagnosticResult>>? diagnoseLockAsync = null)
    {
        if (maxAttempts < 1) maxAttempts = 1;
        int[] delays = backoffDelaysMs is { Length: > 0 } ? backoffDelaysMs : DefaultBackoffMs;
        Action<string, string> mover = moveAction ?? Directory.Move;
        Func<string, CancellationToken, Task<HandleDiagnosticResult>> diagnoser =
            diagnoseLockAsync ?? HandleHelper.GetProcessesLockingPathAsync;

        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            beforeAttempt?.Invoke();

            try
            {
                mover(sourcePath, destinationPath);
                return;
            }
            catch (Exception ex) when (IsTransientDirectoryLockException(ex))
            {
                if (attempt >= maxAttempts)
                {
                    throw await CreateEnrichedLockExceptionAsync(
                        sourcePath, ex, maxAttempts - 1, diagnoser, cancellationToken).ConfigureAwait(false);
                }

                int delayMs = delays[Math.Min(attempt - 1, delays.Length - 1)];
                onRetryLog?.Invoke(
                    $"目录改名遇到瞬时访问占用（{ex.Message}），{delayMs}ms 后进行第 {attempt}/{maxAttempts - 1} 次重试…");
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static bool IsTransientDirectoryLockException(Exception ex)
    {
        if (ex is UnauthorizedAccessException) return true;
        if (ex is FileNotFoundException or DirectoryNotFoundException or PathTooLongException) return false;
        if (ex is IOException ioEx)
        {
            return ioEx.HResult is HResultAccessDenied or HResultSharingViolation or HResultLockViolation;
        }
        return false;
    }

    private static async Task<Exception> CreateEnrichedLockExceptionAsync(
        string sourcePath,
        Exception original,
        int retriesPerformed,
        Func<string, CancellationToken, Task<HandleDiagnosticResult>> diagnoser,
        CancellationToken cancellationToken)
    {
        string detail = retriesPerformed > 0
            ? $"（已自动重试 {retriesPerformed} 次仍被占用）"
            : string.Empty;

        if (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                HandleDiagnosticResult diagnostic = await diagnoser(sourcePath, cancellationToken).ConfigureAwait(false);
                if (diagnostic.Status == HandleDiagnosticStatus.Found && diagnostic.Handles.Count > 0)
                {
                    string holders = string.Join("、", diagnostic.Handles
                        .Select(h => $"{h.ProcessName} (PID: {h.ProcessId})")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(5));
                    detail = retriesPerformed > 0
                        ? $"（已自动重试 {retriesPerformed} 次，检测到占用进程：{holders}）"
                        : $"（检测到占用进程：{holders}）";
                }
                else if (retriesPerformed > 0)
                {
                    detail = $"（已自动重试 {retriesPerformed} 次仍被瞬时占用，可能是杀毒软件、搜索索引或资源管理器正在扫描该目录，请稍后重试）";
                }
            }
            catch
            {
                // 诊断失败绝不掩盖原始改名异常
            }
        }

        string enrichedMessage = string.IsNullOrEmpty(detail)
            ? original.Message
            : $"{original.Message} {detail}";

        return original switch
        {
            UnauthorizedAccessException => new UnauthorizedAccessException(enrichedMessage, original),
            IOException => new IOException(enrichedMessage, original),
            _ => original
        };
    }
}
