using System.Windows.Media;

namespace Yuyi.App;

internal static class OverlayVisualRules
{
    /// <summary>
    /// LCT's current-translation contrast rule: push an already bright color darker by
    /// 30–40%, and a dark one lighter by the same amount.
    /// </summary>
    public static Color DeriveCurrentTranslationColor(Color translated)
    {
        var luminance = 0.299 * translated.R + 0.587 * translated.G + 0.114 * translated.B;
        var target = luminance > 127 ? 0 : 255;
        var r = (byte)Math.Clamp(translated.R + (target - translated.R) * 0.3, 0, 255);
        var g = (byte)Math.Clamp(translated.G + (target - translated.G) * 0.4, 0, 255);
        var b = (byte)Math.Clamp(translated.B + (target - translated.B) * 0.3, 0, 255);
        return Color.FromRgb(r, g, b);
    }

    public static string DeriveCurrentTranslationColorHex(string translatedHex)
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(translatedHex);
            var derived = DeriveCurrentTranslationColor(color);
            return $"#{derived.R:X2}{derived.G:X2}{derived.B:X2}";
        }
        catch
        {
            return translatedHex;
        }
    }
}
