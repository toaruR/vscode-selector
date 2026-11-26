using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace VscodeSelector;

/// <summary>コンポーネントを組み立てて起動する (設計 §3, §8)。</summary>
public partial class App : Application
{
    private UpdateScheduler? _scheduler;
    private WinEventChangeNotifier? _notifier;
    private ForegroundTracker? _foreground;
    private SingleInstance? _instance;
    private MainViewModel? _viewModel;
    private DispatcherTimer? _composeTimer;
    // タイマースレッドから参照するため UI スレッドで StateChanged 時に更新する。
    private volatile bool _minimized;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 既に起動済みなら既存ウィンドウを前面に出させて終了する。前面化を許可してから通知する。
        _instance = SingleInstance.TryAcquire(beforeSignal: () => AllowSetForegroundWindow(AsfwAny));
        if (_instance is null)
        {
            Shutdown();
            return;
        }
        var logger = new FileLogger(FileLogger.DefaultDirectory);
        var options = OptionsLoader.Load(OptionsLoader.DefaultPath, logger);
        var enumerator = new Win32WindowEnumerator(options.ExtraProcessNames, s => logger.Debug(s));
        var parser = new TitleParser();
        var activator = new WindowActivator();
        var clock = new SystemClock();
        _notifier = new WinEventChangeNotifier();
        var foreground = _foreground = new ForegroundTracker();

        MainWindow? window = null;
        var vm = _viewModel = new MainViewModel(enumerator, parser, activator, clock, options,
            requestMinimize: options.HideOnActivate
                ? () => window!.WindowState = WindowState.Minimized
                : null,
            uiDispatch: a => Dispatcher.BeginInvoke(a),
            logger: logger,
            previousForeground: () => foreground.LastExternal,
            compose: new DockerComposeService());
        window = new MainWindow(vm) { Topmost = options.Topmost };
        foreground.Changed += vm.RefreshActive;
        vm.RefreshActive();
        window.StateChanged += (_, _) => _minimized = window.WindowState == WindowState.Minimized;
        RestorePlacement(window, logger);
        // 終了時だけだとシャットダウンや強制終了で失われるため、移動・リサイズ完了時にも保存する。
        void SavePlacement() => WindowPlacementStore.Save(WindowPlacementStore.DefaultPath,
            window.WindowState == WindowState.Normal
                ? new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)
                : window.RestoreBounds,
            logger);
        window.Closing += (_, _) => SavePlacement();
        window.MoveSizeEnded += SavePlacement;
        SessionEnding += (_, _) => SavePlacement();
        _scheduler = new UpdateScheduler(_notifier, clock, vm.OnChanged, () => _minimized, logger);
        MainWindow = window;
        _instance.ListenShowRequests(() => Dispatcher.BeginInvoke(() =>
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }));
        window.Show();
        vm.OnChanged();
        _composeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _composeTimer.Tick += async (_, _) => await vm.RefreshComposeAsync();
        _composeTimer.Start();
        Dispatcher.BeginInvoke(async () => await vm.RefreshComposeAsync());
        _scheduler.Start();
    }

    /// <summary>前回終了時の位置とサイズを復元する。画面外になる場合は既定位置のまま。</summary>
    private static void RestorePlacement(Window window, ILogger logger)
    {
        if (WindowPlacementStore.Load(WindowPlacementStore.DefaultPath, logger) is not { } r) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!WindowPlacementStore.IsVisible(r, screen))
        {
            logger.Info("saved window placement is off-screen; using default");
            return;
        }
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = r.Left;
        window.Top = r.Top;
        window.Width = r.Width;
        window.Height = r.Height;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _scheduler?.Dispose();
        _composeTimer?.Stop();
        _viewModel?.Dispose();
        _notifier?.Dispose();
        _foreground?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private const uint AsfwAny = unchecked((uint)-1);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
}
