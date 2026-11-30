using MoveWithSymlinkWPF.ViewModels;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace MoveWithSymlinkWPF;

public partial class MainWindow : Window
{
    /// <summary>关闭窗口前等待正在执行的任务自行停止的上限；超时则保持窗口打开，由用户决定是否重试。</summary>
    internal static readonly TimeSpan BusyOperationStopTimeout = TimeSpan.FromSeconds(20);

    private const int BusyStopPollIntervalMs = 100;

    public MainViewModel ViewModel { get; }
    private bool _closeApproved;
    private bool _closeFlowRunning;

    public MainWindow()
    {
        InitializeComponent();
        ViewModel = new MainViewModel();
        DataContext = ViewModel;
        Closing += OnWindowClosing;
        Loaded += (_, _) => ViewModel.StartBackgroundUpdateCheckIfNeeded();
        Closed += (_, _) =>
        {
            ViewModel.CancelUpdateCheck();
            ViewModel.ShutdownMcpServer();
        };
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_closeApproved)
        {
            return;
        }

        // 关闭流程是异步的（等待任务停止、确认关闭），期间一律取消本次关闭请求，
        // 待流程走完后在 _closeApproved 为 true 时再次 Close() 才真正关闭窗口。
        e.Cancel = true;
        if (_closeFlowRunning)
        {
            return;
        }

        _closeFlowRunning = true;
        try
        {
            // 有任务在跑时先请求取消，并等待任务真正停止后再走正常的确认关闭流程；
            // 等待有上限，任务无法停止时保持窗口打开，避免旧实例永远无法响应关闭请求。
            if (ViewModel.IsOperationBusy
                && !await CancelAndAwaitOperationsStopAsync(
                    () => ViewModel.IsOperationBusy,
                    ViewModel.CancelCurrentOperations,
                    BusyOperationStopTimeout))
            {
                return;
            }

            if (!await ViewModel.ConfirmCloseAsync())
            {
                return;
            }

            _closeApproved = true;
            await Dispatcher.InvokeAsync(Close);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MainWindow] 关闭流程异常: {ex}");
        }
        finally
        {
            _closeFlowRunning = false;
        }
    }

    /// <summary>
    /// 请求取消正在执行的任务并等待其停止（最多等待 timeout）。
    /// 返回 true 表示任务已全部停止（或本来就没有任务），可以继续关闭流程；
    /// 返回 false 表示超时仍未停止，调用方应放弃本次关闭。
    /// </summary>
    internal static async Task<bool> CancelAndAwaitOperationsStopAsync(
        Func<bool> isBusy,
        Action cancelOperations,
        TimeSpan timeout)
    {
        if (!isBusy())
        {
            return true;
        }

        try
        {
            cancelOperations();
        }
        catch (Exception ex)
        {
            // 取消失败不应中断关闭流程：任务可能仍在收尾，继续等待其自然停止
            Debug.WriteLine($"[MainWindow] 取消正在执行的任务失败: {ex}");
        }

        var stopwatch = Stopwatch.StartNew();
        while (isBusy())
        {
            if (stopwatch.Elapsed >= timeout)
            {
                return false;
            }

            await Task.Delay(BusyStopPollIntervalMs);
        }

        return true;
    }
}
