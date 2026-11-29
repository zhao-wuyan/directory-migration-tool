using System.IO;
using System.Windows;
using MigrationCore.Models;
using MigrationCore.Services;
using MoveWithSymlinkWPF.ViewModels;

namespace MoveWithSymlinkWPF.Views;

public partial class BackupConfirmationWindow : Window
{
    public BackupConfirmationWindow(BackupConfirmationViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.SetWindow(this);
        Loaded += (_, _) => CancelButton.Focus();
    }

    public static async Task<BackupDeletionResult?> ShowDeletionAsync(
        Guid transactionId,
        BackupDeletionMode mode,
        CancellationToken ct,
        Window? owner = null,
        bool allowResumePartial = false,
        Action<string>? progress = null)
    {
        var service = new BackupManagementService();
        progress?.Invoke("正在扫描并冻结备份快照…");
        BackupDeletionRequest request = await Task.Run(() => service.CreateDeletionRequestAsync(transactionId, mode, ct, allowResumePartial));
        var record = await new MigrationTransactionStore().LoadAsync(transactionId, ct) ?? throw new IOException("确认前事务记录缺失。");
        ct.ThrowIfCancellationRequested();

        // 精简为单步分级确认窗：移入回收站直接单击确认，永久删除强制勾选核对原目录名并长按 1.5 秒，
        // 避免重复弹两层确认框并在两次弹窗之间反复全量扫盘。
        progress?.Invoke("等待在确认窗口中确认…");
        var viewModel = new BackupConfirmationViewModel(record, request, ConfirmationStep.Second);
        var window = new BackupConfirmationWindow(viewModel) { Owner = owner ?? Application.Current.MainWindow };
        if (window.ShowDialog() != true)
        {
            progress?.Invoke("正在取消待确认请求…");
            try { await Task.Run(() => service.CancelDeletionRequestAsync(request.RequestId, CancellationToken.None)); }
            catch { }
            return null;
        }

        return await service.ExecuteConfirmedDeletionAsync(request.RequestId, viewModel.ConfirmationText, ct, progress);
    }
}
