using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MoveWithSymlinkWPF.ViewModels;

namespace MoveWithSymlinkWPF.Views.DiskScan;

public partial class DiskScanBatchExecutionView : UserControl
{
    private INotifyCollectionChanged? _subscribedLogs;
    private bool _scrollPending;

    public DiskScanBatchExecutionView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachLogs(e.NewValue as DiskScanViewModel);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachLogs(DataContext as DiskScanViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachLogs();

    private void AttachLogs(DiskScanViewModel? vm)
    {
        DetachLogs();
        if (vm is not null)
        {
            _subscribedLogs = vm.BatchLogs;
            _subscribedLogs.CollectionChanged += OnLogsCollectionChanged;
        }
    }

    private void DetachLogs()
    {
        _scrollPending = false;
        if (_subscribedLogs is not null)
        {
            _subscribedLogs.CollectionChanged -= OnLogsCollectionChanged;
            _subscribedLogs = null;
        }
    }

    private void OnLogsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || _scrollPending) return;
        _scrollPending = true;
        // 严禁在 CollectionChanged 同步回调中直接 ScrollIntoView：
        // 此时 ItemContainerGenerator 可能尚未收到同一条事件，直接触发布局会引发 Verify() 计数不一致崩溃。
        // 改为合批延迟到 Background 优先级执行，等所有集合变更监听与当前批写入完成后统一滚动一次。
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _scrollPending = false;
            if (!IsLoaded || !BatchLogsListBox.IsVisible || BatchLogsListBox.Items.Count == 0) return;
            BatchLogsListBox.ScrollIntoView(BatchLogsListBox.Items[^1]);
        }));
    }
}
