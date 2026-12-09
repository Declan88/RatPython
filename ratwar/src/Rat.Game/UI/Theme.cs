using System.Numerics;
using Rat.UI;

namespace Rat.Game;

/// <summary>RatWar's UI palette (theme.py): cool blue accents over deep night blues.</summary>
public static class Theme
{
    public static readonly Vector4 Accent = Rgba.Of(96, 165, 250), AccentDim = Rgba.Of(58, 100, 160), Fur = Rgba.Of(170, 138, 112),
        Text = Rgba.Of(240, 234, 230), Muted = Rgba.Of(160, 154, 166), Warn = Rgba.Of(255, 210, 120), Danger = Rgba.Of(220, 70, 70),
        Sidebar = Rgba.Of(9, 11, 19, 225), Card = Rgba.Of(18, 21, 33, 235), CardBorder = Rgba.Of(52, 62, 84),
        HealthGood = Rgba.Of(90, 200, 110), Headshot = Rgba.Of(255, 45, 45);
    /// <summary>Logical width of a menu's left column (the 3D preview lives to its right).</summary>
    public const float SidebarWidth = 900;
}
