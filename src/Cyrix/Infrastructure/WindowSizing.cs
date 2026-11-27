using System;
using System.Windows;

namespace Cyrix.Infrastructure;

public static class WindowSizing
{
    /// <summary>
    /// Shrinks an oversized window to the desktop work area (taskbar and
    /// display scaling included) while respecting the window's own minimums.
    /// </summary>
    public static void FitToWorkArea(Window window, double margin = 48)
    {
        var area = SystemParameters.WorkArea;
        var maxWidth = Math.Max(window.MinWidth, area.Width - margin);
        var maxHeight = Math.Max(window.MinHeight, area.Height - margin);

        if (window.Width > maxWidth)
        {
            window.Width = maxWidth;
        }

        if (window.Height > maxHeight)
        {
            window.Height = maxHeight;
        }
    }
}
