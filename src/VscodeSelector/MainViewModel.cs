using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Collections.Concurrent;

namespace VscodeSelector;

/// <summary>列挙→解析→区別→並べ替え→差分適用を行う ViewModel (設計 §5.3, §6, §7-6)。</summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    public const string EnumerationWarning = "ウィンドウ一覧の取得に失敗しました。前回の一覧を表示しています。";
    public const string ForegroundBlockedMessage = "前面に出せませんでした。タスクバーから切り替えてください。";
    public const string FolderUnavailableMessage = "このウィンドウはローカルのフォルダを開いていません。";
    public const string FolderSetupDoneMessage = "設定しました。タイトルが更新されたらもう一度 Shift+クリックしてください。";
    public const string FolderSetupFailedMessage = "settings.json を更新できませんでした。ログを確認してください。";

    private readonly IWindowEnumerator _enumerator;
    private readonly ITitleParser _parser;
    private readonly IWindowActivator _activator;
    private readonly IClock _clock;
    private readonly Options _options;
    private readonly Action? _requestMinimize;
    private readonly Action<Action> _ui;
    private readonly ILogger? _logger;
    private readonly Func<nint>? _previousForeground;
    private readonly object _gate = new();
    private readonly Dictionary<nint, int> _sequenceMap = new();
    private IDisposable? _toastTimer;
    private string? _toast;
    private string? _warning;
    private int _toastVersion;
    private readonly IDockerComposeService? _compose;
    private readonly CancellationTokenSource _composeCancellation = new();
    private readonly ConcurrentDictionary<ComposeTarget, SemaphoreSlim> _composeGates = new();
    private readonly HashSet<ComposeTarget> _composeBusy = new();
    private readonly Dictionary<ComposeTarget, string> _composeErrors = new();
    private int _composeRefreshing;
    private bool _disposed;

    public MainViewModel(IWindowEnumerator enumerator, ITitleParser parser, IWindowActivator activator,
        IClock clock, Options options, Action? requestMinimize = null,
        Action<Action>? uiDispatch = null, ILogger? logger = null, Func<nint>? previousForeground = null,
        IDockerComposeService? compose = null)
    {
        _enumerator = enumerator;
        _parser = parser;
        _activator = activator;
        _clock = clock;
        _options = options;
        _requestMinimize = requestMinimize;
        _ui = uiDispatch ?? (a => a());
        _logger = logger;
        _previousForeground = previousForeground;
        _compose = compose;
    }

    public ObservableCollection<ProjectEntry> Entries { get; } = new();

    /// <summary>ステータスバー表示。トースト優先、次に警告、無ければ空。</summary>
    public string StatusText => _toast ?? _warning ?? "";

    /// <summary>強調表示する前面 VS Code の Hwnd (押す前の前面ウィンドウ)。無ければ 0。</summary>
    public nint ActiveHwnd { get; private set; }

    /// <summary>UI スレッドでスナップショットを置換し、同じフォルダの全ボタンへ反映する。</summary>
    public IReadOnlyDictionary<ComposeTarget, ComposeState> ComposeStates { get; private set; }
        = new Dictionary<ComposeTarget, ComposeState>();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Ctrl+Shift+クリック。最新の状態を WSL で確認してから起動・停止する。</summary>
    public async Task ToggleComposeAsync(ProjectEntry entry)
    {
        if (_disposed || _compose is null) return;
        var target = ComposeTarget.From(entry);
        if (target is null)
        {
            ShowToast(entry.Parsed.FolderPath is null
                ? "フォルダのパスがありません。Shift+クリックでタイトルのパス表示を設定してください。"
                : "このフォルダは WSL の Compose 操作に対応していません。");
            return;
        }
        // 同一フォルダの別ボタンからも二重に切り替えない。
        if (!_composeBusy.Add(target)) return;
        SetComposeState(target, new(ComposeStates.GetValueOrDefault(target)?.IsRunning ?? false, true));
        ShowToast("Compose の状態を確認して起動・停止しています…");
        var gate = _composeGates.GetOrAdd(target, _ => new SemaphoreSlim(1, 1));
        bool entered = false;
        try
        {
            await gate.WaitAsync(_composeCancellation.Token);
            entered = true;
            var result = await _compose.ExecuteAsync(target, true, _composeCancellation.Token);
            _ui(() =>
            {
                if (_disposed) return;
                _composeErrors.Remove(target);
                SetComposeState(target, new(result.IsRunning, true));
                ShowToast(result.File is null ? "フォルダ内に docker-compose.yml が見つかりません。"
                    : result.Action == "stop" ? "Compose の停止操作が完了しました。"
                    : result.IsRunning ? "Compose のコンテナを起動しました。"
                    : "起動操作は完了しましたが、稼働中のコンテナはありません。ログを確認してください。");
            });
        }
        catch (OperationCanceledException) when (_composeCancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _ui(() =>
            {
                if (_disposed) return;
                ReportComposeError(target, ex);
                ShowToast("Compose の操作に失敗しました。WSL・Docker の状態とログを確認してください。");
            });
        }
        finally
        {
            if (entered) gate.Release();
            _ui(() =>
            {
                _composeBusy.Remove(target);
                if (!_disposed)
                    SetComposeState(target, new(ComposeStates.GetValueOrDefault(target)?.IsRunning ?? false));
            });
        }
    }

    /// <summary>UI スレッドから起動する非同期ポーリング。前回確認中・操作中の重複は避ける。</summary>
    public async Task RefreshComposeAsync()
    {
        if (_disposed || _compose is null || Interlocked.Exchange(ref _composeRefreshing, 1) != 0) return;
        try
        {
            var targets = Entries.Select(ComposeTarget.From).OfType<ComposeTarget>().Distinct().ToArray();
            foreach (var target in targets)
            {
                var gate = _composeGates.GetOrAdd(target, _ => new SemaphoreSlim(1, 1));
                if (!await gate.WaitAsync(0, _composeCancellation.Token)) continue;
                try
                {
                    var result = await _compose.ExecuteAsync(target, false, _composeCancellation.Token);
                    _ui(() =>
                    {
                        if (_disposed || _composeBusy.Contains(target)) return;
                        _composeErrors.Remove(target);
                        SetComposeState(target, new(result.IsRunning));
                    });
                }
                catch (OperationCanceledException) when (_composeCancellation.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _ui(() =>
                    {
                        if (!_disposed && !_composeBusy.Contains(target)) ReportComposeError(target, ex);
                    });
                }
                finally { gate.Release(); }
            }
            _ui(() =>
            {
                if (_disposed) return;
                var live = Entries.Select(ComposeTarget.From).OfType<ComposeTarget>().ToHashSet();
                ComposeStates = ComposeStates.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ComposeStates)));
            });
        }
        catch (OperationCanceledException) when (_composeCancellation.IsCancellationRequested) { }
        finally { Interlocked.Exchange(ref _composeRefreshing, 0); }
    }

    private void SetComposeState(ComposeTarget target, ComposeState state)
    {
        var states = new Dictionary<ComposeTarget, ComposeState>(ComposeStates) { [target] = state };
        ComposeStates = states;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ComposeStates)));
    }

    private void ReportComposeError(ComposeTarget target, Exception error)
    {
        if (_composeErrors.GetValueOrDefault(target) != error.Message)
            _logger?.Warn($"Compose failed ({target.Distro ?? "default WSL"}: {target.Folder}): {error.Message}");
        _composeErrors[target] = error.Message;
        // 確認できない状態で古い緑枠を残さない。
        SetComposeState(target, new(false, _composeBusy.Contains(target)));
    }

    public void Dispose()
    {
        _disposed = true;
        _composeCancellation.Cancel();
        _toastTimer?.Dispose();
    }

    /// <summary>前面ウィンドウの変化時に UI スレッドから呼ぶ。</summary>
    public void RefreshActive()
    {
        var hwnd = _previousForeground?.Invoke() ?? 0;
        if (hwnd == ActiveHwnd) return;
        ActiveHwnd = hwnd;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveHwnd)));
    }

    /// <summary>背景スレッドから呼ばれる。例外を投げない。</summary>
    public void OnChanged()
    {
        lock (_gate)
        {
            IReadOnlyList<RawWindow> raw;
            try
            {
                raw = _enumerator.Enumerate();
            }
            catch (EnumerationException ex)
            {
                _logger?.Warn($"EnumWindows failed: {ex.Win32Error}");
                _ui(() => SetWarning(EnumerationWarning));
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger?.Warn($"enumeration failed: {ex.Message}");
                _ui(() => SetWarning(EnumerationWarning));
                return;
            }

            var entries = new List<ProjectEntry>(raw.Count);
            foreach (var w in raw)
            {
                var parsed = _parser.Parse(w.Title, _options);
                entries.Add(new ProjectEntry(w.Hwnd, w.ProcessId, EditionOf(w.ProcessName),
                    parsed.ProjectName, w.Title, parsed, w.IsMinimized));
            }

            var live = new HashSet<nint>(entries.Select(e => e.Hwnd));
            foreach (var k in _sequenceMap.Keys.Where(k => !live.Contains(k)).ToList())
                _sequenceMap.Remove(k);

            IReadOnlyList<ProjectEntry> desired = Disambiguator.Apply(entries, _sequenceMap);
            if (_options.SortOrder == SortOrder.Name)
            {
                // OrderBy は安定ソート
                desired = desired.OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            }

            _ui(() =>
            {
                ProjectEntryDiff.Apply(Entries, desired);
                SetWarning(null);
            });
        }
    }

    public void Activate(ProjectEntry e)
    {
        var className = WindowFilter.RequiredClassName;
        // 押す前から前面だった VS Code はトグルとして最小化する。
        if (_previousForeground?.Invoke() == e.Hwnd && _activator.TryMinimize(e.Hwnd, e.ProcessId, className))
            return;
        var result = _activator.Activate(e.Hwnd, e.ProcessId, className);
        switch (result)
        {
            case ActivationResult.Success:
                if (_options.HideOnActivate) _requestMinimize?.Invoke();
                break;
            case ActivationResult.WindowGone:
                _ui(() =>
                {
                    var cur = Entries.FirstOrDefault(x => x.Hwnd == e.Hwnd);
                    if (cur is not null) Entries.Remove(cur);
                });
                OnChanged();
                break;
            case ActivationResult.ForegroundBlocked:
                _ui(() => ShowToast(ForegroundBlockedMessage));
                break;
        }
    }

    /// <summary>
    /// Shift+クリック: プロジェクトのフォルダをエクスプローラーで開く (ワークスペースはファイルを選択表示)。
    /// タイトルにパス表示が無ければ confirmSetup で確認し、エディタの settings.json に追加する。UI スレッドから呼ぶ。
    /// </summary>
    public void OpenFolder(ProjectEntry e, Func<bool> confirmSetup)
    {
        var path = e.Parsed.FolderPath;
        if (path is null)
        {
            if (!confirmSetup()) return;
            var errors = TitlePathSettings.Install(TitlePathSettings.SettingsFiles(e.Edition), _logger);
            ShowToast(errors.Count == 0 ? FolderSetupDoneMessage : FolderSetupFailedMessage);
            return;
        }
        // リモートの rootPath はリモート側のパス。WSL は \\wsl.localhost 経由で開け、それ以外はローカルの同名パスと取り違えるため開かない。
        path = e.Parsed.Remote switch
        {
            _ when path.Length == 0 => null,
            RemoteKind.None => path,
            RemoteKind.Wsl when WslPath.Distro(e.Parsed.RemoteLabel) is { } distro
                => WslPath.ToWindows(distro, path, d => WslPath.Home(d, _logger)),
            _ => null,
        };
        if (path is null)
        {
            ShowToast(FolderUnavailableMessage);
            return;
        }
        string? args = Directory.Exists(path) ? $"\"{path}\""
            : File.Exists(path) ? $"/select,\"{path}\""
            : null;
        if (args is null)
        {
            ShowToast(FolderUnavailableMessage);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger?.Warn($"explorer start failed ({path}): {ex.Message}");
        }
    }

    private void ShowToast(string message)
    {
        _toastTimer?.Dispose();
        int version = ++_toastVersion;
        _toast = message;
        RaiseStatus();
        _toastTimer = _clock.Schedule(Constants.ToastMs, () => _ui(() =>
        {
            if (version != _toastVersion) return;
            _toast = null;
            RaiseStatus();
        }));
    }

    private void SetWarning(string? message)
    {
        if (_warning == message) return;
        _warning = message;
        RaiseStatus();
    }

    private void RaiseStatus() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));

    private static VsCodeEdition EditionOf(string processName)
    {
        var n = processName ?? "";
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        if (n.Equals("Code - Insiders", StringComparison.OrdinalIgnoreCase)) return VsCodeEdition.Insiders;
        if (n.Equals("VSCodium", StringComparison.OrdinalIgnoreCase)) return VsCodeEdition.VSCodium;
        if (n.Equals("Cursor", StringComparison.OrdinalIgnoreCase)) return VsCodeEdition.Cursor;
        if (n.Equals("Antigravity IDE", StringComparison.OrdinalIgnoreCase)) return VsCodeEdition.Antigravity;
        return VsCodeEdition.Stable;
    }
}
