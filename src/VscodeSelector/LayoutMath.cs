using System.Windows;

namespace VscodeSelector;

internal static class LayoutMath
{
    private const int RowHeight = Constants.ButtonHeight + 2 * Constants.ButtonMargin;
    // 端数 DPI で枠やウィンドウが物理ピクセルに丸められても、最終列を次の行に送らない。
    private const double RoundingSlack = 2;

    private static int ListColumns(double width)
        => Math.Max(1, (int)Math.Floor((width + RoundingSlack) / Constants.ButtonCellWidth));

    public static int Columns(double windowWidth)
        => (int)Math.Floor((windowWidth - Constants.ScrollBarWidth) / Constants.ButtonCellWidth);

    /// <summary>列数を保ったまま余り幅を各列へ配分したセル幅。端数は切り捨てて折り返しを防ぐ。</summary>
    public static double CellWidth(double listWidth)
    {
        double cell = Math.Floor(listWidth / ListColumns(listWidth));
        return cell >= Constants.ButtonCellWidth - RoundingSlack ? cell : Constants.ButtonCellWidth;
    }

    public static int Rows(double windowHeight)
        => (int)Math.Floor((windowHeight - Constants.StatusBarHeight)
                           / (Constants.ButtonHeight + 2 * Constants.ButtonMargin));

    /// <summary>
    /// 横長なら行数、縦長なら列数を基準に、収まらないときだけ長辺を広げる。
    /// 手動リサイズ後と件数減少時は、短辺の余った行・列も詰める。空でも 1 個分は残す。
    /// </summary>
    public static Size FitListSize(Size list, int count, bool snap = false)
    {
        if (!snap && count <= 0) return list;
        int n = Math.Max(1, count);
        int rows, cols;
        if (list.Width >= list.Height)
        {
            rows = Math.Max(1, (int)Math.Floor((list.Height + RoundingSlack) / RowHeight));
            cols = (n + rows - 1) / rows;
            if (!snap)
                return ListColumns(list.Width) >= cols ? list : new Size(cols * Constants.ButtonCellWidth, list.Height);
            rows = (n + cols - 1) / cols;
        }
        else
        {
            cols = ListColumns(list.Width);
            rows = (n + cols - 1) / cols;
            if (!snap)
                return list.Height + RoundingSlack >= rows * RowHeight ? list : new Size(list.Width, rows * RowHeight);
            cols = (n + rows - 1) / rows;
        }
        return new Size(cols * Constants.ButtonCellWidth, rows * RowHeight);
    }

    /// <summary>補正後の縦横比に合わせて移動バーを左または上に足し、外枠を含むサイズに戻す。</summary>
    public static Size WindowSizeFor(Size list)
    {
        const int border = 2 * Constants.WindowBorder;
        return list.Width + Constants.StatusBarHeight >= list.Height
            ? new Size(list.Width + Constants.StatusBarHeight + border, list.Height + border)
            : new Size(list.Width + border, list.Height + Constants.StatusBarHeight + border);
    }

    /// <summary>必要な幅・高さを先に確保し、画面端にはみ出す分だけ左・上に移す。</summary>
    public static Int32Rect PlaceWindow(Point originPx, Rect workPx, Size sizeDip, DpiScale dpi)
    {
        double width = Math.Min(workPx.Width, Math.Ceiling(sizeDip.Width * dpi.DpiScaleX));
        double height = Math.Min(workPx.Height, Math.Ceiling(sizeDip.Height * dpi.DpiScaleY));
        double x = Math.Clamp(originPx.X, workPx.Left, workPx.Right - width);
        double y = Math.Clamp(originPx.Y, workPx.Top, workPx.Bottom - height);
        return new Int32Rect((int)x, (int)y, (int)width, (int)height);
    }

    public static string Truncate(string s)
        => s.Length <= Constants.MaxLabelChars
            ? s
            : s.Substring(0, Constants.MaxLabelChars - 1) + "…";
}
