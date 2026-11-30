using System.Windows;
using MigrationCore.Services;
using MigrationCore.Services.Update;
using MoveWithSymlinkWPF.Services;

namespace MoveWithSymlinkWPF;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private SingleInstanceCoordinator? _singleInstanceCoordinator;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            MigrationRuntime.ConfigureFromArguments(e.Args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Shutdown(2);
            return;
        }

        // 生产启动阶段执行一次幂等状态目录检查：新用户用 %LocalAppData%\ShiftSpace，老用户安全迁移旧目录
        if (!MigrationRuntime.IsTestLab)
        {
            AppStateDirectoryService.EnsureProductionInitialized();
        }

        base.OnStartup(e);

        // 跨版本单实例检测（TestLab 自动化测试实例豁免）
        if (!MigrationRuntime.IsTestLab)
        {
            // 弹窗期间临时切为显式退出，避免关闭询问 MessageWindow 时被 WPF 误判为“最后窗口关闭”而提前退出
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _singleInstanceCoordinator = new SingleInstanceCoordinator();
            string currentVersion = VersionService.GetVersion();
            string currentEdition = AppUpdateService.GetEditionDisplayName(VersionService.GetDistributionEdition());

            if (!_singleInstanceCoordinator.AcquireOrPromptCloseExisting(currentVersion, currentEdition))
            {
                _singleInstanceCoordinator.Dispose();
                _singleInstanceCoordinator = null;
                Shutdown(0);
                return;
            }
        }

#if DEBUG
        // Debug 模式下分配控制台窗口，便于查看实时日志
        ConsoleHelper.AllocateConsole();
        Console.WriteLine($"Application Version: {VersionService.GetVersion()}");
        Console.WriteLine($"Working Directory: {Environment.CurrentDirectory}");
        Console.WriteLine($"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine();

        // 注册全局异常处理器
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        
        Console.WriteLine("Global exception handlers registered");
        Console.WriteLine();
#endif

        var window = new MainWindow();
        if (MigrationRuntime.IsTestLab) window.Title += " — Test Lab";
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceCoordinator?.Dispose();
        _singleInstanceCoordinator = null;
        base.OnExit(e);
    }

#if DEBUG
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception;
        Console.WriteLine("=== UNHANDLED EXCEPTION ===");
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {exception?.Message}");
        Console.WriteLine($"Stack Trace:\n{exception?.StackTrace}");
        Console.WriteLine("===========================");
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        Console.WriteLine("=== DISPATCHER EXCEPTION ===");
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {e.Exception.Message}");
        Console.WriteLine($"Stack Trace:\n{e.Exception.StackTrace}");
        Console.WriteLine("============================");
        
        // 不标记为已处理，让应用继续运行
        // e.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Console.WriteLine("=== UNOBSERVED TASK EXCEPTION ===");
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {e.Exception.Message}");
        foreach (var inner in e.Exception.InnerExceptions)
        {
            Console.WriteLine($"Inner: {inner.Message}");
            Console.WriteLine($"Stack Trace:\n{inner.StackTrace}");
        }
        Console.WriteLine("=================================");
        
        e.SetObserved();
    }
#endif
}

