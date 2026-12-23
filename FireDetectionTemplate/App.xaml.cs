using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using FireDetectionTemplate.Models;
using FireDetectionTemplate.Services;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Modules;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Diagnostics;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Display;
using FireDetectionTemplate.Services.History;
using FireDetectionTemplate.Services.Monitoring;
using FireDetectionTemplate.Services.Navigation;
using FireDetectionTemplate.Services.Security;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Services.Storage.Migrations;
using FireDetectionTemplate.ViewModels;
using FireDetectionTemplate.ViewModels.Alarms;
using FireDetectionTemplate.ViewModels.Dialogs;
using FireDetectionTemplate.ViewModels.Display;
using FireDetectionTemplate.ViewModels.History;
using FireDetectionTemplate.ViewModels.Monitoring;
using FireDetectionTemplate.ViewModels.Settings;
using FireDetectionTemplate.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;

namespace FireDetectionTemplate;

/// <summary>
/// 시작·종료 순서, DI 등록, 전역 예외 기록을 담당합니다.
/// </summary>
/// <remarks>
/// 시작 순서: 로그 → 중복 실행 검사 → 직전 비정상 종료 확인 → DB 스키마 → 호스트(백그라운드 서비스) → 메인 창.
/// </remarks>
public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private IHost? _host;
    private AppLifecycleMonitor? _lifecycleMonitor;
    private string _exitReason = "알 수 없음";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Log.Logger = CreateLogger();
        RegisterGlobalExceptionHandlers();
        Log.Information("프로세스 시작 (PID {ProcessId}, 버전 {Version}, 실행 폴더 {BaseDirectory})",
            Environment.ProcessId, GetAppVersion(), AppPaths.BaseDirectory);

        if (!TryAcquireSingleInstance())
        {
            _exitReason = "중복 실행";
            Log.Warning("이미 실행 중인 프로그램이 있어 이 프로세스를 종료합니다 (실행 중인 프로그램은 영향 없음)");
            MessageBox.Show($"{AppInfo.ProductName}이(가) 이미 실행 중입니다.", "알림", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        try
        {
            _lifecycleMonitor = new AppLifecycleMonitor(AppPaths.DataDirectory, TimeProvider.System);
            RunSession? previous = _lifecycleMonitor.Start(Environment.ProcessId);
            if (previous != null)
            {
                Log.Warning("직전 실행이 정상 종료되지 않았습니다 (PID {ProcessId}, 시작 {StartedAt:yyyy-MM-dd HH:mm:ss}). 강제 종료, 전원 차단, 크래시 가능성이 있습니다",
                    previous.ProcessId, previous.StartedAt);
            }

            bool mute = e.Args.Any(a => string.Equals(a, "--mute", StringComparison.OrdinalIgnoreCase));
            _host = CreateHost(mute);

            int schemaVersion = _host.Services.GetRequiredService<IDatabaseInitializer>().Initialize();
            Log.Information("DB 준비 완료 ({DatabasePath}, 스키마 v{SchemaVersion})", AppPaths.AppDatabasePath, schemaVersion);

            _host.Services.GetRequiredService<IMonitoringConfigService>().Load();
            _host.Services.GetRequiredService<IStorageSettingsService>().Load();
            _host.Services.GetRequiredService<IDisplaySettingsService>().Load();

            // 재시작 전에 확인하지 않은 화재를 감시 시작 전에 되살린다 (부저가 다시 울림)
            _host.Services.GetRequiredService<AlarmService>().RestorePendingFires();

            await _host.StartAsync();

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            mainWindow.DataContext = _host.Services.GetRequiredService<MainViewModel>();
            mainWindow.Closed += (_, _) =>
            {
                if (_exitReason == "알 수 없음") _exitReason = "사용자 종료";
            };

            _host.Services.GetRequiredService<MonitoringBoardViewModel>().Start(); // 감시 화면 1초 갱신 (UI 스레드)
            _host.Services.GetRequiredService<AlarmPanelViewModel>().Start(); // 경보 변화 즉시 반영 (UI 스레드)
            MainWindow = mainWindow;
            mainWindow.Show();
            Log.Information("메인 창 표시");
        }
        catch (Exception ex)
        {
            _exitReason = $"시작 실패: {ex.GetType().Name}";
            Log.Fatal(ex, "시작 중 오류가 발생해 프로그램을 종료합니다");
            MessageBox.Show(
                $"프로그램을 시작하지 못했습니다.\n\n{ex.Message}\n\n자세한 내용은 Logs 폴더의 로그 파일을 확인하세요.",
                "시작 오류",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _exitReason = e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "Windows 로그오프" : "Windows 종료 또는 재시작";
        Log.Information("{ExitReason} 감지", _exitReason);

        // Windows 종료 중에는 확인 창을 띄우지 않고 바로 닫히게 한다 (종료를 막지 않음).
        _host?.Services.GetService<MainViewModel>()?.AllowClose();

        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_host != null)
        {
            try
            {
                // AGENTS.md 4절의 UI 스레드 대기 금지에 대한 예외: 프로세스가 끝나기 전에 백그라운드 서비스(수신·저장)를
                // 정리해야 하므로 종료 시점에 한해 기다린다. Task.Run으로 감싸 UI 스레드로 돌아오려는 continuation과 교착되지 않게 한다.
                if (!Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(5))).Wait(TimeSpan.FromSeconds(6)))
                {
                    Log.Warning("백그라운드 서비스 정리가 시간 안에 끝나지 않았습니다");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "백그라운드 서비스 정리 중 오류");
            }
            finally
            {
                _host.Dispose();
                _host = null;
            }
        }

        try
        {
            _lifecycleMonitor?.CompleteExit();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "실행 표식 정리 실패 (다음 시작 때 비정상 종료로 기록될 수 있음)");
        }

        Log.Information("프로그램 종료 (종료 코드 {ExitCode}, 사유: {ExitReason})", e.ApplicationExitCode, _exitReason);
        Log.CloseAndFlush();

        if (_singleInstanceMutex != null)
        {
            _singleInstanceMutex.ReleaseMutex();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    /// <param name="mute">실행 옵션 --mute: 부저를 내지 않음 (개발·시험용)</param>
    private static IHost CreateHost(bool mute)
    {
        // 작업 폴더가 아니라 실행 파일 폴더를 기준으로 설정 파일 등을 찾는다.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppPaths.BaseDirectory,
        });

        builder.Services.AddSerilog();

        ConfigureServices(builder.Services, mute);

        return builder.Build();
    }

    private static void ConfigureServices(IServiceCollection services, bool mute)
    {
        // 공통
        services.AddSingleton(TimeProvider.System);

        // DB
        services.AddSingleton(_ => new DuckDbConnectionFactory(AppPaths.AppDatabasePath));
        services.AddSingleton<IDbConnectionFactory>(sp => sp.GetRequiredService<DuckDbConnectionFactory>());
        services.AddSingleton<IDatabaseInitializer>(sp => new DatabaseInitializer(
            sp.GetRequiredService<IDbConnectionFactory>(),
            AppDbMigrations.All,
            sp.GetRequiredService<ILogger<DatabaseInitializer>>(),
            sp.GetRequiredService<TimeProvider>()));

        // 감시 설정·보안
        services.AddSingleton<MonitoringConfigRepository>();
        services.AddSingleton<IMonitoringConfigService, MonitoringConfigService>();
        services.AddSingleton<ISettingsPasswordService, SettingsPasswordService>();
        services.AddSingleton<IDisplaySettingsService>(sp => new DisplaySettingsService(
            sp.GetRequiredService<MonitoringConfigRepository>(), AppPaths.DataDirectory, sp.GetRequiredService<ILogger<DisplaySettingsService>>()));

        // 저장 (이벤트·경보 정밀 기록은 app.duckdb, 1분 측정값은 월별 파일).
        // 처리 루프보다 먼저 등록해, 종료할 때 처리 루프가 멈춘 뒤 남은 것을 쓰고 멈추게 한다 (호스트는 등록 역순으로 멈춤).
        services.AddSingleton<IStorageSettingsService, StorageSettingsService>();
        services.AddSingleton<ISettingsFileService, SettingsFileService>();
        services.AddSingleton<IDiskSpace, DriveDiskSpace>();
        services.AddSingleton<IStorageUsageReader, StorageUsageReader>();
        services.AddSingleton<EventRepository>();
        services.AddSingleton<EventRecorder>();
        services.AddSingleton<IAlarmStore>(sp => sp.GetRequiredService<EventRecorder>());
        services.AddSingleton<IAlarmSampleSink>(sp => sp.GetRequiredService<EventRecorder>());
        services.AddHostedService(sp => sp.GetRequiredService<EventRecorder>());
        services.AddSingleton(sp => new TelemetryFileStore(
            AppPaths.TelemetryDirectory, AppPaths.SummaryDirectory,
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<TelemetryFileStore>>()));
        services.AddSingleton(sp => new TelemetryMaintenance(
            AppPaths.TelemetryDirectory, AppPaths.SummaryDirectory, sp.GetRequiredService<IDiskSpace>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<TelemetryMaintenance>>()));
        services.AddSingleton<TelemetryRecorder>();
        services.AddSingleton<ITelemetrySink>(sp => sp.GetRequiredService<TelemetryRecorder>());
        services.AddHostedService(sp => sp.GetRequiredService<TelemetryRecorder>());

        // 조회 (이벤트, 온도 추이)
        services.AddSingleton<IEventHistoryService, EventHistoryService>();
        services.AddSingleton<ITrendHistoryService>(sp => new TrendHistoryService(
            AppPaths.TelemetryDirectory, AppPaths.SummaryDirectory,
            sp.GetRequiredService<IDbConnectionFactory>(), sp.GetRequiredService<ILogger<TrendHistoryService>>()));

        // 통신 수신 (프로토콜·전송 방식은 구현체를 추가 등록해 늘린다)
        services.AddSingleton<IProtocolHandler, CrpProtocolHandler>();
        services.AddSingleton<IChannelTransportFactory, ChannelTransportFactory>();
        services.AddSingleton<IReceptionQueue, ReceptionQueue>();
        services.AddSingleton<ReceptionHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<ReceptionHostedService>());
        services.AddSingleton<IDeviceCommandSender>(sp => sp.GetRequiredService<ReceptionHostedService>()); // 수신 연결로 명령도 보냄
        services.AddSingleton<IDetectorResetService, DetectorResetService>();

        // 통신 모듈(위즈넷) 설정: 설정 화면에서 누를 때만 동작하며 수신과는 따로 돈다
        services.AddSingleton<IConnectedDeviceReader>(sp => sp.GetRequiredService<ReceptionHostedService>());
        services.AddSingleton<INetworkModuleService>(sp => new WiznetModuleService(
            UdpModuleSocket.GetAdapters, address => new UdpModuleSocket(address), ModuleTiming.Default,
            sp.GetRequiredService<ILogger<WiznetModuleService>>()));

        // 판정·상태 관리 (이벤트 처리기는 추가 등록해 늘린다: 7단계 경보, 8단계 저장)
        services.AddSingleton<IDetectorEvaluator, DetectorEvaluator>();
        services.AddSingleton<MonitoringStateEngine>();
        services.AddSingleton<IMonitoringStateReader>(sp => sp.GetRequiredService<MonitoringStateEngine>());
        services.AddSingleton<IMonitoringEventHandler, MonitoringEventLogger>();
        services.AddHostedService<MonitoringStateService>();

        // 경보 (화재 팝업·부저·알림 목록). 부저 외 출력(경광등 등)은 IBuzzer 구현체를 추가한다.
        if (mute) services.AddSingleton<IBuzzer, MutedBuzzer>();
        else services.AddSingleton<IBuzzer, SoundBuzzer>();
        services.AddSingleton<AlarmService>();
        services.AddSingleton<IAlarmService>(sp => sp.GetRequiredService<AlarmService>());
        services.AddSingleton<IMonitoringEventHandler>(sp => sp.GetRequiredService<AlarmService>());
        services.AddSingleton<IMonitoringEventHandler>(sp => sp.GetRequiredService<EventRecorder>()); // 이벤트 저장

        // 화면 전환·다이얼로그
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IPasswordPromptService, PasswordPromptService>();
        services.AddSingleton<IFilePickerService, FilePickerService>();
        services.AddSingleton<IDetectorPickerService, DetectorPickerService>();

        // ViewModels (상태를 유지하는 화면은 Singleton, 들어갈 때마다 새로 읽는 화면은 Transient)
        services.AddSingleton<MonitoringBoardViewModel>(); // 상태판·상단 요약 공용 (1초 갱신은 메인 창을 띄울 때 시작)
        services.AddSingleton<AlarmPanelViewModel>(); // 경보 팝업·알림 (메인 창을 띄울 때 시작)
        services.AddSingleton<BrandViewModel>(); // 상단 바 로고·이름 (설정 화면 미리보기와 공용)
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<OverviewViewModel>();
        services.AddSingleton<EventHistoryViewModel>();
        services.AddSingleton<TrendHistoryViewModel>();
        services.AddSingleton<HistoryViewModel>(); // 조회 조건을 유지하고, 들어올 때마다 다시 조회
        services.AddTransient<ModuleSettingsViewModel>();
        services.AddTransient<SettingsViewModel>();

        // Views
        services.AddSingleton<MainWindow>();
    }

    private static Serilog.ILogger CreateLogger()
    {
        return new LoggerConfiguration()
#if DEBUG
            .MinimumLevel.Debug()
#else
            .MinimumLevel.Information()
#endif
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("SourceContext", nameof(App)) // ILogger<T>로 남긴 로그는 자기 출처가 우선한다
            .WriteTo.File(
                Path.Combine(AppPaths.LogDirectory, "app-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 90,
                fileSizeLimitBytes: 100 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private bool TryAcquireSingleInstance()
    {
        var mutex = new Mutex(initiallyOwned: true, AppInfo.SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return false;
        }

        _singleInstanceMutex = mutex;
        return true;
    }

    private void RegisterGlobalExceptionHandlers()
    {
        // UI 스레드 예외: 관제를 멈추지 않도록 처리된 것으로 표시하고 기록만 한다.
        // (확인 창을 띄우면 같은 오류가 반복될 때 창이 계속 쌓인다)
        DispatcherUnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "UI 스레드에서 처리되지 않은 예외");
            e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "처리되지 않은 예외 (프로세스 종료 여부: {IsTerminating})", e.IsTerminating);
            if (e.IsTerminating)
            {
                Log.CloseAndFlush();
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "관찰되지 않은 Task 예외");
            e.SetObserved();
        };
    }

    private static string GetAppVersion()
        => Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "알 수 없음";
}
