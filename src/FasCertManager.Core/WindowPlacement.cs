namespace FasCertManager.Core;

public readonly record struct WinRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long IntersectionArea(WinRect o)
    {
        long w = Math.Min(Right, o.Right) - Math.Max(X, o.X), h = Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

/// <summary>Makes a remembered window position safe to reuse: a monitor may have been unplugged or the resolution changed.</summary>
public static class WindowPlacement
{
    public const int MinWidth = 720, MinHeight = 480;

    /// <summary>The saved bounds moved/shrunk so that the whole window lies inside the work area it overlaps most (first area if none).</summary>
    public static WinRect Fit(WinRect saved, IReadOnlyList<WinRect> workAreas)
    {
        if (workAreas.Count == 0) return saved;
        var area = workAreas[0];
        long best = -1;
        foreach (var a in workAreas)
        {
            long hit = saved.IntersectionArea(a);
            if (hit > best) { best = hit; area = a; }
        }
        int w = Math.Min(Math.Max(saved.Width, MinWidth), area.Width);
        int h = Math.Min(Math.Max(saved.Height, MinHeight), area.Height);
        int x = Math.Min(Math.Max(saved.X, area.X), area.Right - w);
        int y = Math.Min(Math.Max(saved.Y, area.Y), area.Bottom - h);
        return new WinRect(x, y, w, h);
    }
}
