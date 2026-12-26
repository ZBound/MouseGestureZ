using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.UI;

public static class ThemeManager
{
    public static bool IsDarkModeActive { get; private set; }
    public static System.Windows.Media.FontFamily UiFontFamily { get; private set; } = new("Microsoft YaHei UI");
    public static System.Windows.Media.FontFamily MonoFontFamily { get; private set; } = new("Consolas, Microsoft YaHei UI");

    private static bool _fontsResolved;

    public static bool ResolveDarkMode(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => IsSystemDarkMode()
    };

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val == 0;
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Detects MacType / DirectWrite FontSubstitutes UPM mismatch (e.g. 1000-UPM HarmonyOS Sans SC
    /// substituted onto 2048-UPM Microsoft YaHei UI causing 0.488x advance width and overlapping CJK text)
    /// and resolves the actual substituted font family so WPF measures 1.0x advance width accurately.
    /// </summary>
    public static System.Windows.Media.FontFamily ResolveSafeFontFamily(string requestedName)
    {
        string target = string.IsNullOrWhiteSpace(requestedName) ? "Microsoft YaHei UI" : requestedName.Trim();
        try
        {
            if (TryCheckCjkMetrics(target, out bool healthy, out Uri? fontUri) && healthy)
                return new System.Windows.Media.FontFamily(target);

            // Extract real family name directly from the substituted TTF/TTC file (e.g. "HarmonyOS Sans SC")
            if (fontUri != null)
            {
                try
                {
                    var direct = new GlyphTypeface(fontUri);
                    foreach (string candidate in direct.FamilyNames.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(candidate)
                            && TryCheckCjkMetrics(candidate, out bool candHealthy, out _)
                            && candHealthy)
                        {
                            return new System.Windows.Media.FontFamily(candidate);
                        }
                    }
                }
                catch { }
            }

            // Fallback: find any installed system font with healthy CJK metrics
            foreach (var fam in Fonts.SystemFontFamilies)
            {
                string? name = fam.FamilyNames.Values.FirstOrDefault() ?? fam.Source;
                if (!string.IsNullOrWhiteSpace(name)
                    && TryCheckCjkMetrics(name, out bool ok, out _)
                    && ok)
                {
                    return fam;
                }
            }
        }
        catch { }

        return new System.Windows.Media.FontFamily(target);
    }

    private static bool TryCheckCjkMetrics(string familyName, out bool healthy, out Uri? fontUri)
    {
        healthy = false;
        fontUri = null;
        var fam = new System.Windows.Media.FontFamily(familyName);

        var normalTf = new Typeface(fam, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (!normalTf.TryGetGlyphTypeface(out var gtf))
            return false;

        fontUri = gtf.FontUri;
        if (!gtf.CharacterToGlyphMap.TryGetValue('中', out ushort gid))
            return false;

        double normalAdv = gtf.AdvanceWidths[gid];
        if (normalAdv is < 0.80 or > 1.25)
            return true; // Found font & FontUri, but metrics are corrupted (e.g. 0.48828125)

        var semiTf = new Typeface(fam, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        if (semiTf.TryGetGlyphTypeface(out var semiGtf)
            && semiGtf.CharacterToGlyphMap.TryGetValue('中', out ushort semiGid))
        {
            double semiAdv = semiGtf.AdvanceWidths[semiGid];
            if (semiAdv is < 0.80 or > 1.25)
                return true;
        }

        healthy = true;
        return true;
    }

    /// <summary>
    /// Padding that puts Chinese text in the middle of its box. WPF centres the line box, but fonts reserve different room
    /// above and below their glyphs, so the text itself ends up too high or too low. The total size stays the same.
    /// </summary>
    public static Thickness CenteredPadding(double horizontal, double vertical, System.Windows.Media.FontFamily font, double fontSize)
    {
        double shift = 0;
        try
        {
            var typeface = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (typeface.TryGetGlyphTypeface(out var glyphs))
            {
                double top = double.MinValue, bottom = double.MinValue;
                foreach (char c in "永国静")
                {
                    if (!glyphs.CharacterToGlyphMap.TryGetValue(c, out ushort id)) continue;
                    double below = glyphs.DistancesFromHorizontalBaselineToBlackBoxBottom[id];
                    double height = glyphs.AdvanceHeights[id] - glyphs.TopSideBearings[id] - glyphs.BottomSideBearings[id];
                    top = Math.Max(top, height - below);
                    bottom = Math.Max(bottom, below);
                }
                if (top > double.MinValue)
                    shift = ((top - bottom) / 2 - (font.Baseline - font.LineSpacing / 2)) * fontSize;
            }
        }
        catch { } // a font we cannot look into: plain padding
        shift = Math.Clamp(shift, -vertical, vertical);
        return new Thickness(horizontal, vertical + shift, horizontal, vertical - shift);
    }

    /// <summary>Whole-pixel text and edges for windows created in code; XAML windows set the same two properties.</summary>
    public static void UseCrispText(Window window)
    {
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.UseLayoutRounding = true;
    }

    public static void ApplyTheme(AppThemeMode mode)
    {
        bool dark = ResolveDarkMode(mode);
        IsDarkModeActive = dark;
        var res = System.Windows.Application.Current?.Resources;
        if (res == null) return;

        if (!_fontsResolved)
        {
            _fontsResolved = true;
            UiFontFamily = ResolveSafeFontFamily("Microsoft YaHei UI");
            MonoFontFamily = new System.Windows.Media.FontFamily($"Consolas, {UiFontFamily.Source}");
        }
        res["UiFont"] = UiFontFamily;
        res["MonoFont"] = MonoFontFamily;
        res["BadgePadding"] = CenteredPadding(10, 5, UiFontFamily, 13.5);
        res["TagPadding"] = CenteredPadding(7, 2, UiFontFamily, 11);
        res["SegmentPadding"] = CenteredPadding(14, 5, UiFontFamily, 13);
        res["ButtonPadding"] = CenteredPadding(14, 7, UiFontFamily, 13);

        if (dark)
        {
            SetBrush(res, "AppBgBrush", "#1C1C1C");
            SetBrush(res, "SidebarBgBrush", "#202020");
            SetBrush(res, "CardBgBrush", "#272727");
            SetBrush(res, "CardHoverBrush", "#2E2E2E");
            SetBrush(res, "CardBorderBrush", "#1FFFFFFF");
            SetBrush(res, "ControlBgBrush", "#303030");
            SetBrush(res, "ControlHoverBrush", "#3A3A3A");
            SetBrush(res, "PopupBgBrush", "#2B2B2B");
            SetBrush(res, "RowSelectedBrush", "#2460CDFF");
            SetBrush(res, "PrimaryTextBrush", "#F5F5F5");
            SetBrush(res, "SecondaryTextBrush", "#A8A8A8");
            SetBrush(res, "TertiaryTextBrush", "#9A9A9A");
            SetBrush(res, "AccentBrush", "#60CDFF");
            SetBrush(res, "AccentSoftBrush", "#1F60CDFF");
            SetBrush(res, "AccentBorderBrush", "#4A60CDFF");
            SetBrush(res, "AccentForegroundBrush", "#0D0D0D");
            SetBrush(res, "TagBgBrush", "#18FFFFFF");
            SetBrush(res, "KeycapBgBrush", "#333333");
            SetBrush(res, "KeycapBorderBrush", "#4F4F4F");
            SetBrush(res, "ScrollThumbBrush", "#45FFFFFF");
            SetBrush(res, "DangerBrush", "#FF7070");
            SetBrush(res, "DangerSoftBrush", "#24FF7070");
            SetBrush(res, "SuccessBrush", "#6CCB5F");
        }
        else
        {
            SetBrush(res, "AppBgBrush", "#F3F3F3");
            SetBrush(res, "SidebarBgBrush", "#ECECEC");
            SetBrush(res, "CardBgBrush", "#FFFFFF");
            SetBrush(res, "CardHoverBrush", "#F9F9F9");
            SetBrush(res, "CardBorderBrush", "#16000000");
            SetBrush(res, "ControlBgBrush", "#FBFBFB");
            SetBrush(res, "ControlHoverBrush", "#EFEFEF");
            SetBrush(res, "PopupBgBrush", "#FFFFFF");
            SetBrush(res, "RowSelectedBrush", "#160067C0");
            SetBrush(res, "PrimaryTextBrush", "#1B1B1B");
            SetBrush(res, "SecondaryTextBrush", "#5E5E5E");
            SetBrush(res, "TertiaryTextBrush", "#6E6E6E");
            SetBrush(res, "AccentBrush", "#0067C0");
            SetBrush(res, "AccentSoftBrush", "#140067C0");
            SetBrush(res, "AccentBorderBrush", "#380067C0");
            SetBrush(res, "AccentForegroundBrush", "#FFFFFF");
            SetBrush(res, "TagBgBrush", "#0D000000");
            SetBrush(res, "KeycapBgBrush", "#F6F6F6");
            SetBrush(res, "KeycapBorderBrush", "#D2D2D2");
            SetBrush(res, "ScrollThumbBrush", "#40000000");
            SetBrush(res, "DangerBrush", "#C42B1C");
            SetBrush(res, "DangerSoftBrush", "#18C42B1C");
            SetBrush(res, "SuccessBrush", "#0F7B0F");
        }

        if (System.Windows.Application.Current != null)
        {
            foreach (Window w in System.Windows.Application.Current.Windows)
            {
                if (w.WindowStyle != WindowStyle.None)
                {
                    var hwnd = new WindowInteropHelper(w).Handle;
                    if (hwnd != IntPtr.Zero)
                        Win32Api.ApplyModernWindowChrome(hwnd, dark, useMica: false);
                }
            }
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        res[key] = new SolidColorBrush(color);
    }
}
