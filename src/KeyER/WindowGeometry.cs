namespace KeyER;

internal static class WindowGeometry
{
    public static int Scale(int logical, int dpi) => (int)Math.Round(logical * dpi / 96.0);
    public static int Unscale(int pixels, int dpi) => (int)Math.Round(pixels * 96.0 / dpi);

    public static Size Minimum(Rectangle workingArea, int dpi) =>
        new(Math.Min(workingArea.Width, Scale(785, dpi)),
            Math.Min(workingArea.Height, Scale(560, dpi)));

    public static Rectangle Fit(Rectangle requested, Rectangle workingArea, int dpi)
    {
        var minimum = Minimum(workingArea, dpi);
        var width = Math.Clamp(requested.Width, minimum.Width, workingArea.Width);
        var height = Math.Clamp(requested.Height, minimum.Height, workingArea.Height);
        return new Rectangle(
            Math.Clamp(requested.X, workingArea.Left, workingArea.Right - width),
            Math.Clamp(requested.Y, workingArea.Top, workingArea.Bottom - height), width, height);
    }

    public static int[] RunButtonWidths(int available, int dpi)
    {
        var preferred = new[] { 184, 141, 151, 171 }.Select(x => Scale(x, dpi)).ToArray();
        var sum = preferred.Sum();
        if (available >= sum) return preferred;
        var result = preferred.Select(x => Math.Max(1, (int)((long)x * Math.Max(4, available) / sum))).ToArray();
        return result;
    }
}
