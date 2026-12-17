using System.Text.RegularExpressions;
using Xunit;

namespace VscodeSelector.Tests;

public class ConstantsTests
{
    [Fact]
    public void TableValues_MatchDesign()
    {
        Assert.Equal(2000, Constants.PollIntervalMs);
        Assert.Equal(5000, Constants.PollIntervalHiddenMs);
        Assert.Equal(250, Constants.DebounceMs);
        Assert.Equal(50, Constants.EnumBudgetMs);
        Assert.Equal(200, Constants.EnumBudgetWindows);
        Assert.Equal(4, Constants.ActivateMaxAttempts);
        Assert.Equal(50, Constants.ActivateRetryDelayMs);
        Assert.Equal(3000, Constants.ToastMs);
        Assert.Equal(150, Constants.ButtonWidth);
        Assert.Equal(48, Constants.ButtonHeight);
        Assert.Equal(6, Constants.ButtonMargin);
        Assert.Equal(162, Constants.ButtonCellWidth);
        Assert.Equal(17, Constants.ScrollBarWidth);
        Assert.Equal(40, Constants.MaxLabelChars);
        Assert.Equal(520, Constants.WindowWidth);
        Assert.Equal(384, Constants.WindowHeight);
        Assert.Equal(24, Constants.StatusBarHeight);
        Assert.Equal(360, Constants.ListHeight);
        Assert.Equal(164, Constants.MinWidth);
        Assert.Equal(188, Constants.MinWidthWithSideBar);
        Assert.Equal(62, Constants.MinHeight);
    }

    [Fact]
    public void AppRe_IsSameStringAsDesignP1()
    {
        Assert.Equal(@"\s-\s(Visual Studio Code(?: - Insiders)?|VSCodium|Code - OSS|Cursor|Grok Build|Antigravity IDE)$", Constants.AppRe);
        var re = new Regex(Constants.AppRe);
        Assert.Matches(re, "a - Visual Studio Code - Insiders");
        Assert.Matches(re, "a - VSCodium");
        Assert.Matches(re, "a - Cursor");
        Assert.Matches(re, "a - Antigravity IDE");
        Assert.DoesNotMatch(re, "a - Notepad");
    }

    [Fact]
    public void AppWithSuffixRe_MatchesOnlyWhenFollowedBySeparator()
    {
        var re = new Regex(Constants.AppWithSuffixRe);
        Assert.Matches(re, "a - Visual Studio Code - 追跡対象外");
        Assert.Matches(re, "a - Cursor - x");
        Assert.DoesNotMatch(re, "a - Visual Studio Code");
        Assert.DoesNotMatch(re, "a - Notepad - x");
    }

    [Fact]
    public void DetectLatency_Values()
    {
        Assert.Equal(2300, Constants.DetectLatencyMax);
        Assert.Equal(5300, Constants.DetectLatencyMaxHidden);
    }

    [Fact]
    public void Columns_Values()
    {
        Assert.Equal(3, LayoutMath.Columns(520));
        Assert.Equal(1, LayoutMath.Columns(240));
    }

    [Fact]
    public void CellWidth_DistributesRemainder()
    {
        Assert.Equal(186, LayoutMath.CellWidth(186));
        Assert.Equal(162, LayoutMath.CellWidth(162));
        Assert.Equal(162, LayoutMath.CellWidth(100));
        Assert.Equal(164, LayoutMath.CellWidth(493));
    }

    [Fact]
    public void Rows_Values()
    {
        Assert.Equal(6, LayoutMath.Rows(384));
        Assert.Equal(5, LayoutMath.Rows(383));
    }

    [Fact]
    public void FitListSize_GrowsLongSideOnly()
    {
        // 横長 1 行に 8 個: 行数を保って幅を 8 列分へ。
        Assert.Equal(new System.Windows.Size(8 * 162, 60), LayoutMath.FitListSize(new System.Windows.Size(500, 60), 8));
        // 縦長 2 列に 15 個: 列数を保って高さを 8 行分へ。
        Assert.Equal(new System.Windows.Size(330, 480), LayoutMath.FitListSize(new System.Windows.Size(330, 400), 15));
        // 収まっている/空ならそのまま。
        Assert.Equal(new System.Windows.Size(520, 360), LayoutMath.FitListSize(new System.Windows.Size(520, 360), 3));
        Assert.Equal(new System.Windows.Size(100, 50), LayoutMath.FitListSize(new System.Windows.Size(100, 50), 0));
    }

    [Fact]
    public void FitListSize_Snap_TrimsOnlyUnusedRowsAndColumns()
    {
        var list = new System.Windows.Size(500, 130);
        Assert.Equal(new System.Windows.Size(486, 120), LayoutMath.FitListSize(list, 5, snap: true));
        Assert.Equal(new System.Windows.Size(324, 120), LayoutMath.FitListSize(list, 4, snap: true));
        Assert.Equal(new System.Windows.Size(162, 60), LayoutMath.FitListSize(list, 0, snap: true));
        Assert.Equal(new System.Windows.Size(324, 420),
            LayoutMath.FitListSize(new System.Windows.Size(330, 600), 13, snap: true));
    }

    [Fact]
    public void FitListSize_RoundedBorders_KeepLastColumnAndRow()
    {
        var list = new System.Windows.Size(485.5, 119.5);
        Assert.Equal(161, LayoutMath.CellWidth(list.Width));
        Assert.Equal(list, LayoutMath.FitListSize(list, 6));
        Assert.Equal(new System.Windows.Size(648, 119.5), LayoutMath.FitListSize(list, 7));
        Assert.Equal(new System.Windows.Size(486, 120), LayoutMath.FitListSize(list, 6, snap: true));
    }

    [Fact]
    public void RetryMaxWait_Is150()
        => Assert.Equal(150, (Constants.ActivateMaxAttempts - 1) * Constants.ActivateRetryDelayMs);

    [Fact]
    public void Truncate_Boundaries()
    {
        var s40 = new string('a', 40);
        Assert.Equal(s40, LayoutMath.Truncate(s40));
        var r = LayoutMath.Truncate(new string('a', 41));
        Assert.Equal(40, r.Length);
        Assert.Equal(new string('a', 39) + "…", r);
    }
}
