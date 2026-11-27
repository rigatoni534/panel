using System;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Cyrix.Infrastructure;

/// <summary>
/// Keeps Cyrix's own accent brushes in step with the Windows accent color,
/// while guaranteeing readable text in both light and dark themes.
/// </summary>
public static class AccentService
{
    private static readonly Color LightAccent = Color.FromRgb(0x0F, 0x6C, 0xBD);
    private static readonly Color DarkAccent = Color.FromRgb(0x4C, 0xC2, 0xFF);

    public static void Apply(bool dark)
    {
        var background = dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3);
        var card = dark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Colors.White;
        var accent = dark ? DarkAccent : LightAccent;

        try
        {
            ApplicationAccentColorManager.ApplySystemAccent();

            var system = ApplicationAccentColorManager.SystemAccent;

            if (system.A > 0 && (system.R | system.G | system.B) != 0)
            {
                accent = system;
            }
        }
        catch
        {
            // The system accent is optional; fall back to the Cyrix blue.
        }

        var soft = Blend(accent, background, dark ? 0.20 : 0.12);
        accent = EnsureContrast(accent, soft, card, dark);
        soft = Blend(accent, background, dark ? 0.20 : 0.12);

        Set("AccentBrush", accent);
        Set("AccentSoftBrush", soft);
        Set("AccentForegroundBrush", Contrast(accent, Colors.White) >= Contrast(accent, Colors.Black) ? Colors.White : Colors.Black);
    }

    private static Color EnsureContrast(Color color, Color soft, Color card, bool dark)
    {
        var towards = dark ? Colors.White : Colors.Black;

        for (var step = 0; step < 20; step++)
        {
            if (Contrast(color, soft) >= 4.5 && Contrast(color, card) >= 4.5)
            {
                break;
            }

            color = Blend(color, towards, 0.08);
        }

        return color;
    }

    private static Color Blend(Color color, Color with, double amount)
    {
        var keep = 1 - amount;

        return Color.FromRgb(
            (byte)Math.Round(color.R * keep + with.R * amount),
            (byte)Math.Round(color.G * keep + with.G * amount),
            (byte)Math.Round(color.B * keep + with.B * amount));
    }

    private static double Contrast(Color first, Color second)
    {
        var a = Luminance(first);
        var b = Luminance(second);

        if (a < b)
        {
            (a, b) = (b, a);
        }

        return (a + 0.05) / (b + 0.05);
    }

    private static double Luminance(Color color) =>
        0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);

    private static double Channel(byte value)
    {
        var channel = value / 255.0;

        return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
    }

    private static void Set(string key, Color color)
    {
        var app = Application.Current;

        if (app is null)
        {
            return;
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        app.Resources[key] = brush;
    }
}
