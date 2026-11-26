using System.IO;
using Xunit;

namespace VscodeSelector.Tests;

public class ComposeViewModelTests
{
    private sealed class FakeCompose : IDockerComposeService
    {
        public List<(ComposeTarget Target, bool Toggle)> Calls { get; } = new();
        public Func<bool, CancellationToken, Task<ComposeResult>> Run { get; set; }
            = (_, _) => Task.FromResult(new ComposeResult("/project/docker-compose.yml", true, "up"));
        public Task<ComposeResult> ExecuteAsync(ComposeTarget target, bool toggle, CancellationToken token)
        {
            Calls.Add((target, toggle));
            return Run(toggle, token);
        }
    }

    private static MainViewModel Model(FakeCompose service) => new(new FakeEnumerator(), new FakeParser(),
        new FakeActivator(), new VirtualClock(), new([" - "], null, [], SortOrder.Name, false, false), compose: service);

    [Fact]
    public async Task Toggle_RefreshesStateAndReportsStop()
    {
        var service = new FakeCompose();
        using var vm = Model(service);
        var entry = DockerComposeTests.Entry(@"D:\project");
        await vm.ToggleComposeAsync(entry);
        Assert.Equal(new ComposeState(true), vm.ComposeStates[ComposeTarget.From(entry)!]);
        service.Run = (_, _) => Task.FromResult(new ComposeResult("/project/docker-compose.yml", false, "stop"));
        await vm.ToggleComposeAsync(entry);
        Assert.Equal(new ComposeState(false), vm.ComposeStates[ComposeTarget.From(entry)!]);
        Assert.Contains("停止", vm.StatusText);
        Assert.All(service.Calls, call => Assert.True(call.Toggle));
    }

    [Fact]
    public async Task BusyTarget_CoalescesClicksFromDifferentWindowsAndSkipsPolling()
    {
        var completion = new TaskCompletionSource<ComposeResult>();
        var service = new FakeCompose { Run = (_, _) => completion.Task };
        using var vm = Model(service);
        var entry = DockerComposeTests.Entry(@"D:\project");
        vm.Entries.Add(entry);
        vm.Entries.Add(entry with { Hwnd = 2 });
        var first = vm.ToggleComposeAsync(entry);
        Assert.True(vm.ComposeStates[ComposeTarget.From(entry)!].IsBusy);
        await vm.ToggleComposeAsync(entry with { Hwnd = 2 });
        await vm.RefreshComposeAsync();
        Assert.Single(service.Calls);
        completion.SetResult(new("/project/docker-compose.yml", true, "up"));
        await first;
        Assert.Equal(new ComposeState(true), vm.ComposeStates[ComposeTarget.From(entry)!]);
    }

    [Fact]
    public async Task Polling_DeduplicatesTargetsTracksExternalStopAndRemovesClosedWindows()
    {
        var service = new FakeCompose();
        using var vm = Model(service);
        var entry = DockerComposeTests.Entry(@"D:\project");
        vm.Entries.Add(entry);
        vm.Entries.Add(entry with { Hwnd = 2 });
        await vm.RefreshComposeAsync();
        Assert.Single(service.Calls);
        Assert.True(vm.ComposeStates[ComposeTarget.From(entry)!].IsRunning);
        service.Run = (_, _) => Task.FromResult(new ComposeResult("/project/docker-compose.yml", false));
        await vm.RefreshComposeAsync();
        Assert.False(vm.ComposeStates[ComposeTarget.From(entry)!].IsRunning);
        vm.Entries.Clear();
        await vm.RefreshComposeAsync();
        Assert.Empty(vm.ComposeStates);
    }

    [Fact]
    public async Task Failure_ClearsGreenAndBusyAndAllowsRetry()
    {
        var service = new FakeCompose();
        using var vm = Model(service);
        var entry = DockerComposeTests.Entry(@"D:\project");
        await vm.ToggleComposeAsync(entry);
        service.Run = (_, _) => throw new IOException("Docker is unavailable");
        await vm.ToggleComposeAsync(entry);
        Assert.Equal(new ComposeState(false), vm.ComposeStates[ComposeTarget.From(entry)!]);
        Assert.Contains("失敗", vm.StatusText);
        service.Run = (_, _) => Task.FromResult(new ComposeResult(null, false));
        await vm.ToggleComposeAsync(entry);
        Assert.Contains("見つかりません", vm.StatusText);
    }

    [Fact]
    public async Task MissingPathAndUnsupportedRemote_NeverExecuteCompose()
    {
        var service = new FakeCompose();
        using var vm = Model(service);
        await vm.ToggleComposeAsync(DockerComposeTests.Entry(null));
        Assert.Contains("Shift", vm.StatusText);
        await vm.ToggleComposeAsync(DockerComposeTests.Entry("/project", RemoteKind.Ssh));
        Assert.Empty(service.Calls);
    }

    [Fact]
    public async Task Dispose_CancelsPendingOperationWithoutPublishingFailure()
    {
        var service = new FakeCompose
        {
            Run = async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return new(null, false);
            }
        };
        using var vm = Model(service);
        var pending = vm.ToggleComposeAsync(DockerComposeTests.Entry(@"D:\project"));
        vm.Dispose();
        await pending;
        Assert.DoesNotContain("失敗", vm.StatusText);
    }
}
