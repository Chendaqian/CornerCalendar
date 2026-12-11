namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 屏幕坐标矩形（物理像素）。
/// 任务栏时钟定位与点击命中判断共用，避免 Win32 RECT、UI Automation 矩形与 WPF DIP 混用。
/// </summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>
    /// 由左上角与宽高构造（UI Automation 的 BoundingRectangle 为 double）。
    /// </summary>
    public static ScreenRect FromBounds(double left, double top, double width, double height)
        => new(
            (int)Math.Round(left),
            (int)Math.Round(top),
            (int)Math.Round(left + width),
            (int)Math.Round(top + height));

    /// <summary>
    /// 点是否落在矩形内（右、下边界为开区间，与 Windows 窗口区域一致）。
    /// </summary>
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public ScreenRect Inflate(int dx, int dy) => new(Left - dx, Top - dy, Right + dx, Bottom + dy);

    public bool IntersectsWith(ScreenRect other)
        => Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public override string ToString() => $"({Left},{Top})-({Right},{Bottom})";
}
