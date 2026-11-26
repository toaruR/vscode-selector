using System.Globalization;
using System.IO;
using Xunit;

namespace VscodeSelector.Tests;

public class DockerComposeTests
{
    internal static ProjectEntry Entry(string? path, RemoteKind remote = RemoteKind.None,
        string? label = null, nint hwnd = 1) => new(hwnd, 10, VsCodeEdition.Stable, "project", "title",
        new ParsedTitle("project", remote, label, false, false) { FolderPath = path }, false);

    [Theory]
    [InlineData(@"D:\work\project", null, @"D:\work\project")]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\user\project", "Ubuntu", "/home/user/project")]
    [InlineData(@"\\wsl$\Debian\home\user\project", "Debian", "/home/user/project")]
    public void LocalFolders_SelectDefaultOrUncDistro(string path, string? distro, string folder)
        => Assert.Equal(new ComposeTarget(distro, folder), ComposeTarget.From(Entry(path)));

    [Theory]
    [InlineData("/home/user/project")]
    [InlineData("~/project")]
    [InlineData("~")]
    public void WslFolders_KeepExactDistroAndPath(string path)
        => Assert.Equal(new ComposeTarget("Ubuntu-24.04", path),
            ComposeTarget.From(Entry(path, RemoteKind.Wsl, "WSL: Ubuntu-24.04")));

    [Theory]
    [InlineData(null, RemoteKind.None)]
    [InlineData("", RemoteKind.None)]
    [InlineData("/home/user/project", RemoteKind.Ssh)]
    [InlineData("/home/user/project", RemoteKind.DevContainer)]
    [InlineData("/home/user/project", RemoteKind.None)]
    [InlineData(@"D:\work\project.code-workspace", RemoteKind.None)]
    [InlineData(@"\\server\share\project", RemoteKind.None)]
    [InlineData("~/project", RemoteKind.Wsl)]
    public void UnsupportedOrUnknownPaths_AreNeverRunLocally(string? path, RemoteKind remote)
        => Assert.Null(ComposeTarget.From(Entry(path, remote)));

    [Fact]
    public void ProcessArguments_PreserveUntrustedPathsAsSingleArguments()
    {
        var target = new ComposeTarget("Ubuntu", "/home/u/a ' ; $(touch injected)\n日本語");
        var info = DockerComposeService.CreateStartInfo(target, true, null);
        Assert.False(info.UseShellExecute);
        Assert.True(info.CreateNoWindow);
        Assert.Equal(new[] { "--distribution", "Ubuntu", "--exec", "bash", "-c" }, info.ArgumentList.Take(5));
        Assert.Equal(target.Folder, info.ArgumentList[^3]);
        Assert.Equal("toggle", info.ArgumentList[^2]);
        Assert.DoesNotContain(target.Folder, info.ArgumentList[5]);
        Assert.DoesNotContain('\r', info.ArgumentList[5]);
    }

    [Fact]
    public void ResultProtocol_PreservesWhitespaceInComposePath()
    {
        var file = "/home/u/a '\n日本語/docker-compose.yml";
        Assert.Equal(new ComposeResult(file, true, "up"), DockerComposeService.ParseResult(file + "\0true\0up"));
        Assert.Equal(new ComposeResult(null, false), DockerComposeService.ParseResult("\0false\0"));
        Assert.Throws<IOException>(() => DockerComposeService.ParseResult("Docker failed"));
    }

    [Fact]
    public async Task StatusChecks_RediscoverShallowerFileWhenOriginalCacheExpires()
    {
        var service = new DockerComposeService();
        var target = new ComposeTarget("Ubuntu", "/project");
        var start = DateTimeOffset.UnixEpoch;
        const string nested = "/project/sub/docker-compose.yml";
        const string root = "/project/docker-compose.yml";
        var discoveredFile = nested;
        Task<ComposeResult> Query(ComposeTarget _, bool __, string? cachedFile, CancellationToken ___)
        {
            var selected = cachedFile ?? discoveredFile;
            return Task.FromResult(new ComposeResult(selected, selected == root));
        }

        Task<ComposeResult> PollAt(int seconds)
            => service.ExecuteAsync(target, false, start.AddSeconds(seconds), Query, CancellationToken.None);

        Assert.Equal(nested, (await PollAt(0)).File);
        discoveredFile = root;
        Assert.Equal(nested, (await PollAt(30)).File);
        Assert.Equal(nested, (await PollAt(59)).File);
        Assert.Equal(new ComposeResult(root, true), await PollAt(60));
    }

    [Fact]
    public void Indicator_UsesTargetRatherThanWindowHandle()
    {
        var entry = Entry(@"D:\work\project");
        var states = new Dictionary<ComposeTarget, ComposeState> { [ComposeTarget.From(entry)!] = new(true, true) };
        var converter = new ComposeStateConverter();
        Assert.Equal(true, converter.Convert([entry with { Hwnd = 2 }, states], typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(true, converter.Convert([entry, states], typeof(bool), "Busy", CultureInfo.InvariantCulture));
        Assert.Equal(false, converter.Convert([Entry(@"D:\other"), states], typeof(bool), null!, CultureInfo.InvariantCulture));
    }
}
