using System.IO;
using System.Threading;
using System.Windows;
using AgencyManager.Core.Interfaces;
using AgencyManager.Desktop.Services;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using AgencyManager.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace AgencyManager.Desktop;

public partial class App : Application
{
    public const string SingleInstanceMutexName = @"Global\VividPulse.AgencyManager.SingleInstance";

    private ServiceProvider? _serviceProvider;
    private Mutex? _instanceMutex;
    private CancellationTokenSource? _backupLoopCts;
    private string? _resolvedDbPath;
    private string? _resolvedRootDir;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool createdNew;
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            createdNew = true;
        }

        if (!createdNew)
        {
            MessageBox.Show("منظومة Vivid Pulse قيد التشغيل بالفعل في نافذة أخرى.\nتم منع التشغيل المزدوج لحماية قاعدة البيانات.", "Vivid Pulse", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex) WriteCrashLog("AppDomain", ex);
            if (!string.IsNullOrEmpty(_resolvedDbPath)) SqliteDurabilityHelper.CheckpointWal(_resolvedDbPath, truncate: true);
        };
        TaskScheduler.UnobservedTaskException += (_, exArgs) =>
        {
            WriteCrashLog("UnobservedTask", exArgs.Exception);
            exArgs.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog("Dispatcher", args.Exception);
            if (MainWindow == null || !MainWindow.IsVisible)
            {
                MessageBox.Show($"تعذر إقلاع المنظومة بأمان:\n{args.Exception.Message}", "Vivid Pulse", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
                Shutdown(1);
                return;
            }
            MessageBox.Show($"حدث خطأ غير متوقع (تم تسجيله في الصندوق الأسود):\n{args.Exception.Message}", "تنبيه المنظومة", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif

        var dbPath = ResolveWritableDatabasePath();
        _resolvedDbPath = dbPath;
        _resolvedRootDir = Path.GetDirectoryName(dbPath) ?? AppDomain.CurrentDomain.BaseDirectory;

        services.AddDbContextFactory<AppDbContext>(options =>
            options.UseSqlite($"Data Source={dbPath}")
                   .AddInterceptors(new SqliteDurabilityHelper.DurabilityConnectionInterceptor()));
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

        var storageOptions = new SecurityStorageOptions { SqliteDbPath = dbPath };
        services.AddSingleton(storageOptions);
        services.AddSingleton<ISecurityService, SecurityService>();
        services.AddSingleton<SecurityAuditService>();
        services.AddSingleton<TeamAuthService>();
        services.AddSingleton<SystemLockNotifier>();
        services.AddSingleton<IDesktopToastService, WpfDesktopToastService>();
        services.AddSingleton<IBiometricAuthService, WindowsHelloBiometricService>();
        services.AddSingleton<IAppShutdownService, WpfAppShutdownService>();
        services.AddSingleton<IFileShellService, WpfFileShellService>();
        services.AddSingleton<DocumentArchiveNotifier>();
        services.AddScoped<DocumentArchiveService>();
        services.AddSingleton<GitHubAutoUpdateService>();
        services.AddScoped<AdminPinService>();
        services.AddScoped<ContractService>();
        services.AddScoped<BackupService>();
        services.AddScoped<PdfReportService>();
        services.AddScoped<ClientPortalExportService>();
        services.AddSingleton<SupabaseCloudService>();
        services.AddSingleton<DynamicExtensionNotifier>();
        services.AddScoped<AgencyDynamicExtensionService>();
        services.AddScoped<ZaidAiService>();
        services.AddScoped<AppState>();

        _serviceProvider = services.BuildServiceProvider();
        Resources.Add("services", _serviceProvider);

        using (var scope = _serviceProvider.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var securityService = scope.ServiceProvider.GetRequiredService<ISecurityService>();
            DbInitializer.Initialize(dbContext, securityService);
        }

        base.OnStartup(e);

        SystemEvents.SessionSwitch += OnSystemSessionSwitch;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        SystemEvents.SessionEnding += OnWindowsSessionEnding;
        SessionEnding += OnAppSessionEnding;

        StartRollingBackupScheduler();

        var mainWindow = new MainWindow();
        mainWindow.Show();
    }

    private static string ResolveWritableDatabasePath()
    {
        return DatabasePathResolver.ResolveCanonicalDatabasePath(AppDomain.CurrentDomain.BaseDirectory);
    }

    private void StartRollingBackupScheduler()
    {
        _backupLoopCts = new CancellationTokenSource();
        var token = _backupLoopCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), token);
                try
                {
                    GitHubAutoUpdateService.CleanupUpdateArtifactsOnStartup(
                        _serviceProvider?.GetService<SecurityStorageOptions>()?.PrimaryDirectory);
                    if (!string.IsNullOrWhiteSpace(_resolvedRootDir))
                    {
                        GitHubAutoUpdateService.CleanupUpdateArtifactsOnStartup(_resolvedRootDir);
                    }
                }
                catch { }
                TryCreateRollingSnapshotIfDue(TimeSpan.FromHours(6));

                using var timer = new PeriodicTimer(TimeSpan.FromHours(2));
                while (await timer.WaitForNextTickAsync(token))
                {
                    TryCreateRollingSnapshotIfDue(TimeSpan.FromHours(2));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { WriteCrashLog("RollingBackup", ex); }
        }, token);
    }

    private void TryCreateRollingSnapshotIfDue(TimeSpan minAge)
    {
        if (_serviceProvider == null || string.IsNullOrEmpty(_resolvedRootDir) || string.IsNullOrEmpty(_resolvedDbPath)) return;
        try
        {
            var backupDir = Path.Combine(_resolvedRootDir, "backups");
            if (Directory.Exists(backupDir))
            {
                var latest = new DirectoryInfo(backupDir)
                    .GetFiles("auto_rolling_*.agb")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (latest != null && (DateTime.UtcNow - latest.LastWriteTimeUtc) < minAge)
                    return;
            }

            using var scope = _serviceProvider.CreateScope();
            var bk = scope.ServiceProvider.GetRequiredService<BackupService>();
            var sec = scope.ServiceProvider.GetRequiredService<ISecurityService>();
            SqliteDurabilityHelper.CheckpointWal(_resolvedDbPath, truncate: false);
            bk.CreateEncryptedBackup(_resolvedRootDir, sec, _resolvedDbPath, "auto_rolling_");
            bk.PruneRollingBackups(_resolvedRootDir, "auto_rolling_", keepCount: 7);
        }
        catch (Exception ex)
        {
            WriteCrashLog("Snapshot", ex);
        }
    }

    private void OnWindowsSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e)
    {
        PersistEmergencyState("Windows SessionEnding");
    }

    private void OnAppSessionEnding(object? sender, System.Windows.SessionEndingCancelEventArgs e)
    {
        PersistEmergencyState("App SessionEnding");
    }

    private void PersistEmergencyState(string reason)
    {
        try
        {
            if (!string.IsNullOrEmpty(_resolvedDbPath))
            {
                SqliteDurabilityHelper.CheckpointWal(_resolvedDbPath, truncate: true);
            }
            TryCreateRollingSnapshotIfDue(TimeSpan.FromMinutes(15));
        }
        catch (Exception ex)
        {
            WriteCrashLog(reason, ex);
        }
    }

    private void WriteCrashLog(string source, Exception ex)
    {
        try
        {
            var root = _resolvedRootDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VividPulse");
            var logDir = Path.Combine(root, "logs");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir, "crash.log");
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex.GetType().Name}: {ex.Message}");
            sb.AppendLine(ex.StackTrace);
            var inner = ex.InnerException;
            int depth = 0;
            while (inner != null && depth < 4)
            {
                sb.AppendLine($"  --> Inner[{depth}] {inner.GetType().Name}: {inner.Message}");
                sb.AppendLine(inner.StackTrace);
                inner = inner.InnerException;
                depth++;
            }
            sb.AppendLine("---");
            File.AppendAllText(logPath, sb.ToString());
        }
        catch { }
    }

    private void OnSystemSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff)
        {
            _serviceProvider?.GetService<SystemLockNotifier>()?.RequestLock("قفل تلقائي عند قفل شاشة ويندوز");
        }
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume)
        {
            if (!string.IsNullOrEmpty(_resolvedDbPath))
            {
                SqliteDurabilityHelper.CheckpointWal(_resolvedDbPath, truncate: false);
            }
            _serviceProvider?.GetService<SystemLockNotifier>()?.RequestLock("قفل تلقائي عند السبات/الاستيقاظ");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _backupLoopCts?.Cancel();
        _backupLoopCts?.Dispose();
        SystemEvents.SessionSwitch -= OnSystemSessionSwitch;
        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        SystemEvents.SessionEnding -= OnWindowsSessionEnding;
        SessionEnding -= OnAppSessionEnding;
        PersistEmergencyState("Normal OnExit");
        _serviceProvider?.Dispose();
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
