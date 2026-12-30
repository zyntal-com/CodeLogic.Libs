using System.Globalization;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>Colours as people write them, and as Zigbee lamps have them: a point in the CIE colour space.</summary>
/// <remarks>The matrices are those of the sRGB standard with the white point D65.</remarks>
internal static class ColorMath
{
    /// <summary>The red, green and blue of six hexadecimal digits, or null.</summary>
    public static (int R, int G, int B)? Parse(string? color)
    {
        var hex = color?.TrimStart('#');
        return hex is { Length: 6 } && int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var n) ? (n >> 16, n >> 8 & 0xFF, n & 0xFF) : null;
    }

    public static string Hex(double r, double g, double b) => string.Create(CultureInfo.InvariantCulture, $"{To(r):x2}{To(g):x2}{To(b):x2}");

    private static int To(double part) => (int)Math.Round(Math.Clamp(part, 0, 1) * 255);

    /// <summary>The point of a colour; that of white for black, which has none.</summary>
    public static (double X, double Y) ToXy((int R, int G, int B) c)
    {
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        double x = 0.4124 * r + 0.3576 * g + 0.1805 * b, y = 0.2126 * r + 0.7152 * g + 0.0722 * b, z = 0.0193 * r + 0.1192 * g + 0.9505 * b;
        return x + y + z == 0 ? (0.3127, 0.3290) : (x / (x + y + z), y / (x + y + z));

        static double Linear(int v) => v / 255.0 is var s && s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    /// <summary>The colour of a point at full brightness.</summary>
    public static string FromXy(double x, double y)
    {
        if (y <= 0) return "000000";
        double bigX = x / y, bigZ = (1 - x - y) / y;
        double r = 3.2406 * bigX - 1.5372 - 0.4986 * bigZ, g = -0.9689 * bigX + 1.8758 + 0.0415 * bigZ, b = 0.0557 * bigX - 0.2040 + 1.0570 * bigZ;
        // What a screen cannot show is moved to the nearest edge, and the brightest part is full.
        (r, g, b) = (Math.Max(r, 0), Math.Max(g, 0), Math.Max(b, 0));
        var most = Math.Max(r, Math.Max(g, b));
        return most <= 0 ? "000000" : Hex(Gamma(r / most), Gamma(g / most), Gamma(b / most));

        static double Gamma(double v) => v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
    }

    /// <summary>Hue and saturation, both from 0 to 1.</summary>
    public static (double Hue, double Saturation) ToHs((int R, int G, int B) c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), span = max - Math.Min(r, Math.Min(g, b));
        if (span == 0) return (0, 0);
        var h = max == r ? (g - b) / span : max == g ? 2 + (b - r) / span : 4 + (r - g) / span;
        return ((h / 6 + 1) % 1, span / max);
    }

    /// <summary>The colour of a hue and a saturation at full brightness.</summary>
    public static string FromHs(double hue, double saturation)
    {
        double Part(double n) => (n + hue * 6) % 6 is var k ? 1 - saturation * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k))) : 0;
        return Hex(Part(5), Part(3), Part(1));
    }
}
