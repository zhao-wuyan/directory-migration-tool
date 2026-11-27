using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using MoveWithSymlinkWPF.ViewModels;

namespace MoveWithSymlinkWPF.Views.DiskScan;

public partial class DiskScanBatchExecutionView : UserControl
{
    private INotifyCollectionChanged? _subscribedLogs;

    public DiskScanBatchExecutionView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachLogs();
        if (e.NewValue is DiskScanViewModel vm)
        {
            _subscribedLogs = vm.BatchLogs;
            _subscribedLogs.CollectionChanged += OnLogsCollectionChanged;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachLogs();

    private void DetachLogs()
    {
        if (_subscribedLogs is not null)
        {
            _subscribedLogs.CollectionChanged -= OnLogsCollectionChanged;
            _subscribedLogs = null;
        }
    }

    private void OnLogsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && BatchLogsListBox.Items.Count > 0)
        {
            BatchLogsListBox.ScrollIntoView(BatchLogsListBox.Items[^1]);
        }
    }
}
