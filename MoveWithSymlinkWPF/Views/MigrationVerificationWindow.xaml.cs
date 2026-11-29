using System.ComponentModel;
using System.Windows;
using MigrationCore.Models;
using MoveWithSymlinkWPF.Helpers;
using MoveWithSymlinkWPF.ViewModels;

namespace MoveWithSymlinkWPF.Views;

public partial class MigrationVerificationWindow : Window
{
    private readonly MigrationVerificationViewModel _viewModel;
    private bool _allowClose;

    private MigrationVerificationWindow(Guid transactionId)
    {
        InitializeComponent();
        _viewModel = new MigrationVerificationViewModel(transactionId);
        DataContext = _viewModel;
        var workArea = SystemParameters.WorkArea;
        MaxWidth = Math.Max(1, workArea.Width);
        MaxHeight = Math.Max(1, workArea.Height);
        MinWidth = Math.Min(MinWidth, MaxWidth);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        Width = Math.Min(Width, MaxWidth);
        Height = Math.Min(Height, MaxHeight);
        Loaded += async (_, _) => await _viewModel.LoadAsync();
        Closed += (_, _) => _viewModel.CancelBackgroundStats();
    }

    // 调用方持有迁移互斥状态；此处必须由 UI 线程进入，并保持模态直至关闭。
    public static Task ShowForTransactionAsync(Guid transactionId)
    {
        Application.Current.Dispatcher.VerifyAccess();
        var window = new MigrationVerificationWindow(transactionId) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
        return Task.CompletedTask;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsBusy) await _viewModel.LoadAsync();
    }

    private async void ManageBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanManageBackup) return;
        var mode = _viewModel.BackupModeIndex == 1 ? BackupDeletionMode.Recycle : BackupDeletionMode.Permanent;
        _viewModel.IsBusy = true;
        _viewModel.BusyStatusText = "正在扫描并冻结备份快照…";
        _viewModel.ErrorText = "";
        try
        {
            // 服务重新核验事务、身份与内容；界面勾选不能授予删除权限。
            var result = await BackupConfirmationWindow.ShowDeletionAsync(
                _viewModel.Record!.TransactionId,
                mode,
                CancellationToken.None,
                owner: this,
                allowResumePartial: _viewModel.IsPartiallyDeleted,
                progress: message => Dispatcher.BeginInvoke(() => _viewModel.BusyStatusText = message));
            if (result is null) _viewModel.ShowDeletionCancelled();
            else _viewModel.ShowDeletionResult(result);
        }
        catch (Exception ex) { _viewModel.ErrorText = "处理备份失败：" + ex.Message; }
        finally
        {
            try { await _viewModel.ReloadRecordAsync(); }
            catch (Exception ex) { _viewModel.ErrorText += "\n刷新事务记录失败：" + ex.Message; }
            _viewModel.IsBusy = false;
        }
    }

    private void ViewDeletionDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentDeletionResult is not { } result) return;
        BackupDeletionDetailsWindow.ShowDetails(_viewModel.Name, _viewModel.Record?.BackupPath, result, owner: this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        // 仅在正在执行验证写入或备份删除时阻止关闭；未验证时直接允许关闭，备份保留在顶栏「备份管理」中。
        if (_viewModel.IsBusy)
        {
            e.Cancel = true;
            return;
        }
        _allowClose = true;
    }
}
