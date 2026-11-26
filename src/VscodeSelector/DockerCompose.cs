using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace VscodeSelector;

/// <summary>Windows のフォルダは既定の WSL、WSL のフォルダは接続先ディストリで扱う。</summary>
public sealed record ComposeTarget(string? Distro, string Folder)
{
    public static ComposeTarget? From(ProjectEntry entry)
    {
        var parsed = entry.Parsed;
        var path = parsed.FolderPath;
        if (string.IsNullOrWhiteSpace(path) || parsed.IsNoFolder ||
            path.EndsWith(".code-workspace", StringComparison.OrdinalIgnoreCase)) return null;
        if (parsed.Remote == RemoteKind.Wsl)
            return WslPath.Distro(parsed.RemoteLabel) is { } distro &&
                   (path.StartsWith('/') || path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
                ? new(distro, path) : null;
        if (parsed.Remote != RemoteKind.None) return null;
        foreach (var prefix in new[] { @"\\wsl.localhost\", @"\\wsl$\" })
        {
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = path[prefix.Length..].Split('\\', 2);
            return parts[0].Length > 0
                ? new(parts[0], parts.Length == 2 ? "/" + parts[1].Replace('\\', '/') : "/") : null;
        }
        return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/'
            ? new(null, path) : null;
    }
}

public sealed record ComposeResult(string? File, bool IsRunning, string? Action = null);
public sealed record ComposeState(bool IsRunning, bool IsBusy = false);

public interface IDockerComposeService
{
    Task<ComposeResult> ExecuteAsync(ComposeTarget target, bool toggle, CancellationToken cancellationToken);
}

/// <summary>探索・状態確認・切替を WSL 内で実行。引数はシェルのコードに埋め込まない。</summary>
public sealed class DockerComposeService : IDockerComposeService
{
    private sealed record CachedFile(string? File, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<ComposeTarget, CachedFile> _cache = new();

    // 深さごとに探索を打ち切る。NUL 区切りで空白・改行・引用符を含むパスも保持する。
    // 同じ深さに複数あれば、パスのバイト順で先頭を選択。シンボリックリンクのディレクトリは辿らない。
    internal const string Script = """
        set -euo pipefail
        root=$1
        mode=$2
        compose=$3
        case "$root" in
          '~') root=$HOME ;;
          '~/'*) root=$HOME/${root:2} ;;
          [a-zA-Z]:*) root=$(wslpath -u "$root") ;;
        esac
        cd -- "$root"
        if [[ -z "$compose" || ! -f "$compose" ]]; then
          compose=''
          depth=1
          while :; do
            # 完全な階層をソートしてから先頭を選び、find の走査順に依存しない。
            mapfile -d '' -t files < <(find . -mindepth "$depth" -maxdepth "$depth" -type f -name docker-compose.yml -print0 | LC_ALL=C sort -z)
            wait "$!"
            if (( ${#files[@]} )); then
              compose=${files[0]}
              break
            fi
            directory_found=false
            IFS= read -r -d '' directory < <(find . -mindepth "$depth" -maxdepth "$depth" -type d -print0 -quit) && directory_found=true
            wait "$!"
            [[ "$directory_found" == true ]] || break
            depth=$((depth + 1))
          done
        fi
        if [[ -z "$compose" ]]; then
          printf '\0false\0'
          exit 0
        fi
        compose=$(realpath -- "$compose")
        cd -- "$(dirname -- "$compose")"
        running=$(docker compose -f "$compose" ps --status running --quiet)
        action=''
        if [[ "$mode" == toggle ]]; then
          if [[ -n "$running" ]]; then
            docker compose -f "$compose" stop >&2
            action=stop
          else
            docker compose -f "$compose" up -d >&2
            action=up
          fi
          running=$(docker compose -f "$compose" ps --status running --quiet)
        fi
        if [[ -n "$running" ]]; then state=true; else state=false; fi
        printf '%s\0%s\0%s' "$compose" "$state" "$action"
        """;

    internal static ProcessStartInfo CreateStartInfo(ComposeTarget target, bool toggle, string? cachedFile)
    {
        var info = new ProcessStartInfo("wsl.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        if (target.Distro is { } distro)
        {
            info.ArgumentList.Add("--distribution");
            info.ArgumentList.Add(distro);
        }
        foreach (var arg in new[] { "--exec", "bash", "-c", Script.Replace("\r\n", "\n"),
                     "vscode-selector-compose", target.Folder, toggle ? "toggle" : "status", cachedFile ?? "" })
            info.ArgumentList.Add(arg);
        return info;
    }

    public Task<ComposeResult> ExecuteAsync(ComposeTarget target, bool toggle, CancellationToken cancellationToken)
        => ExecuteAsync(target, toggle, DateTimeOffset.UtcNow, QueryAsync, cancellationToken);

    internal async Task<ComposeResult> ExecuteAsync(ComposeTarget target, bool toggle, DateTimeOffset now,
        Func<ComposeTarget, bool, string?, CancellationToken, Task<ComposeResult>> query,
        CancellationToken cancellationToken)
    {
        _cache.TryGetValue(target, out var cached);
        // 操作時は再探索し、追加された浅いファイルも優先する。未検出は最大30秒だけキャッシュ。
        if (!toggle && cached is { File: null } && cached.Expires > now)
            return new(null, false);
        var file = !toggle && cached?.Expires > now ? cached.File : null;
        var result = await query(target, toggle, file, cancellationToken).ConfigureAwait(false);
        // キャッシュ済みのファイルを状態確認に使っただけなら、探索の期限を延長しない。
        if (file is null || result.File != file)
            _cache[target] = new(result.File, now.AddSeconds(result.File is null ? 30 : 60));
        return result;
    }

    private async Task<ComposeResult> QueryAsync(ComposeTarget target, bool toggle, string? file,
        CancellationToken cancellationToken)
    {
        using var process = Process.Start(CreateStartInfo(target, toggle, file))
                            ?? throw new IOException("wsl.exe を起動できませんでした。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(toggle ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(15));
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), output, error)
                .WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            // WSL 内の処理は中断後も継続する場合がある。次の状態確認で実際の結果を反映する。
            _cache.TryRemove(target, out _);
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException("WSL の Compose 操作がタイムアウトしました。");
        }
        var stdout = await output.ConfigureAwait(false);
        var stderr = await error.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            _cache.TryRemove(target, out _);
            throw new IOException($"WSL / Docker Compose (exit {process.ExitCode}): {stderr[..Math.Min(stderr.Length, 2000)].Trim()}");
        }
        return ParseResult(stdout);
    }

    internal static ComposeResult ParseResult(string output)
    {
        var parts = output.Split('\0');
        if (parts.Length != 3 || parts[1] is not ("true" or "false") ||
            parts[2] is not ("" or "up" or "stop"))
            throw new IOException("WSL からの Compose 状態を読み取れませんでした。");
        return new(parts[0].Length == 0 ? null : parts[0], parts[1] == "true",
            parts[2].Length == 0 ? null : parts[2]);
    }
}
