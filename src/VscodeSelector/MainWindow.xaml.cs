using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace VscodeSelector;

/// <summary>ProjectEntry の Edition/Remote を小文字ラベルへ変換する (設計 §8)。</summary>
public sealed class EditionLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not ProjectEntry e) return "";
        var label = e.Edition.ToString().ToLowerInvariant();
        if (e.Parsed.Remote != RemoteKind.None)
            label += " / " + (e.Parsed.RemoteLabel ?? e.Parsed.Remote.ToString()).ToLowerInvariant();
        return label;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>ProjectEntry の ProjectName からアイデンティコンを生成する。</summary>
public sealed class IdenticonConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is ProjectEntry e ? NameDecor.Identicon(e.Parsed.ProjectName) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>[ProjectEntry, ActiveHwnd] から、前面にある未最小化のウィンドウかを返す。</summary>
public sealed class IsActiveEntryConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is [ProjectEntry e, nint active] && active != 0 && e.Hwnd == active && !e.IsMinimized;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>同じ Compose 対象の稼働状態と操作中状態をボタンへ反映する。</summary>
public sealed class ComposeStateConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is [ProjectEntry entry, IReadOnlyDictionary<ComposeTarget, ComposeState> states] &&
           ComposeTarget.From(entry) is { } target && states.TryGetValue(target, out var state) &&
           (parameter as string == "Busy" ? state.IsBusy : state.IsRunning);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>メインウィンドウ (設計 §8)。</summary>
public partial class MainWindow : Window
{
    public static readonly RoutedUICommand ActivateIndexCommand = new("ActivateIndex", nameof(ActivateIndexCommand), typeof(MainWindow));
    public static readonly RoutedUICommand ActivateFocusedCommand = new("ActivateFocused", nameof(ActivateFocusedCommand), typeof(MainWindow));
    public static readonly RoutedUICommand MinimizeCommand = new("Minimize", nameof(MinimizeCommand), typeof(MainWindow));

    private const int GwlStyle = -16;
    private const int WsMaximizeBox = 0x00010000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint h, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED
    private const uint SwpFrameChanged = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020;

    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        CommandBindings.Add(new CommandBinding(ActivateIndexCommand, (_, e) =>
        {
            if (e.Parameter is string s && int.TryParse(s, out var i) && i >= 0 && i < _vm.Entries.Count)
                _vm.Activate(_vm.Entries[i]);
        }));
        CommandBindings.Add(new CommandBinding(ActivateFocusedCommand, (_, _) =>
        {
            if (Keyboard.FocusedElement is Button { DataContext: ProjectEntry pe }) _vm.Activate(pe);
        }));
        CommandBindings.Add(new CommandBinding(MinimizeCommand, (_, _) => WindowState = WindowState.Minimized));
        Root.SizeChanged += (_, e) => PlaceGripBar(e.NewSize);
        // 右端の余白をなくすため、ボタン幅を一覧の幅いっぱいに広げる。
        ListScroll.SizeChanged += (_, e) => EntriesList.Tag = LayoutMath.CellWidth(e.NewSize.Width);
        _vm.Entries.CollectionChanged += (_, e) =>
        {
            if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove
                or NotifyCollectionChangedAction.Reset) ScheduleFit();
        };
        Loaded += (_, _) => ScheduleFit();
        StateChanged += (_, _) => ScheduleFit();
        DpiChanged += (_, _) => ScheduleFit();
    }

    /// <summary>擬似バーを短辺へ置く: 横長なら左端 (縦バー)、縦長なら上端 (横バー)。</summary>
    private void PlaceGripBar(Size size)
    {
        bool vertical = size.Width >= size.Height;
        DockPanel.SetDock(GripBar, vertical ? Dock.Left : Dock.Top);
        GripBar.Width = vertical ? Constants.StatusBarHeight : double.NaN;
        GripBar.Height = vertical ? double.NaN : Constants.StatusBarHeight;
        CloseButton.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        CloseButton.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
        MinWidth = vertical ? Constants.MinWidthWithSideBar : Constants.MinWidth;
    }

    private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    /// <summary>ボタン上で押した位置。しきい値以上動いたらドラッグ移動に切り替える (クリックと両立させるため)。</summary>
    private Point? _buttonDragStart;
    private bool _suppressClick;

    /// <summary>一覧の余白でのドラッグ移動。ScrollViewer がクリックを処理済みにするため Preview で拾う。ボタン上は移動開始を保留する。</summary>
    private void OnContentMouseDown(object sender, MouseButtonEventArgs e)
    {
        _buttonDragStart = null;
        _suppressClick = false;
        if (e.ButtonState != MouseButtonState.Pressed) return;
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sender; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ButtonBase)
            {
                _buttonDragStart = e.GetPosition(this);
                return;
            }
        }
        DragMove();
    }

    private void OnContentMouseMove(object sender, MouseEventArgs e)
    {
        if (_buttonDragStart is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _buttonDragStart = null;
            return;
        }
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _buttonDragStart = null;
        _suppressClick = true;
        // ボタンがマウスをキャプチャしたままだと DragMove のシステム移動ループが始まらない。
        Mouse.Capture(null);
        DragMove();
        // 後続のキー操作 (Space) によるクリックまで抑止しないよう、溜まった入力の処理後に解除する。
        Dispatcher.BeginInvoke(() => _suppressClick = false, DispatcherPriority.Background);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // 最大化不要: キャプションのダブルクリックや Win+↑ で最大化されないようにする。
        nint hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GwlStyle, GetWindowLong(hwnd, GwlStyle) & ~WsMaximizeBox);
        // スタイル変更後にフレームを再計算しないと、初回アクティブ化で古いキャプションボタンが描かれ残る。
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpFrameChanged);
        HwndSource.FromHwnd(hwnd).AddHook(WndProc);
    }

    private const int WmSizing = 0x0214;
    private const int WmExitSizeMove = 0x0232;
    private bool _resizing;

    /// <summary>ドラッグ移動・リサイズの完了後 (サイズ補正の後) に発火する。</summary>
    public event Action? MoveSizeEnded;

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmSizing) _resizing = true;
        else if (msg == WmExitSizeMove)
        {
            if (_resizing)
            {
                _resizing = false;
                _snapPending = true;
            }
            // モニターをまたぐ移動後も、移動先の倍率で収まるか再確認する。
            ScheduleFit();
            // サイズ補正 (Loaded 優先度) の結果を含めるため、それより低い優先度で通知する。
            Dispatcher.BeginInvoke(() => MoveSizeEnded?.Invoke(), DispatcherPriority.Background);
        }
        return 0;
    }

    private int _lastFittedCount;
    private bool _fitPending;
    private bool _snapPending;

    // 差分適用中の削除・追加をまとめ、レイアウト後の件数で判定する。
    // 最小化中・リサイズ中は前回の件数を維持し、復元・操作完了時に再判定する。
    private void ScheduleFit()
    {
        if (_fitPending) return;
        _fitPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _fitPending = false;
            if (!_resizing && WindowState == WindowState.Normal && IsVisible) FitEntries();
        }, DispatcherPriority.Loaded);
    }

    private void FitEntries()
    {
        var list = new Size(ListScroll.ActualWidth, ListScroll.ActualHeight);
        int count = _vm.Entries.Count;
        var fit = LayoutMath.FitListSize(list, count, _snapPending || count < _lastFittedCount);
        _snapPending = false;
        _lastFittedCount = count;
        if (fit == list) return;
        var size = LayoutMath.WindowSizeFor(fit);
        // VirtualScreen と Window.Left は混在 DPI で基準が異なる。位置・作業領域は物理 px で扱う。
        nint hwnd = new WindowInteropHelper(this).Handle;
        const uint monitorDefaultToNearest = 2;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (GetWindowRect(hwnd, out var rect) &&
            GetMonitorInfo(MonitorFromWindow(hwnd, monitorDefaultToNearest), ref info))
        {
            var work = info.Work;
            var bounds = LayoutMath.PlaceWindow(new Point(rect.Left, rect.Top),
                new Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top),
                size, VisualTreeHelper.GetDpi(this));
            const uint noZOrderOrActivation = 0x0004 | 0x0010;
            if (SetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, noZOrderOrActivation))
                return;
        }
        Width = size.Width;
        Height = size.Height;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private async void OnEntryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectEntry pe }) return;
        // ボタンからドラッグ移動した直後は、離した位置がボタン上でもクリック扱いにしない。
        if (_suppressClick)
        {
            _suppressClick = false;
            return;
        }
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) ==
            (ModifierKeys.Control | ModifierKeys.Shift))
            await _vm.ToggleComposeAsync(pe);
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            _vm.OpenFolder(pe, () => MessageBox.Show(this,
                $"{pe.Edition} のウィンドウタイトルにフォルダのパスがありません。\n" +
                "settings.json の window.title にパス表示 " + Constants.PathMarker + " を追加しますか？\n" +
                "(変更前のファイルは .bak として保存します)",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        else
            _vm.Activate(pe);
    }
}
