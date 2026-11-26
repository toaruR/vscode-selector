using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace VscodeSelector.Tests;

public class ComposeButtonTests
{
    private sealed class FakeCompose : IDockerComposeService
    {
        public Task<ComposeResult> Result = Task.FromResult(new ComposeResult("/p/docker-compose.yml", true, "up"));
        public Task<ComposeResult> ExecuteAsync(ComposeTarget target, bool toggle, CancellationToken token) => Result;
    }

    [Fact]
    public void RenderedBorder_RunningGreenOverridesActiveBlue_StopRestoresBlue_BusyIsOrange()
    {
        StaTestHelper.Run(() =>
        {
            var compose = new FakeCompose();
            var entry = DockerComposeTests.Entry(@"D:\project");
            using var vm = new MainViewModel(new FakeEnumerator(), new FakeParser(), new FakeActivator(),
                new VirtualClock(), new([" - "], null, [], SortOrder.Name, false, false),
                previousForeground: () => entry.Hwnd, compose: compose);
            vm.Entries.Add(entry);
            vm.RefreshActive();
            var window = new MainWindow(vm);
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(520, 384));
            root.Arrange(new Rect(0, 0, 520, 384));
            root.UpdateLayout();
            var button = Descendants<Button>(root).Single(b => b.DataContext is ProjectEntry);
            var border = Assert.IsType<Border>(button.Template.FindName("EntryBorder", button));
            Color BorderColor() => Assert.IsType<SolidColorBrush>(border.BorderBrush).Color;

            Assert.Equal(Color.FromRgb(0, 120, 212), BorderColor());
            vm.ToggleComposeAsync(entry).GetAwaiter().GetResult();
            Assert.Equal(Color.FromRgb(34, 139, 34), BorderColor());
            Assert.Equal(new Thickness(2), border.BorderThickness);
            compose.Result = Task.FromResult(new ComposeResult("/p/docker-compose.yml", false, "stop"));
            vm.ToggleComposeAsync(entry).GetAwaiter().GetResult();
            Assert.Equal(Color.FromRgb(0, 120, 212), BorderColor());

            var pending = new TaskCompletionSource<ComposeResult>();
            compose.Result = pending.Task;
            var operation = vm.ToggleComposeAsync(entry);
            Assert.Equal(Color.FromRgb(208, 128, 0), BorderColor());
            // 継続を Dispatcher へ戻さず、ここで完了させてテストを終了する。
            pending.SetResult(new("/p/docker-compose.yml", true, "up"));
            var frame = new System.Windows.Threading.DispatcherFrame();
            operation.ContinueWith(_ => window.Dispatcher.BeginInvoke(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            operation.GetAwaiter().GetResult();
            Assert.Equal(Color.FromRgb(34, 139, 34), BorderColor());
            window.Close();
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }
}
