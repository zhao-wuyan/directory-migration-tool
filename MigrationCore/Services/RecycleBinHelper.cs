using System.IO;
using System.Runtime.InteropServices;
using MigrationCore.Models;
using static MigrationCore.Services.ShellRecycleInterop;

namespace MigrationCore.Services;

/// <summary>
/// 全项目唯一的 Shell 回收站 COM（IFileOperation）封装：
/// 严禁静默降级为永久删除，必须收到回收站创建项凭证且核实原路径消失才记为已回收。
/// 提供「冻结清单目录回收」（备份管理）与「分批文件回收」（垃圾清理）两种入口。
/// </summary>
public static class RecycleBinHelper
{
    private const int BatchRecycleChunkSize = 64;
    private static readonly Guid FileOperationClsid = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private const uint RecycleFlags = 0x00080000 | 0x00100000 | 0x00000004 | 0x00000010 | 0x00000200 | 0x00000400; // FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD | FOF_NO_UI

    // SDK 约定 psiNewlyCreated 非空才是回收站项目证据；仅在回收授权仍有效且无证据的“未处理”状态下延后判定。
    private static bool IsNonterminalDeleteHandoff(uint flags, int result, IntPtr created)
        => (flags & RecycleIfPossible) != 0 && created == IntPtr.Zero && result == CopyEngineNotHandled;

    public static BackupDeletionResult MoveDirectoryToRecycleBin(Guid requestId, Guid transactionId,
        string directoryPath, FileManifest manifest)
    {
        BackupDeletionResult? result = null;
        var sink = new RecycleProgressSink(directoryPath, manifest);
        // IFileOperation 及所有 RCW 只在这个 STA 中创建、调用和释放。
        var thread = new Thread(() =>
        {
            bool initialized = false;
            try
            {
                Check(CoInitializeEx(IntPtr.Zero, 2)); // COINIT_APARTMENTTHREADED
                initialized = true;
                sink.ValidateInitial();
                RunShell(sink);
            }
            catch (Exception ex) { sink.RecordError(ex.Message); }
            finally
            {
                try { result = sink.CreateResult(requestId, transactionId); }
                finally { if (initialized) CoUninitialize(); }
            }
        });
        try
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        catch (Exception ex)
        {
            sink.RecordError(ex.Message);
            return sink.CreateResult(requestId, transactionId);
        }
        return result!;
    }

    /// <summary>
    /// 分批将已复核的清理文件移入系统回收站（每批复用同一 IFileOperation 提交，大幅减少 Shell COM 往返）；
    /// 任意文件被 Shell 判定不可回收时在 PreDeleteItem 立即中止，绝不降级永久删除，并对该批剩余文件自动回退逐项隔离执行。
    /// </summary>
    internal static (int RecycledCount, int FailedCount, long RecycledBytes, string[] Details) RecycleFilesBatchedNoPermanentFallback(
        IReadOnlyList<(string FullPath, long SizeBytes, bool IsDirectory, ulong FileId)> files,
        CancellationToken ct,
        IProgress<(int Done, int Total, long RecycledBytes)>? progress = null)
    {
        int recycled = 0;
        int failed = 0;
        long bytes = 0;
        int processed = 0;
        int totalFiles = files.Count;
        long lastTick = Environment.TickCount64;
        var details = new List<string>();

        if (totalFiles == 0)
        {
            return (0, 0, 0L, []);
        }

        void ReportProgressIfDue(bool force = false)
        {
            if (progress is null) return;
            long nowTick = Environment.TickCount64;
            if (force || processed >= totalFiles || processed % 16 == 0 || nowTick - lastTick >= 80)
            {
                lastTick = nowTick;
                progress.Report((Math.Min(processed, totalFiles), totalFiles, bytes));
            }
        }

        var thread = new Thread(() =>
        {
            bool comInit = false;
            try
            {
                Check(CoInitializeEx(IntPtr.Zero, 2)); // COINIT_APARTMENTTHREADED
                comInit = true;

                Type opType = Type.GetTypeFromCLSID(FileOperationClsid, true)!;
                Guid shellItemIid = typeof(IShellItem).GUID;

                for (int offset = 0; offset < totalFiles;)
                {
                    if (ct.IsCancellationRequested) break;

                    int chunkSize = Math.Min(BatchRecycleChunkSize, totalFiles - offset);
                    if (chunkSize == 1)
                    {
                        RecycleSingleItem(opType, shellItemIid, files[offset], ref recycled, ref failed, ref bytes, details);
                        processed++;
                        offset++;
                        ReportProgressIfDue();
                        continue;
                    }

                    // 尝试单次 IFileOperation 批量提交整批 64 项
                    var queued = new List<(string FullPath, long SizeBytes, bool IsDirectory, ulong FileId)>(chunkSize);
                    var sink = new BatchFileRecycleSink();
                    IFileOperation? op = null;
                    var shellItems = new List<IShellItem>(chunkSize);
                    uint cookie = 0;
                    bool advised = false;
                    bool aborted = false;
                    bool chunkThrew = false;

                    try
                    {
                        op = (IFileOperation)Activator.CreateInstance(opType)!;
                        Check(op.SetOperationFlags(RecycleFlags));
                        Check(op.Advise(sink, out cookie));
                        advised = true;

                        for (int i = 0; i < chunkSize; i++)
                        {
                            var item = files[offset + i];
                            int hr = SHCreateItemFromParsingName(item.FullPath, IntPtr.Zero, in shellItemIid, out IShellItem? shellItem);
                            if (hr < 0 || shellItem is null)
                            {
                                failed++;
                                processed++;
                                details.Add($"未回收（已保留）：{item.FullPath}（创建 Shell 项失败 0x{hr:X8}）");
                                continue;
                            }

                            shellItems.Add(shellItem);
                            Check(op.DeleteItem(shellItem, IntPtr.Zero));
                            queued.Add(item);
                        }

                        if (queued.Count > 0)
                        {
                            int performHr = op.PerformOperations();
                            op.GetAnyOperationsAborted(out aborted);
                            if (performHr < 0)
                            {
                                aborted = true;
                            }
                        }
                    }
                    catch
                    {
                        chunkThrew = true;
                        aborted = true;
                    }
                    finally
                    {
                        if (op is not null && advised) { try { op.Unadvise(cookie); } catch { } }
                        for (int i = 0; i < shellItems.Count; i++) Marshal.ReleaseComObject(shellItems[i]);
                        if (op is not null) Marshal.ReleaseComObject(op);
                        GC.KeepAlive(sink);
                    }

                    // 对批内每项核对回收凭证与磁盘消失状态；未获凭证的项仅在批被中止时逐项重试一次以隔离单个坏文件
                    var needFallback = new List<(string FullPath, long SizeBytes, bool IsDirectory, ulong FileId)>();
                    for (int i = 0; i < queued.Count; i++)
                    {
                        var item = queued[i];
                        bool confirmed = sink.IsConfirmed(item.FullPath);
                        if (confirmed && !Path.Exists(SafeFileOperations.ToExtendedPath(item.FullPath)))
                        {
                            recycled++;
                            bytes += item.SizeBytes;
                            processed++;
                        }
                        else if (aborted || chunkThrew)
                        {
                            if (sink.TryGetRejection(item.FullPath, out string? rejection))
                            {
                                failed++;
                                processed++;
                                details.Add($"拒绝永久删除并保留原文件：{item.FullPath}（{rejection}）");
                            }
                            else
                            {
                                needFallback.Add(item);
                            }
                        }
                        else
                        {
                            failed++;
                            processed++;
                            details.Add($"拒绝永久删除并保留原文件：{item.FullPath}（{sink.LastError ?? "Shell 无法移入回收站"}）");
                        }
                    }

                    for (int i = 0; i < needFallback.Count; i++)
                    {
                        if (ct.IsCancellationRequested) break;
                        RecycleSingleItem(opType, shellItemIid, needFallback[i], ref recycled, ref failed, ref bytes, details);
                        processed++;
                        ReportProgressIfDue();
                    }

                    offset += chunkSize;
                    ReportProgressIfDue();
                }

                ReportProgressIfDue(force: true);
            }
            catch (Exception ex)
            {
                details.Add($"回收站 COM 初始化失败：{ex.Message}");
                failed += Math.Max(0, totalFiles - recycled - failed);
            }
            finally
            {
                if (comInit) CoUninitialize();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        return (recycled, failed, bytes, details.ToArray());
    }

    private static void RecycleSingleItem(
        Type opType,
        Guid shellItemIid,
        (string FullPath, long SizeBytes, bool IsDirectory, ulong FileId) item,
        ref int recycled,
        ref int failed,
        ref long bytes,
        List<string> details)
    {
        var sink = new BatchFileRecycleSink();
        IFileOperation? op = null;
        IShellItem? shellItem = null;
        uint cookie = 0;
        bool advised = false;
        try
        {
            op = (IFileOperation)Activator.CreateInstance(opType)!;
            Check(op.SetOperationFlags(RecycleFlags));
            Check(op.Advise(sink, out cookie));
            advised = true;

            Check(SHCreateItemFromParsingName(item.FullPath, IntPtr.Zero, in shellItemIid, out shellItem));
            Check(op.DeleteItem(shellItem, IntPtr.Zero));
            Check(op.PerformOperations());
            Check(op.GetAnyOperationsAborted(out bool aborted));

            if (!aborted && sink.IsConfirmed(item.FullPath) && !Path.Exists(SafeFileOperations.ToExtendedPath(item.FullPath)))
            {
                recycled++;
                bytes += item.SizeBytes;
            }
            else
            {
                failed++;
                details.Add($"拒绝永久删除并保留原文件：{item.FullPath}（{sink.LastError ?? "Shell 无法移入回收站"}）");
            }
        }
        catch (Exception ex)
        {
            failed++;
            details.Add($"未回收（已保留）：{item.FullPath}（{ex.Message}）");
        }
        finally
        {
            if (op is not null && advised) { try { op.Unadvise(cookie); } catch { } }
            if (shellItem is not null) Marshal.ReleaseComObject(shellItem);
            if (op is not null) Marshal.ReleaseComObject(op);
            GC.KeepAlive(sink);
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class BatchFileRecycleSink : IFileOperationProgressSink
    {
        private readonly HashSet<string> _confirmed = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _rejections = new(StringComparer.OrdinalIgnoreCase);
        public string? LastError { get; private set; }

        public bool IsConfirmed(string path) => _confirmed.Contains(path);
        public bool TryGetRejection(string path, out string? error) => _rejections.TryGetValue(path, out error);

        public int PreDeleteItem(uint flags, IntPtr item)
        {
            if ((flags & RecycleIfPossible) == 0)
            {
                const string reason = "Shell 判定不可回收，已拒绝降级永久删除";
                LastError = reason;
                try { _rejections[GetPath(item)] = reason; } catch { }
                return Abort;
            }
            return 0;
        }

        public int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created)
        {
            // 无回收站项目证据的“未处理”只是中间交接（如目录尚非空），Shell 之后仍会回调；
            // 不计成功、不记失败、不中止后续删除，也不读取路径。
            if (IsNonterminalDeleteHandoff(flags, result, created)) return 0;

            string? path = null;
            try { path = GetPath(item); } catch { }

            if ((flags & RecycleIfPossible) == 0 || result < 0 || created == IntPtr.Zero)
            {
                string reason = $"无实际回收站项目证据 (0x{result:X8})";
                LastError = reason;
                if (path is not null) _rejections[path] = reason;
                return Abort;
            }

            if (path is not null) _confirmed.Add(path);
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IntPtr item, IntPtr name) => Abort;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created) => Abort;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr name) => Abort;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr name, int result, IntPtr created) => Abort;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr name) => Abort;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr name, int result, IntPtr created) => Abort;
        public int PreNewItem(uint flags, IntPtr destination, IntPtr name) => Abort;
        public int PostNewItem(uint flags, IntPtr destination, IntPtr name, IntPtr template, uint attributes, int result, IntPtr created) => Abort;
        public int UpdateProgress(uint total, uint completed) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    private static void RunShell(RecycleProgressSink sink)
    {
        IFileOperation? operation = null;
        IShellItem? item = null;
        uint cookie = 0;
        bool advised = false;
        try
        {
            Type type = Type.GetTypeFromCLSID(FileOperationClsid, true)!;
            operation = (IFileOperation)Activator.CreateInstance(type)!;
            // 前台已确认；关闭 Shell 交互，由 PreDeleteItem 否决不可回收项，不能仅依赖自动确认保护数据。
            Check(operation.SetOperationFlags(RecycleFlags));
            Check(operation.Advise(sink, out cookie));
            advised = true;
            Guid iid = typeof(IShellItem).GUID;
            Check(SHCreateItemFromParsingName(sink.Root, IntPtr.Zero, in iid, out item));
            Check(operation.DeleteItem(item, IntPtr.Zero));
            Check(operation.PerformOperations());
            Check(operation.GetAnyOperationsAborted(out bool aborted));
            if (aborted) sink.RecordError("Shell 已取消回收；未授权永久删除。");
        }
        finally
        {
            if (operation is not null && advised)
            {
                try { Check(operation.Unadvise(cookie)); }
                catch (Exception ex) { sink.RecordError(ex.Message); }
            }
            if (item is not null) Marshal.ReleaseComObject(item);
            if (operation is not null) Marshal.ReleaseComObject(operation);
            GC.KeepAlive(sink);
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class RecycleProgressSink : IFileOperationProgressSink
    {
        private readonly string _requestedRoot;
        private readonly FileManifest _manifest;
        private readonly PathIdentityService _identity = new();
        private readonly CopyVerificationService _verification = new();
        private readonly HashSet<string> _approved = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _recycled = new(StringComparer.OrdinalIgnoreCase);
        private bool _initialValidated;
        private string? _error;
        public string Root { get; private set; }

        public RecycleProgressSink(string root, FileManifest manifest)
        {
            _requestedRoot = root;
            Root = root;
            _manifest = manifest;
        }

        public void RecordError(string error) => _error ??= error;

        public void ValidateInitial()
        {
            MigrationRuntime.AssertDataPath(_requestedRoot);
            Root = PathIdentityService.Normalize(_requestedRoot);
            if (!Root.Equals(PathIdentityService.Normalize(_manifest.RootPath), StringComparison.OrdinalIgnoreCase)
                || !_manifest.Entries.TryGetValue("", out FileManifestEntry? root)
                || root.Identity != _manifest.RootIdentity || !root.IsDirectory || root.Identity.IsReparsePoint)
                throw new IOException("回收路径与冻结清单根身份不符。");
            foreach (var pair in _manifest.Entries)
            {
                string path = EntryPath(pair.Key);
                if (pair.Key != pair.Value.RelativePath || pair.Value.Identity.IsReparsePoint
                    || (pair.Value.Attributes & FileAttributes.ReparsePoint) != 0
                    || pair.Value.IsDirectory != pair.Value.Identity.IsDirectory
                    || (pair.Key.Length != 0 && (Path.IsPathRooted(pair.Key)
                        || !Path.GetRelativePath(Root, path).Equals(pair.Key, StringComparison.OrdinalIgnoreCase))))
                    throw new IOException($"冻结清单路径或类型无效：{pair.Key}");
                MigrationRuntime.AssertDataPath(path);
            }
            ValidateRemaining();
            _initialValidated = true;
        }

        private string EntryPath(string relative)
        {
            string path = relative.Length == 0 ? Root : PathIdentityService.Normalize(Path.Combine(Root, relative));
            if (!PathIdentityService.IsWithin(path, Root)) throw new IOException("冻结清单路径越界。");
            return path;
        }

        // ValidateInitial 已对全树完成 _manifest.Mode 完整核对；逐项回调时用 Basic 检查剩余树结构与元数据，
        // 避免 ContentHash 模式下对未删除兄弟文件 O(N²) 重复哈希，并对当前被删项单独按 _manifest.Mode 核验。
        private void ValidateRemaining(bool fullContentHash = true)
        {
            _identity.RequireSame(Root, _manifest.RootIdentity);
            VerificationMode captureMode = fullContentHash ? _manifest.Mode : VerificationMode.Basic;
            bool checkHash = captureMode == _manifest.Mode;
            FileManifest current = _verification.CaptureAsync(Root, captureMode, CancellationToken.None).GetAwaiter().GetResult();
            foreach (var pair in current.Entries)
            {
                if (!_manifest.Entries.TryGetValue(pair.Key, out FileManifestEntry? expected)
                    || !CopyVerificationService.SameEntry(expected, pair.Value, true,
                        writeTime: !expected.IsDirectory || _recycled.Count == 0,
                        checkHash: checkHash))
                    throw new IOException($"回收前发现新增、替换或变化的项目：{pair.Key}");
            }
            foreach (string relative in _manifest.Entries.Keys)
                if (!current.Entries.ContainsKey(relative) && !HasRecycleEvidence(EntryPath(relative)))
                    throw new IOException($"冻结清单项目缺失且无回收证据：{relative}");
        }

        private bool HasRecycleEvidence(string path) => _recycled.Any(root => PathIdentityService.IsWithin(path, root));

        public int PreDeleteItem(uint flags, IntPtr item)
        {
            try
            {
                if ((flags & RecycleIfPossible) == 0) throw new IOException("Shell 判定项目无法回收，已拒绝永久删除。");
                string path = GetPath(item);
                if (!PathIdentityService.IsWithin(path, Root)) throw new IOException("Shell 删除项目超出冻结清单。");
                string relative = path.Equals(Root, StringComparison.OrdinalIgnoreCase) ? "" : Path.GetRelativePath(Root, path);
                if (!_manifest.Entries.TryGetValue(relative, out FileManifestEntry? expected))
                    throw new IOException($"Shell 删除项目不在冻结清单：{path}");
                // ValidateInitial 紧邻 RunShell 前已完成全树 _manifest.Mode 校验；首个针对 Root 的回调只需复核根身份，避免立刻重复全量扫盘。
                if (!(_approved.Count == 0 && _initialValidated && relative.Length == 0))
                {
                    ValidateRemaining(fullContentHash: _approved.Count == 0);
                }
                if (_approved.Count > 0 && _manifest.Mode == VerificationMode.ContentHash && !expected.IsDirectory)
                {
                    FileManifestEntry actual = _verification.CaptureDeletionEntryAsync(path, Root, false, _manifest.Mode, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    if (!CopyVerificationService.SameEntry(expected, actual, identity: true, writeTime: true, checkHash: true))
                        throw new IOException($"回收前项目内容已变化：{path}");
                }
                _identity.RequireSame(path, expected.Identity);
                _approved.Add(path);
                return 0;
            }
            catch (Exception ex) { RecordError(ex.Message); return Abort; }
        }

        public int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created)
        {
            // 无回收站项目证据的“未处理”只是中间交接（如目录尚非空），Shell 之后仍会回调；
            // 不计成功、不记失败、不中止后续删除，也不读取路径。
            if (IsNonterminalDeleteHandoff(flags, result, created)) return 0;
            try
            {
                string path = GetPath(item);
                // 文档约定 created 非空指向回收站项目；永久删除时为空。S_OK 本身不构成证据。
                if (!_approved.Contains(path) || (flags & RecycleIfPossible) == 0 || result < 0 || created == IntPtr.Zero)
                    throw new IOException($"Shell 未提供实际回收证据：{path} (0x{result:X8})");
                _identity.RequireMissing(path);
                _recycled.Add(path);
                return 0;
            }
            catch (Exception ex) { RecordError(ex.Message); return Abort; }
        }

        public BackupDeletionResult CreateResult(Guid requestId, Guid transactionId)
        {
            bool completeManifestRetained = false;
            bool rootRecycledAndGone = false;
            try
            {
                MigrationRuntime.AssertDataPath(Root);
                if (_recycled.Contains(Root) && _identity.ReadIfExists(Root) is null)
                {
                    // 根目录已收到 Shell 回收凭证且核实不再存在于原路径，所有子路径物理上不可能存活，避免数万次冗余祖先链探测。
                    rootRecycledAndGone = true;
                }
                else
                {
                    FileManifest current = _verification.CaptureAsync(Root, _manifest.Mode, CancellationToken.None).GetAwaiter().GetResult();
                    completeManifestRetained = current.RootIdentity == _manifest.RootIdentity
                        && CopyVerificationService.Fingerprint(current, true) == CopyVerificationService.Fingerprint(_manifest, true);
                }
            }
            catch (Exception ex)
            {
                // 根已实际回收时，无法再捕获源树是预期结果，不把它误记为回收失败。
                if (!_recycled.Contains(Root)) RecordError(ex.Message);
            }
            var items = new List<BackupDeletionItem>(_manifest.Entries.Count);
            if (rootRecycledAndGone)
            {
                foreach (var pair in _manifest.Entries)
                {
                    string path = EntryPath(pair.Key);
                    items.Add(new BackupDeletionItem(path, BackupItemOutcome.Recycled, null));
                }
            }
            else
            {
                bool rootVerifiedOrdinary = _identity.ReadIfExists(Root) == _manifest.RootIdentity;
                foreach (var pair in _manifest.Entries)
                {
                    string path = Root;
                    BackupItemOutcome outcome = BackupItemOutcome.Failed;
                    string? error = _error;
                    try
                    {
                        path = EntryPath(pair.Key);
                        MigrationRuntime.AssertDataPath(path);
                        DirectoryIdentity? current = rootVerifiedOrdinary
                            ? _identity.ReadDirectIfExists(path)
                            : _identity.ReadIfExists(path);
                        if (current == pair.Value.Identity) outcome = BackupItemOutcome.Retained;
                        else if (current is null && HasRecycleEvidence(path)) { outcome = BackupItemOutcome.Recycled; error = null; }
                        else error = current is null ? "源项目已不在且无法证明实际回收。" : "源路径身份已变化，不能认领原项目结果。";
                    }
                    catch (Exception ex) { error = ex.Message; }
                    items.Add(new BackupDeletionItem(path, outcome, error));
                }
            }
            bool recycled = items.Count != 0 && items.All(item => item.Outcome == BackupItemOutcome.Recycled);
            BackupDeletionStatus status = recycled && _error is null ? BackupDeletionStatus.Recycled
                : completeManifestRetained ? BackupDeletionStatus.Failed : BackupDeletionStatus.Partial;
            return new BackupDeletionResult
            {
                RequestId = requestId, TransactionId = transactionId, Status = status, Items = items.ToArray(),
                Error = status == BackupDeletionStatus.Recycled ? null : _error ?? "回收未完成，保留未回收项目；未执行永久删除。",
                CompletedAtUtc = DateTimeOffset.UtcNow
            };
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) { if (result < 0) RecordError($"Shell 回收失败：0x{result:X8}"); return 0; }
        // 这个 sink 只授权删除流程，其他破坏性操作一律拒绝。
        public int PreRenameItem(uint flags, IntPtr item, IntPtr name) => Abort;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created) => Abort;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr name) => Abort;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr name, int result, IntPtr created) => Abort;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr name) => Abort;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr name, int result, IntPtr created) => Abort;
        public int PreNewItem(uint flags, IntPtr destination, IntPtr name) => Abort;
        public int PostNewItem(uint flags, IntPtr destination, IntPtr name, IntPtr template, uint attributes, int result, IntPtr created) => Abort;
        public int UpdateProgress(uint total, uint completed) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
