using CommunityToolkit.Mvvm.ComponentModel;
using NexLink.Core.Models;
using NexLink.Windows.Themes;

namespace NexLink.Windows.ViewModels;

public sealed partial class ThemeOptionViewModel : ObservableObject
{
    public ThemeOptionViewModel(ThemePaletteDefinition palette)
    {
        Id = palette.Id;
        Archetype = palette.Archetype;
        ArchetypeKey = palette.Archetype.ToString();
        DisplayName = palette.DisplayName;
        Tagline = palette.Tagline;
        IsRgb = palette.HasRgbLightLines;
        IsDark = palette.IsDark;
        BackgroundHex = palette.WindowBgHex;
        SidebarHex = palette.SidebarBgHex;
        SurfaceHex = palette.SurfacePrimaryHex;
        BorderHex = palette.BorderStrongHex;
        AccentHex = palette.DefaultAccentHex;
        AccentSecondaryHex = palette.AccentSecondaryHex;
        TextHex = palette.TextPrimaryHex;
        ModeBadge = palette.LayoutBadge;
    }

    public NexLinkThemeId Id { get; }
    public ThemeLayoutArchetype Archetype { get; }
    public string ArchetypeKey { get; }
    public string DisplayName { get; }
    public string Tagline { get; }
    public bool IsRgb { get; }
    public bool IsDark { get; }
    public string BackgroundHex { get; }
    public string SidebarHex { get; }
    public string SurfaceHex { get; }
    public string BorderHex { get; }
    public string AccentHex { get; }
    public string AccentSecondaryHex { get; }
    public string TextHex { get; }
    public string ModeBadge { get; }

    [ObservableProperty]
    private bool _isActive;
}
