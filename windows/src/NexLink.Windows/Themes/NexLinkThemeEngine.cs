using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using NexLink.Core.Models;
using NexLink.Core.Services;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;

namespace NexLink.Windows.Themes;

public sealed record ThemePaletteDefinition(
    NexLinkThemeId Id,
    ThemeLayoutArchetype Archetype,
    string DisplayName,
    string LayoutBadge,
    string Tagline,
    bool IsDark,
    string WindowBgHex,
    string SidebarBgHex,
    string SurfacePrimaryHex,
    string SurfaceSecondaryHex,
    string SurfaceElevatedHex,
    string SurfaceHoverHex,
    string BorderSubtleHex,
    string BorderStrongHex,
    string TextPrimaryHex,
    string TextSecondaryHex,
    string TextMutedHex,
    string DefaultAccentHex,
    string AccentSecondaryHex,
    string AccentForegroundHex,
    string BackdropStartHex,
    string BackdropEndHex,
    bool HasRgbLightLines,
    string FontFamilyName,
    double DefaultCornerRadius);

public sealed class NexLinkThemeEngine
{
    private readonly INexLinkRepository _repository;
    private ThemeCustomization _current = new();

    private static readonly List<Animatable> ActiveAnimatedTransforms = [];

    public event EventHandler<ThemeCustomization>? ThemeChanged;

    public NexLinkThemeEngine(INexLinkRepository repository)
    {
        _repository = repository;
    }

    public ThemeCustomization Current => _current;

    public ThemePaletteDefinition ActivePalette =>
        BuiltInThemes.FirstOrDefault(t => t.Id == _current.Theme) ?? BuiltInThemes[0];

    public static IReadOnlyList<ThemePaletteDefinition> BuiltInThemes { get; } =
    [
        // 1. PHONEBRIDGE — Raycast / Linear Neutral Obsidian Floating Islands + 1px Top-Specular Edge
        new(
            Id: NexLinkThemeId.NexLinkDark,
            Archetype: ThemeLayoutArchetype.FloatingIslands,
            DisplayName: "PHONEBRIDGE",
            LayoutBadge: "FLOATING ISLANDS",
            Tagline: "Detached Linear/Raycast neutral obsidian islands with 1px top-specular glass highlights and indigo focus.",
            IsDark: true,
            WindowBgHex: "#07080A",
            SidebarBgHex: "#0C0E12",
            SurfacePrimaryHex: "#111318",
            SurfaceSecondaryHex: "#161920",
            SurfaceElevatedHex: "#1C2029",
            SurfaceHoverHex: "#222733",
            BorderSubtleHex: "#232630",
            BorderStrongHex: "#343948",
            TextPrimaryHex: "#F7F8F8",
            TextSecondaryHex: "#9CA3AF",
            TextMutedHex: "#666D7A",
            DefaultAccentHex: "#5E6AD2",
            AccentSecondaryHex: "#828FFF",
            AccentForegroundHex: "#FFFFFF",
            BackdropStartHex: "#07080A",
            BackdropEndHex: "#090B0F",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Display, Segoe UI",
            DefaultCornerRadius: 14.0),

        // 2. GAMING — Carbon HUD Cockpit + Razor RGB Light-Pipe Strips (ZERO RGB Buttons/Icons!)
        new(
            Id: NexLinkThemeId.Gaming,
            Archetype: ThemeLayoutArchetype.TacticalHud,
            DisplayName: "GAMING HUD",
            LayoutBadge: "HUD + RGB LINES",
            Tagline: "Stealth carbon cockpit, slim tactical rail, monochrome titanium controls, and razor-thin flowing RGB light lines.",
            IsDark: true,
            WindowBgHex: "#07080B",
            SidebarBgHex: "#0B0D12",
            SurfacePrimaryHex: "#10131A",
            SurfaceSecondaryHex: "#151922",
            SurfaceElevatedHex: "#1B202C",
            SurfaceHoverHex: "#232938",
            BorderSubtleHex: "#222836",
            BorderStrongHex: "#364054",
            TextPrimaryHex: "#F8FAFC",
            TextSecondaryHex: "#9AA5B8",
            TextMutedHex: "#647084",
            DefaultAccentHex: "#38BDF8",
            AccentSecondaryHex: "#0EA5E9",
            AccentForegroundHex: "#06131F",
            BackdropStartHex: "#07080B",
            BackdropEndHex: "#0A0C11",
            HasRgbLightLines: true,
            FontFamilyName: "Bahnschrift, Segoe UI Semibold, Segoe UI",
            DefaultCornerRadius: 3.0),

        // 3. BUSINESS — Dual-Tier Executive Top Ribbon + Architectural Left-Rule Cards
        new(
            Id: NexLinkThemeId.Business,
            Archetype: ThemeLayoutArchetype.EnterpriseRibbon,
            DisplayName: "BUSINESS",
            LayoutBadge: "TOP RIBBON",
            Tagline: "Full-width executive top navigation ribbon, 4px sapphire left-rule architectural cards, and crisp KPIs.",
            IsDark: true,
            WindowBgHex: "#090C10",
            SidebarBgHex: "#0E131B",
            SurfacePrimaryHex: "#131924",
            SurfaceSecondaryHex: "#18202E",
            SurfaceElevatedHex: "#1E283A",
            SurfaceHoverHex: "#253147",
            BorderSubtleHex: "#242F42",
            BorderStrongHex: "#364661",
            TextPrimaryHex: "#F1F5F9",
            TextSecondaryHex: "#9FB0C6",
            TextMutedHex: "#697B94",
            DefaultAccentHex: "#3B82F6",
            AccentSecondaryHex: "#60A5FA",
            AccentForegroundHex: "#FFFFFF",
            BackdropStartHex: "#090C10",
            BackdropEndHex: "#0C1017",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Text, Segoe UI",
            DefaultCornerRadius: 4.0),

        // 4. MINIMAL — Borderless Editorial Sheet + Centered Floating Bottom Pill Dock
        new(
            Id: NexLinkThemeId.Minimal,
            Archetype: ThemeLayoutArchetype.ZenFloatingDock,
            DisplayName: "MINIMAL",
            LayoutBadge: "BOTTOM DOCK",
            Tagline: "Borderless Notion/Craft editorial sheet, hairline bottom dividers, and a floating bottom pill dock.",
            IsDark: true,
            WindowBgHex: "#141413",
            SidebarBgHex: "#1A1A18",
            SurfacePrimaryHex: "#181816",
            SurfaceSecondaryHex: "#1F1F1D",
            SurfaceElevatedHex: "#262623",
            SurfaceHoverHex: "#2E2E2A",
            BorderSubtleHex: "#2A2A27",
            BorderStrongHex: "#3F3F3A",
            TextPrimaryHex: "#F2F0EA",
            TextSecondaryHex: "#A6A39B",
            TextMutedHex: "#706E67",
            DefaultAccentHex: "#E8E4D9",
            AccentSecondaryHex: "#A8A29E",
            AccentForegroundHex: "#141413",
            BackdropStartHex: "#141413",
            BackdropEndHex: "#141413",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Text, Segoe UI",
            DefaultCornerRadius: 0.0),

        // 5. LIGHT — Preserved Classic Daylight Studio (Approved by User!)
        new(
            Id: NexLinkThemeId.Light,
            Archetype: ThemeLayoutArchetype.ClassicSidebar,
            DisplayName: "LIGHT",
            LayoutBadge: "CLASSIC SIDEBAR",
            Tagline: "Porcelain daylight surfaces, deep ink typography and soft cobalt elevation.",
            IsDark: false,
            WindowBgHex: "#EEF2F8",
            SidebarBgHex: "#F7F9FD",
            SurfacePrimaryHex: "#FFFFFF",
            SurfaceSecondaryHex: "#F4F7FC",
            SurfaceElevatedHex: "#FFFFFF",
            SurfaceHoverHex: "#E6EDF8",
            BorderSubtleHex: "#DDE5F0",
            BorderStrongHex: "#C3D0E2",
            TextPrimaryHex: "#0B1526",
            TextSecondaryHex: "#42526B",
            TextMutedHex: "#73839B",
            DefaultAccentHex: "#0EA5E9",
            AccentSecondaryHex: "#6366F1",
            AccentForegroundHex: "#FFFFFF",
            BackdropStartHex: "#EAF0F9",
            BackdropEndHex: "#F7FAFF",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Text, Segoe UI",
            DefaultCornerRadius: 12.0),

        // 6. AMOLED — Preserved Pure #000000 Zero-Luminance Classic (Approved by User!)
        new(
            Id: NexLinkThemeId.Amoled,
            Archetype: ThemeLayoutArchetype.ClassicSidebar,
            DisplayName: "AMOLED",
            LayoutBadge: "CLASSIC SIDEBAR",
            Tagline: "True #000000 zero-luminance canvas with electric mint and razor hairline borders.",
            IsDark: true,
            WindowBgHex: "#000000",
            SidebarBgHex: "#000000",
            SurfacePrimaryHex: "#050607",
            SurfaceSecondaryHex: "#0B0D0F",
            SurfaceElevatedHex: "#111417",
            SurfaceHoverHex: "#181C20",
            BorderSubtleHex: "#171B1F",
            BorderStrongHex: "#2A3036",
            TextPrimaryHex: "#FFFFFF",
            TextSecondaryHex: "#A7B0B8",
            TextMutedHex: "#6E7982",
            DefaultAccentHex: "#39FF88",
            AccentSecondaryHex: "#00E5FF",
            AccentForegroundHex: "#001208",
            BackdropStartHex: "#000000",
            BackdropEndHex: "#020504",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Display, Segoe UI",
            DefaultCornerRadius: 8.0),

        // 7. AURORA — Cosmic Floating Glass Islands
        new(
            Id: NexLinkThemeId.Aurora,
            Archetype: ThemeLayoutArchetype.FloatingIslands,
            DisplayName: "AURORA",
            LayoutBadge: "FLOATING ISLANDS",
            Tagline: "Floating midnight-violet spatial islands with specular top-lit edges and arctic lavender accents.",
            IsDark: true,
            WindowBgHex: "#080710",
            SidebarBgHex: "#0F0D1C",
            SurfacePrimaryHex: "#151326",
            SurfaceSecondaryHex: "#1B1830",
            SurfaceElevatedHex: "#231F3D",
            SurfaceHoverHex: "#2C274C",
            BorderSubtleHex: "#272344",
            BorderStrongHex: "#3E3868",
            TextPrimaryHex: "#F5F3FF",
            TextSecondaryHex: "#B5B0D4",
            TextMutedHex: "#7A749E",
            DefaultAccentHex: "#A78BFA",
            AccentSecondaryHex: "#22D3EE",
            AccentForegroundHex: "#0D071E",
            BackdropStartHex: "#080710",
            BackdropEndHex: "#0D0B1A",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Display, Segoe UI",
            DefaultCornerRadius: 16.0),

        // 8. SUNSET — Warm Espresso Editorial + Bottom Pill Dock
        new(
            Id: NexLinkThemeId.Sunset,
            Archetype: ThemeLayoutArchetype.ZenFloatingDock,
            DisplayName: "TERRACOTTA",
            LayoutBadge: "BOTTOM DOCK",
            Tagline: "Warm espresso studio sheet with terracotta accents, hairline rules, and a floating bottom pill dock.",
            IsDark: true,
            WindowBgHex: "#151110",
            SidebarBgHex: "#1C1614",
            SurfacePrimaryHex: "#1B1514",
            SurfaceSecondaryHex: "#241C1A",
            SurfaceElevatedHex: "#2D2320",
            SurfaceHoverHex: "#382B28",
            BorderSubtleHex: "#332724",
            BorderStrongHex: "#4D3A35",
            TextPrimaryHex: "#FAF5F2",
            TextSecondaryHex: "#C7B5AE",
            TextMutedHex: "#8C7A73",
            DefaultAccentHex: "#E07A5F",
            AccentSecondaryHex: "#F2CC8F",
            AccentForegroundHex: "#1A0B07",
            BackdropStartHex: "#151110",
            BackdropEndHex: "#191312",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Text, Segoe UI",
            DefaultCornerRadius: 0.0),

        // 9. NORD — Authentic Scandinavian Polar Night Top-Ribbon
        new(
            Id: NexLinkThemeId.Nord,
            Archetype: ThemeLayoutArchetype.EnterpriseRibbon,
            DisplayName: "NORDIC",
            LayoutBadge: "TOP RIBBON",
            Tagline: "Authentic Scandinavian Polar Night slate with Frost cyan top-ribbon navigation and crisp 4px framing.",
            IsDark: true,
            WindowBgHex: "#242933",
            SidebarBgHex: "#2E3440",
            SurfacePrimaryHex: "#2E3440",
            SurfaceSecondaryHex: "#3B4252",
            SurfaceElevatedHex: "#434C5E",
            SurfaceHoverHex: "#4C566A",
            BorderSubtleHex: "#3B4252",
            BorderStrongHex: "#4C566A",
            TextPrimaryHex: "#ECEFF4",
            TextSecondaryHex: "#D8DEE9",
            TextMutedHex: "#9099AB",
            DefaultAccentHex: "#88C0D0",
            AccentSecondaryHex: "#81A1C1",
            AccentForegroundHex: "#1D222B",
            BackdropStartHex: "#242933",
            BackdropEndHex: "#292F3A",
            HasRgbLightLines: false,
            FontFamilyName: "Segoe UI Variable Text, Segoe UI",
            DefaultCornerRadius: 4.0)
    ];

    public async Task LoadAndApplySavedThemeAsync(ResourceDictionary? targetResources = null, CancellationToken ct = default)
    {
        var saved = await _repository.GetSettingAsync<ThemeCustomization>("theme_customization", null, ct);
        _current = saved ?? new ThemeCustomization();
        ApplyToResources(_current, targetResources ?? System.Windows.Application.Current?.Resources);
        ThemeChanged?.Invoke(this, _current);
    }

    public async Task UpdateAndPersistThemeAsync(
        ThemeCustomization updated,
        ResourceDictionary? targetResources = null,
        CancellationToken ct = default)
    {
        _current = updated;
        ApplyToResources(_current, targetResources ?? System.Windows.Application.Current?.Resources);
        await _repository.SaveSettingAsync("theme_customization", _current, ct);
        ThemeChanged?.Invoke(this, _current);
    }

    public static void ApplyToResources(ThemeCustomization config, ResourceDictionary? resources)
    {
        if (resources is null) return;

        var palette = BuiltInThemes.FirstOrDefault(t => t.Id == config.Theme) ?? BuiltInThemes[0];
        ThemeLayoutArchetype archetype = palette.Archetype;

        Color windowBg = ParseHex(config.CustomBackgroundHex, palette.WindowBgHex);
        Color sidebarBg = ParseHex(null, palette.SidebarBgHex);
        Color surface1 = ParseHex(null, palette.SurfacePrimaryHex);
        Color surface2 = ParseHex(null, palette.SurfaceSecondaryHex);
        Color surfaceElevated = ParseHex(null, palette.SurfaceElevatedHex);
        Color surfaceHover = ParseHex(null, palette.SurfaceHoverHex);
        Color borderSubtle = ParseHex(null, palette.BorderSubtleHex);
        Color borderStrong = ParseHex(null, palette.BorderStrongHex);
        Color textPrimary = ParseHex(null, palette.TextPrimaryHex);
        Color textSecondary = ParseHex(null, palette.TextSecondaryHex);
        Color textMuted = ParseHex(null, palette.TextMutedHex);
        Color accent = ParseHex(config.CustomAccentHex, palette.DefaultAccentHex);
        Color accent2 = ParseHex(null, palette.AccentSecondaryHex);
        Color accentFg = string.IsNullOrWhiteSpace(config.CustomAccentHex)
            ? ParseHex(null, palette.AccentForegroundHex)
            : ComputeReadableForeground(accent);
        Color backdropStart = string.IsNullOrWhiteSpace(config.CustomBackgroundHex)
            ? ParseHex(null, palette.BackdropStartHex)
            : windowBg;
        Color backdropEnd = string.IsNullOrWhiteSpace(config.CustomBackgroundHex)
            ? ParseHex(null, palette.BackdropEndHex)
            : windowBg;

        StopActiveAnimations();

        Color accentHover = BlendColor(accent, Colors.White, palette.IsDark ? 0.16 : -0.12);
        Color accentSubtle = Color.FromArgb(palette.IsDark ? (byte)34 : (byte)28, accent.R, accent.G, accent.B);

        // Base Surfaces & Text
        SetBrush(resources, "WindowBackgroundBrush", windowBg);
        SetBrush(resources, "WindowBackdropBrush", CreateGradient(backdropStart, backdropEnd, 145));
        SetBrush(resources, "SidebarBackgroundBrush", sidebarBg);
        SetBrush(resources, "SurfacePrimaryBrush", surface1);
        SetBrush(resources, "SurfaceSecondaryBrush", surface2);
        SetBrush(resources, "SurfaceElevatedBrush", surfaceElevated);
        SetBrush(resources, "SurfaceHoverBrush", surfaceHover);
        SetBrush(resources, "BorderSubtleBrush", borderSubtle);
        SetBrush(resources, "BorderStrongBrush", borderStrong);
        SetBrush(resources, "TextPrimaryBrush", textPrimary);
        SetBrush(resources, "TextSecondaryBrush", textSecondary);
        SetBrush(resources, "TextMutedBrush", textMuted);

        // CRITICAL: Never apply rainbow gradients to AccentPrimaryBrush or icons/buttons!
        // Buttons & Icons ALWAYS stay clean, sharp, and monochrome/solid!
        SetBrush(resources, "AccentPrimaryBrush", accent);
        SetBrush(resources, "AccentSecondaryBrush", accent2);
        SetBrush(resources, "AccentHoverBrush", accentHover);
        SetBrush(resources, "AccentSubtleBrush", accentSubtle);
        SetBrush(resources, "AccentForegroundBrush", accentFg);

        // Flowing Hardware RGB Laser Line Brush (ONLY used on razor-thin 1px-2px light-pipe strips in Gaming HUD!)
        if (palette.HasRgbLightLines)
        {
            var rgbLaserHorizontal = CreateFlowingRgbLineBrush(seconds: 5.5);
            var rgbLaserVertical = CreateFlowingRgbLineBrush(seconds: 6.5, vertical: true);

            SetBrush(resources, "RgbLaserBrush", rgbLaserHorizontal);
            SetBrush(resources, "RgbVerticalLaserBrush", rgbLaserVertical);
            SetBrush(resources, "DividerLineBrush", rgbLaserHorizontal);

            // In Gaming HUD: Primary buttons are Stealth Matte Carbon with crisp White text & a 2px RGB bottom laser line!
            SetBrush(resources, "PrimaryButtonBackgroundBrush", Color.FromRgb(24, 29, 39));
            SetBrush(resources, "PrimaryButtonHoverBrush", Color.FromRgb(33, 40, 54));
            SetBrush(resources, "PrimaryButtonForegroundBrush", Colors.White);
            SetBrush(resources, "PrimaryButtonBorderBrush", Color.FromRgb(56, 66, 86));
            resources["PrimaryButtonBorderThickness"] = new Thickness(1);
            resources["ButtonRgbUnderlineVisibility"] = Visibility.Visible;
            resources["RgbLineVisibility"] = Visibility.Visible;

            SetBrush(resources, "AccentGradientBrush", Color.FromRgb(30, 37, 51));
            SetBrush(resources, "NavActiveBrush", Color.FromArgb(40, 226, 232, 240));
            SetBrush(resources, "HeroGradientBrush", CreateHeroGradient(Color.FromRgb(0, 240, 255), Color.FromRgb(120, 40, 255), 0.08));
        }
        else
        {
            SetBrush(resources, "RgbLaserBrush", accent);
            SetBrush(resources, "RgbVerticalLaserBrush", accent);
            SetBrush(resources, "DividerLineBrush", borderSubtle);

            Brush btnFill = archetype == ThemeLayoutArchetype.ClassicSidebar
                ? CreateGradient(accent, accent2, 120)
                : new SolidColorBrush(accent);
            if (btnFill is SolidColorBrush scb) scb.Freeze();

            SetBrush(resources, "PrimaryButtonBackgroundBrush", btnFill);
            SetBrush(resources, "PrimaryButtonHoverBrush", accentHover);
            SetBrush(resources, "PrimaryButtonForegroundBrush", accentFg);
            SetBrush(resources, "PrimaryButtonBorderBrush", Colors.Transparent);
            resources["PrimaryButtonBorderThickness"] = new Thickness(0);
            resources["ButtonRgbUnderlineVisibility"] = Visibility.Collapsed;
            resources["RgbLineVisibility"] = Visibility.Collapsed;

            SetBrush(resources, "AccentGradientBrush", btnFill);
            SetBrush(resources, "NavActiveBrush", archetype == ThemeLayoutArchetype.ClassicSidebar
                ? CreateGradient(WithAlpha(accent, 54), WithAlpha(accent, 8), 90)
                : new SolidColorBrush(WithAlpha(accent, 34)));
            SetBrush(resources, "HeroGradientBrush", archetype == ThemeLayoutArchetype.ClassicSidebar
                ? CreateHeroGradient(accent, accent2, palette.IsDark ? 0.20 : 0.11)
                : Brushes.Transparent);
        }

        // Morphological Card Surface, Border & Specular Light Geometry per Archetype!
        switch (archetype)
        {
            case ThemeLayoutArchetype.ClassicSidebar:
                // Preserves exact beloved AMOLED & LIGHT appearance!
                SetBrush(resources, "CardGradientBrush", CreateGradient(surface1, surface2, 115));
                SetBrush(resources, "CardBorderBrush", borderSubtle);
                resources["CardBorderThickness"] = new Thickness(1);
                resources["SubtleCardBorderThickness"] = new Thickness(1);
                SetBrush(resources, "CanvasPatternBrush", Brushes.Transparent);
                resources["AmbientOrbsVisibility"] = Visibility.Visible;
                break;

            case ThemeLayoutArchetype.FloatingIslands:
                // Linear "Wireframe in Moonlight": flat matte obsidian surface + 1px top specular highlight border!
                SetBrush(resources, "CardGradientBrush", surface1);
                SetBrush(resources, "CardBorderBrush", CreateTopSpecularBorderBrush(
                    Color.FromArgb(52, 255, 255, 255), borderSubtle));
                resources["CardBorderThickness"] = new Thickness(1);
                resources["SubtleCardBorderThickness"] = new Thickness(1);
                SetBrush(resources, "CanvasPatternBrush", Brushes.Transparent);
                resources["AmbientOrbsVisibility"] = palette.Id == NexLinkThemeId.Aurora ? Visibility.Visible : Visibility.Collapsed;
                break;

            case ThemeLayoutArchetype.TacticalHud:
                // Carbon Armored HUD + Subtle Micro-Dot Tech Grid + Sharp Gunmetal Borders!
                SetBrush(resources, "CardGradientBrush", surface1);
                SetBrush(resources, "CardBorderBrush", borderStrong);
                resources["CardBorderThickness"] = new Thickness(1);
                resources["SubtleCardBorderThickness"] = new Thickness(1);
                SetBrush(resources, "CanvasPatternBrush", CreateCarbonDotGridBrush(Color.FromArgb(20, 255, 255, 255)));
                resources["AmbientOrbsVisibility"] = Visibility.Collapsed;
                break;

            case ThemeLayoutArchetype.EnterpriseRibbon:
                // Executive Architectural Grid: 3px colored left accent bar + 1px crisp structural slate frame!
                SetBrush(resources, "CardGradientBrush", surface1);
                SetBrush(resources, "CardBorderBrush", CreateLeftRuleBorderBrush(accent, borderSubtle));
                resources["CardBorderThickness"] = new Thickness(3, 1, 1, 1);
                resources["SubtleCardBorderThickness"] = new Thickness(2, 1, 1, 1);
                SetBrush(resources, "CanvasPatternBrush", Brushes.Transparent);
                resources["AmbientOrbsVisibility"] = Visibility.Collapsed;
                break;

            case ThemeLayoutArchetype.ZenFloatingDock:
                // Notion / Craft Borderless Sheet: transparent/flat blocks with 1px bottom hairline rules only!
                SetBrush(resources, "CardGradientBrush", Color.FromArgb(110, surface1.R, surface1.G, surface1.B));
                SetBrush(resources, "CardBorderBrush", borderSubtle);
                resources["CardBorderThickness"] = new Thickness(0, 0, 0, 1);
                resources["SubtleCardBorderThickness"] = new Thickness(0, 0, 0, 1);
                SetBrush(resources, "CanvasPatternBrush", Brushes.Transparent);
                resources["AmbientOrbsVisibility"] = Visibility.Collapsed;
                break;
        }

        SetBrush(resources, "GlassBrush", WithAlpha(surfaceElevated, palette.IsDark ? (byte)220 : (byte)238));
        SetBrush(resources, "TopBarBrush", archetype == ThemeLayoutArchetype.ZenFloatingDock
            ? Brushes.Transparent
            : new SolidColorBrush(WithAlpha(surface1, palette.IsDark ? (byte)232 : (byte)244)));
        SetBrush(resources, "SidebarGlassBrush", WithAlpha(sidebarBg, palette.IsDark ? (byte)242 : (byte)248));
        SetBrush(resources, "SelectionBrush", WithAlpha(accent, 70));
        SetBrush(resources, "FocusRingBrush", WithAlpha(accent, 110));
        SetBrush(resources, "AmbientGlowBrush", CreateRadial(WithAlpha(accent, palette.IsDark ? (byte)76 : (byte)42), WithAlpha(accent, 0)));
        SetBrush(resources, "AmbientGlowSecondaryBrush", CreateRadial(WithAlpha(accent2, palette.IsDark ? (byte)56 : (byte)28), WithAlpha(accent2, 0)));
        SetBrush(resources, "VignetteBrush", archetype == ThemeLayoutArchetype.ClassicSidebar
            ? CreateRadial(Colors.Transparent, palette.IsDark ? Color.FromArgb(140, 0, 0, 0) : Color.FromArgb(32, 15, 23, 42))
            : Brushes.Transparent);

        // Status Brushes
        SetBrush(resources, "SuccessBrush", ParseHex(null, palette.IsDark ? "#22C55E" : "#16A34A"));
        SetBrush(resources, "SuccessSubtleBrush", Color.FromArgb(32, 34, 197, 94));
        SetBrush(resources, "WarningBrush", ParseHex(null, palette.IsDark ? "#F59E0B" : "#D97706"));
        SetBrush(resources, "WarningSubtleBrush", Color.FromArgb(32, 245, 158, 11));
        SetBrush(resources, "DangerBrush", ParseHex(null, palette.IsDark ? "#EF4444" : "#DC2626"));
        SetBrush(resources, "DangerSubtleBrush", Color.FromArgb(32, 239, 68, 68));

        // Concentric Corner Radii (outerRadius = innerRadius + padding harmony)
        double r = archetype == ThemeLayoutArchetype.ZenFloatingDock
            ? 0.0
            : Math.Clamp(config.CornerRadiusBase, 0, 22);

        resources["CardCornerRadius"] = new CornerRadius(r);
        resources["InnerCardCornerRadius"] = new CornerRadius(archetype switch
        {
            ThemeLayoutArchetype.ZenFloatingDock => 0.0,
            ThemeLayoutArchetype.TacticalHud => 2.0,
            ThemeLayoutArchetype.EnterpriseRibbon => 3.0,
            _ => Math.Max(0, r - 5)
        });
        resources["ControlCornerRadius"] = new CornerRadius(archetype switch
        {
            ThemeLayoutArchetype.ZenFloatingDock => 6.0,
            ThemeLayoutArchetype.TacticalHud => 2.5,
            ThemeLayoutArchetype.EnterpriseRibbon => 4.0,
            _ => Math.Max(0, r - 4)
        });
        resources["PillCornerRadius"] = new CornerRadius(archetype switch
        {
            ThemeLayoutArchetype.TacticalHud => 2.0,
            ThemeLayoutArchetype.EnterpriseRibbon => 4.0,
            _ => Math.Max(6, r + 8)
        });
        resources["HeroCornerRadius"] = new CornerRadius(archetype == ThemeLayoutArchetype.ZenFloatingDock ? 0 : Math.Max(0, r + 4));
        resources["DialKeyCornerRadius"] = new CornerRadius(archetype switch
        {
            ThemeLayoutArchetype.TacticalHud => 3.0,
            ThemeLayoutArchetype.EnterpriseRibbon => 4.0,
            ThemeLayoutArchetype.ZenFloatingDock => 8.0,
            ThemeLayoutArchetype.FloatingIslands => 12.0,
            _ => 26.0
        });

        // Workspace Stage Framing
        bool compact = config.Density == UiDensity.Compact;
        resources["PagePadding"] = archetype switch
        {
            ThemeLayoutArchetype.ZenFloatingDock => compact ? new Thickness(44, 14, 44, 92) : new Thickness(72, 22, 72, 96),
            ThemeLayoutArchetype.EnterpriseRibbon => compact ? new Thickness(20, 14, 20, 16) : new Thickness(26, 18, 26, 20),
            ThemeLayoutArchetype.TacticalHud => compact ? new Thickness(16, 14, 16, 16) : new Thickness(22, 18, 22, 20),
            _ => compact ? new Thickness(20, 16, 20, 16) : new Thickness(28, 22, 28, 22)
        };
        resources["CardPadding"] = archetype == ThemeLayoutArchetype.ZenFloatingDock
            ? new Thickness(4, 16, 4, 18)
            : (compact ? new Thickness(14) : new Thickness(20));
        resources["ListItemPadding"] = compact ? new Thickness(12, 8, 12, 8) : new Thickness(16, 12, 16, 12);
        resources["ControlHeight"] = compact ? 34.0 : 39.0;

        resources["SidebarWidth"] = config.Sidebar switch
        {
            SidebarAppearance.CompactIcons => 76.0,
            SidebarAppearance.ElevatedFloating => 240.0,
            _ => 248.0
        };
        resources["SidebarMargin"] = config.Sidebar == SidebarAppearance.ElevatedFloating
            ? new Thickness(12, 12, 0, 12)
            : new Thickness(0);
        resources["SidebarCornerRadius"] = config.Sidebar == SidebarAppearance.ElevatedFloating
            ? new CornerRadius(Math.Max(10, r + 4))
            : new CornerRadius(0);

        resources["PrimaryFontFamily"] = new System.Windows.Media.FontFamily(palette.FontFamilyName);
        resources["ActiveThemeName"] = palette.DisplayName;
        resources["ActiveThemeArchetype"] = archetype.ToString();
        resources["ActiveThemeIsRgb"] = palette.HasRgbLightLines;
        resources["ActiveThemeIsDark"] = palette.IsDark;

        // Clean Shadows: Zero blurry shadows in Minimal, Business, or Tactical HUD; crisp elevation in Light/Amoled/Islands
        bool enableCardShadow = archetype is ThemeLayoutArchetype.ClassicSidebar or ThemeLayoutArchetype.FloatingIslands;
        resources["CardShadow"] = enableCardShadow
            ? CreateShadow(Colors.Black, palette.IsDark ? 0.38 : 0.11, 24, 6)
            : null!;
        resources["GlowShadow"] = archetype == ThemeLayoutArchetype.ClassicSidebar
            ? CreateShadow(accent, palette.IsDark ? 0.42 : 0.22, 20, 0)
            : null!;
        resources["AccentGlowEffect"] = archetype == ThemeLayoutArchetype.ClassicSidebar
            ? CreateShadow(accent2, palette.IsDark ? 0.36 : 0.20, 26, 0)
            : null!;
        resources["SoftGlowEffect"] = archetype == ThemeLayoutArchetype.ClassicSidebar
            ? CreateShadow(accent, palette.IsDark ? 0.24 : 0.14, 14, 0)
            : null!;
        resources["RgbLineBloomEffect"] = palette.HasRgbLightLines
            ? CreateShadow(Color.FromRgb(0, 240, 255), 0.65, 10, 0)
            : null!;
    }

    private static LinearGradientBrush CreateTopSpecularBorderBrush(Color topHighlight, Color restBorder)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(topHighlight, 0.0));
        brush.GradientStops.Add(new GradientStop(restBorder, 0.08));
        brush.GradientStops.Add(new GradientStop(restBorder, 1.0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateLeftRuleBorderBrush(Color leftAccent, Color restBorder)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        brush.GradientStops.Add(new GradientStop(leftAccent, 0.0));
        brush.GradientStops.Add(new GradientStop(leftAccent, 0.015));
        brush.GradientStops.Add(new GradientStop(restBorder, 0.016));
        brush.GradientStops.Add(new GradientStop(restBorder, 1.0));
        brush.Freeze();
        return brush;
    }

    private static DrawingBrush CreateCarbonDotGridBrush(Color dotColor)
    {
        var dotFill = new SolidColorBrush(dotColor);
        dotFill.Freeze();

        var group = new GeometryGroup();
        group.Children.Add(new EllipseGeometry(new Point(2, 2), 0.85, 0.85));

        var drawing = new GeometryDrawing(dotFill, null, group);
        var brush = new DrawingBrush(drawing)
        {
            Viewport = new Rect(0, 0, 18, 18),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Creates a seamless, smooth horizontal hardware RGB light-pipe gradient (Chroma / Aura style)
    /// intended strictly for 1px-2px razor-thin accent lines.
    /// </summary>
    private static LinearGradientBrush CreateFlowingRgbLineBrush(double seconds, bool vertical = false)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = vertical ? new Point(0, 1) : new Point(1, 0),
            SpreadMethod = GradientSpreadMethod.Repeat
        };

        // Seamless cyclic spectrum (0.0 and 1.0 match identically so Repeat has zero seam!)
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0, 240, 255), 0.00));   // Cyber Cyan
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(99, 102, 241), 0.20));  // Electric Indigo
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(192, 38, 211), 0.40));  // Laser Violet
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 45, 85), 0.60));   // Tactical Crimson
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 148), 0.82));   // Razer Mint
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0, 240, 255), 1.00));   // Cyber Cyan (loop)

        var translate = new TranslateTransform(0, 0);
        brush.RelativeTransform = translate;

        var anim = new DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = TimeSpan.FromSeconds(seconds),
            RepeatBehavior = RepeatBehavior.Forever
        };
        translate.BeginAnimation(vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty, anim);
        ActiveAnimatedTransforms.Add(translate);

        return brush;
    }

    private static void StopActiveAnimations()
    {
        foreach (var animatable in ActiveAnimatedTransforms)
        {
            animatable.BeginAnimation(TranslateTransform.XProperty, null);
            animatable.BeginAnimation(TranslateTransform.YProperty, null);
        }
        ActiveAnimatedTransforms.Clear();
    }

    private static void SetBrush(ResourceDictionary dict, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        dict[key] = brush;
    }

    private static void SetBrush(ResourceDictionary dict, string key, Brush brush)
    {
        dict[key] = brush;
    }

    private static Color ParseHex(string? overrideHex, string fallbackHex)
    {
        string candidate = string.IsNullOrWhiteSpace(overrideHex) ? fallbackHex : overrideHex.Trim();
        try
        {
            if (ColorConverter.ConvertFromString(candidate) is Color c)
                return c;
        }
        catch
        {
        }
        return (Color)ColorConverter.ConvertFromString(fallbackHex);
    }

    private static Color ComputeReadableForeground(Color bg)
    {
        double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
        return luminance > 0.62 ? Color.FromRgb(10, 15, 24) : Colors.White;
    }

    private static Color BlendColor(Color baseColor, Color target, double amount)
    {
        if (amount < 0)
        {
            target = Colors.Black;
            amount = -amount;
        }
        byte r = (byte)Math.Clamp(baseColor.R + (target.R - baseColor.R) * amount, 0, 255);
        byte g = (byte)Math.Clamp(baseColor.G + (target.G - baseColor.G) * amount, 0, 255);
        byte b = (byte)Math.Clamp(baseColor.B + (target.B - baseColor.B) * amount, 0, 255);
        return Color.FromRgb(r, g, b);
    }

    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    private static LinearGradientBrush CreateGradient(Color start, Color end, double angleDegrees)
    {
        double rad = angleDegrees * Math.PI / 180.0;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - Math.Cos(rad) * 0.5, 0.5 - Math.Sin(rad) * 0.5),
            EndPoint = new Point(0.5 + Math.Cos(rad) * 0.5, 0.5 + Math.Sin(rad) * 0.5)
        };
        brush.GradientStops.Add(new GradientStop(start, 0.0));
        brush.GradientStops.Add(new GradientStop(end, 1.0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateHeroGradient(Color accent, Color accent2, double strength)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(WithAlpha(accent, (byte)Math.Clamp(strength * 255, 0, 255)), 0.0));
        brush.GradientStops.Add(new GradientStop(WithAlpha(accent2, (byte)Math.Clamp(strength * 0.55 * 255, 0, 255)), 0.55));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush CreateRadial(Color center, Color edge)
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(center, 0.0));
        brush.GradientStops.Add(new GradientStop(edge, 1.0));
        brush.Freeze();
        return brush;
    }

    private static DropShadowEffect CreateShadow(Color color, double opacity, double blur, double depth)
    {
        var effect = new DropShadowEffect
        {
            Color = color,
            Opacity = opacity,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270,
            RenderingBias = RenderingBias.Performance
        };
        effect.Freeze();
        return effect;
    }
}
