using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MoveWithSymlinkWPF.Helpers
{
/// <summary>
/// 不向 UI 同步上下文逐条 Post 的轻量 IProgress 实现，配合 <see cref="UiLogBatcher"/>
/// 避免 Robocopy 等高吞吐输出向 WPF Dispatcher 洪泛数千条单行消息导致界面假死。
/// </summary>
public sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

/// <summary>
/// 高吞吐 UI 日志批处理缓冲器：后台线程无锁入队，按节流周期批量刷入虚拟化集合并控制最大保留行数，
/// 彻底杜绝高频日志阻塞 WPF UI 线程或引发 O(N²) 布局重排。
/// </summary>
public sealed class UiLogBatcher(ObservableCollection<string> target, int maxLines = 1500, int flushIntervalMs = 80, bool useUiDispatcher = true)
{
    private readonly ConcurrentQueue<string> _pending = new();
    private readonly TimeSpan _interval = TimeSpan.FromMilliseconds(Math.Max(16, flushIntervalMs));
    private int _flushScheduled;

    public void Enqueue(string formattedLine)
    {
        _pending.Enqueue(formattedLine);
        if (useUiDispatcher) ScheduleFlush();
    }

    public void Clear()
    {
        while (_pending.TryDequeue(out _)) { }
        RunOnUiThread(() => target.Clear());
    }

    public void FlushNow()
    {
        RunOnUiThread(DrainOnUiThread);
    }

    private void ScheduleFlush()
    {
        if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) != 0) return;
        _ = Task.Delay(_interval).ContinueWith(_ =>
        {
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted)
            {
                Interlocked.Exchange(ref _flushScheduled, 0);
                return;
            }
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrainOnUiThread));
        }, TaskScheduler.Default);
    }

    private void DrainOnUiThread()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        if (_pending.IsEmpty) return;

        var batch = new List<string>(128);
        while (_pending.TryDequeue(out string? line))
        {
            batch.Add(line);
        }
        if (batch.Count == 0) return;

        int start = batch.Count > maxLines ? batch.Count - maxLines : 0;
        int incoming = batch.Count - start;

        if (incoming >= maxLines)
        {
            target.Clear();
        }
        else if (target.Count + incoming > maxLines)
        {
            int removeCount = target.Count + incoming - maxLines;
            // 保留尾部最新日志；单次移除数量较少时逐项删头部，过多时整批重建更省通知开销
            if (removeCount > 256)
            {
                var kept = new List<string>(maxLines);
                for (int i = removeCount; i < target.Count; i++) kept.Add(target[i]);
                for (int i = start; i < batch.Count; i++) kept.Add(batch[i]);
                target.Clear();
                foreach (string item in kept) target.Add(item);
                if (!_pending.IsEmpty) ScheduleFlush();
                return;
            }
            for (int i = 0; i < removeCount; i++)
            {
                target.RemoveAt(0);
            }
        }

        for (int i = start; i < batch.Count; i++)
        {
            target.Add(batch[i]);
        }

        if (!_pending.IsEmpty) ScheduleFlush();
    }

    private void RunOnUiThread(Action action)
    {
        if (!useUiDispatcher)
        {
            action();
            return;
        }
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else if (!dispatcher.HasShutdownStarted)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        }
    }
}
}

namespace MoveWithSymlinkWPF.Behaviors
{
    /// <summary>
    /// 为虚拟化 <see cref="ListBox"/> 提供自动滚动到底部能力的附加属性，替代非虚拟化 ScrollViewer + ItemsControl。
    /// </summary>
    public static class ListBoxAutoScroll
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled",
            typeof(bool),
            typeof(ListBoxAutoScroll),
            new PropertyMetadata(false, OnEnabledChanged));

        private static readonly DependencyProperty HandlerProperty = DependencyProperty.RegisterAttached(
            "Handler",
            typeof(NotifyCollectionChangedEventHandler),
            typeof(ListBoxAutoScroll));

        private static readonly DependencyProperty SubscribedCollectionProperty = DependencyProperty.RegisterAttached(
            "SubscribedCollection",
            typeof(INotifyCollectionChanged),
            typeof(ListBoxAutoScroll));

        public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
        public static void SetEnabled(DependencyObject obj, bool value) => obj.SetValue(EnabledProperty, value);

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ListBox listBox) return;
            if ((bool)e.NewValue)
            {
                listBox.Loaded += OnListBoxLoaded;
                listBox.Unloaded += OnListBoxUnloaded;
                Attach(listBox);
            }
            else
            {
                listBox.Loaded -= OnListBoxLoaded;
                listBox.Unloaded -= OnListBoxUnloaded;
                Detach(listBox);
            }
        }

        private static void OnListBoxLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is ListBox lb) Attach(lb);
        }

        private static void OnListBoxUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is ListBox lb) Detach(lb);
        }

        private static readonly DependencyProperty ScrollPendingProperty = DependencyProperty.RegisterAttached(
            "ScrollPending",
            typeof(bool),
            typeof(ListBoxAutoScroll),
            new PropertyMetadata(false));

        private static void Attach(ListBox listBox)
        {
            Detach(listBox);
            if (listBox.Items is not INotifyCollectionChanged collection) return;
            NotifyCollectionChangedEventHandler handler = (_, args) =>
            {
                if (args.Action != NotifyCollectionChangedAction.Add) return;
                if ((bool)listBox.GetValue(ScrollPendingProperty)) return;
                listBox.SetValue(ScrollPendingProperty, true);
                // 延迟到 CollectionChanged 多播与当前批次写入全部完成后再滚动，避免 ItemContainerGenerator.Verify() 计数不一致崩溃
                listBox.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    listBox.SetValue(ScrollPendingProperty, false);
                    if (!listBox.IsLoaded || !listBox.IsVisible || listBox.Items.Count == 0) return;
                    listBox.ScrollIntoView(listBox.Items[^1]);
                }));
            };
            collection.CollectionChanged += handler;
            listBox.SetValue(HandlerProperty, handler);
            listBox.SetValue(SubscribedCollectionProperty, collection);
        }

        private static void Detach(ListBox listBox)
        {
            if (listBox.GetValue(SubscribedCollectionProperty) is INotifyCollectionChanged collection
                && listBox.GetValue(HandlerProperty) is NotifyCollectionChangedEventHandler handler)
            {
                collection.CollectionChanged -= handler;
            }
            listBox.ClearValue(HandlerProperty);
            listBox.ClearValue(SubscribedCollectionProperty);
            listBox.ClearValue(ScrollPendingProperty);
        }
    }
}
