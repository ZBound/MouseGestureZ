using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MouseGestureZ.UI;

/// <summary>
/// Reads a value from a text box. Unusable text keeps the old setting, turns the box red and is reported to the caller;
/// a number outside the range is pulled to the nearest limit, and the box shows the value that is really in effect.
/// </summary>
internal static class FieldInput
{
    private const string Invalid = "invalid"; // matched by a trigger in FluentTheme.xaml

    public static bool TryInt(System.Windows.Controls.TextBox box, int min, int max, out int value)
    {
        bool ok = TryDouble(box, min, max, out double d) && d == Math.Floor(d);
        value = ok ? (int)d : 0;
        box.Tag = ok ? null : Invalid;
        return ok;
    }

    public static bool TryDouble(System.Windows.Controls.TextBox box, double min, double max, out double value)
    {
        string text = box.Text.Trim();
        bool ok = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        ok = ok && double.IsFinite(value);
        box.Tag = ok ? null : Invalid;
        if (!ok) return false;

        double clamped = Math.Clamp(value, min, max);
        if (clamped != value)
        {
            value = clamped;
            box.Text = clamped.ToString("0.##", CultureInfo.InvariantCulture);
        }
        return true;
    }

    /// <summary>Accepts #RRGGBB and #AARRGGBB, with or without the leading '#'.</summary>
    public static bool TryColor(System.Windows.Controls.TextBox box, out string hex)
    {
        hex = NormalizeColor(box.Text) ?? string.Empty;
        bool ok = hex.Length > 0;
        box.Tag = ok ? null : Invalid;
        if (ok && box.Text != hex) box.Text = hex;
        return ok;
    }

    public static string? NormalizeColor(string? text)
    {
        string t = (text ?? string.Empty).Trim().TrimStart('#');
        return Regex.IsMatch(t, "^([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$") ? "#" + t.ToUpperInvariant() : null;
    }

    public static void ClearError(params System.Windows.Controls.TextBox[] boxes)
    {
        foreach (var box in boxes) box.Tag = null;
    }
}
