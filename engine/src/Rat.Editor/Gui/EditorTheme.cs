using System.Numerics;
using ImGuiNET;

namespace Rat.Editor.Gui;

/// <summary>
/// The editor's look (approved design): dark graphite surfaces in layers, depth from lit tops, inset fields and soft
/// shadows rather than colour, amber for what is selected or active, cyan for handles in the viewport.
/// </summary>
public static class EditorTheme
{
    public static readonly Vector4 Amber = new(0.96f, 0.66f, 0.22f, 1f);
    public static readonly Vector4 AmberDim = new(0.96f, 0.66f, 0.22f, 0.32f);
    public static readonly Vector4 Cyan = new(0.30f, 0.84f, 0.95f, 1f);
    public static readonly Vector4 Text = new(0.86f, 0.87f, 0.89f, 1f);
    public static readonly Vector4 TextDim = new(0.55f, 0.57f, 0.61f, 1f);
    public static readonly Vector4 TextIcon = new(0.655f, 0.682f, 0.722f, 1f);  // icons at rest (#a7aeb8)
    public static readonly Vector4 AmberText = new(0.965f, 0.77f, 0.37f, 1f);   // text on amber-lit surfaces
    // Surfaces, darkest to lightest.
    public static readonly Vector4 Well = new(0.075f, 0.078f, 0.086f, 1f);      // inset fields, the viewport's frame
    public static readonly Vector4 Base = new(0.105f, 0.109f, 0.12f, 1f);       // behind panels
    public static readonly Vector4 Panel = new(0.135f, 0.14f, 0.152f, 1f);      // panel bodies
    public static readonly Vector4 Raised = new(0.18f, 0.186f, 0.2f, 1f);       // buttons, headers
    public static readonly Vector4 RaisedTop = new(0.235f, 0.242f, 0.26f, 1f);  // their lit tops
    public static readonly Vector4 AxisX = new(0.93f, 0.33f, 0.31f, 1f);
    public static readonly Vector4 AxisY = new(0.45f, 0.82f, 0.32f, 1f);
    public static readonly Vector4 AxisZ = new(0.33f, 0.55f, 0.96f, 1f);

    public static void Apply(float scale)
    {
        var style = ImGui.GetStyle();
        style.WindowRounding = 5;
        style.ChildRounding = 4;
        style.FrameRounding = 3;
        style.PopupRounding = 4;
        style.GrabRounding = 3;
        style.TabRounding = 4;
        style.ScrollbarRounding = 6;
        style.WindowBorderSize = 1;
        style.FrameBorderSize = 1;
        style.PopupBorderSize = 1;
        style.TabBorderSize = 0;
        style.WindowPadding = new Vector2(8, 8);
        style.FramePadding = new Vector2(7, 4);
        style.ItemSpacing = new Vector2(7, 5);
        style.ItemInnerSpacing = new Vector2(5, 4);
        style.IndentSpacing = 14;
        style.ScrollbarSize = 12;
        style.GrabMinSize = 9;
        style.WindowMenuButtonPosition = ImGuiDir.None;
        style.SeparatorTextBorderSize = 1;
        style.DockingSeparatorSize = 3;
        style.ScaleAllSizes(scale);

        var c = style.Colors;
        void Set(ImGuiCol col, Vector4 v) => c[(int)col] = v;
        Set(ImGuiCol.Text, Text);
        Set(ImGuiCol.TextDisabled, TextDim);
        Set(ImGuiCol.WindowBg, Panel);
        Set(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        Set(ImGuiCol.PopupBg, new Vector4(0.16f, 0.165f, 0.18f, 0.98f));
        Set(ImGuiCol.Border, new Vector4(0f, 0f, 0f, 0.55f));
        Set(ImGuiCol.BorderShadow, new Vector4(1f, 1f, 1f, 0.03f));
        Set(ImGuiCol.FrameBg, Well);
        Set(ImGuiCol.FrameBgHovered, new Vector4(0.1f, 0.104f, 0.114f, 1f));
        Set(ImGuiCol.FrameBgActive, new Vector4(0.12f, 0.115f, 0.1f, 1f));
        Set(ImGuiCol.TitleBg, Base);
        Set(ImGuiCol.TitleBgActive, Base);
        Set(ImGuiCol.TitleBgCollapsed, Base);
        Set(ImGuiCol.MenuBarBg, Base);
        Set(ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0.12f));
        Set(ImGuiCol.ScrollbarGrab, new Vector4(0.27f, 0.28f, 0.3f, 1f));
        Set(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.34f, 0.35f, 0.38f, 1f));
        Set(ImGuiCol.ScrollbarGrabActive, Amber with { W = 0.8f });
        Set(ImGuiCol.CheckMark, Amber);
        Set(ImGuiCol.SliderGrab, Amber with { W = 0.8f });
        Set(ImGuiCol.SliderGrabActive, Amber);
        Set(ImGuiCol.Button, Raised);
        Set(ImGuiCol.ButtonHovered, RaisedTop);
        Set(ImGuiCol.ButtonActive, new Vector4(0.42f, 0.31f, 0.13f, 1f));
        Set(ImGuiCol.Header, AmberDim);
        Set(ImGuiCol.HeaderHovered, new Vector4(1f, 1f, 1f, 0.06f));
        Set(ImGuiCol.HeaderActive, Amber with { W = 0.45f });
        Set(ImGuiCol.Separator, new Vector4(0f, 0f, 0f, 0.6f));
        Set(ImGuiCol.SeparatorHovered, Amber with { W = 0.6f });
        Set(ImGuiCol.SeparatorActive, Amber);
        Set(ImGuiCol.ResizeGrip, new Vector4(0, 0, 0, 0));
        Set(ImGuiCol.ResizeGripHovered, Amber with { W = 0.5f });
        Set(ImGuiCol.ResizeGripActive, Amber);
        Set(ImGuiCol.Tab, Base);
        Set(ImGuiCol.TabHovered, Raised);
        Set(ImGuiCol.TabSelected, Panel);
        Set(ImGuiCol.TabSelectedOverline, Amber);
        Set(ImGuiCol.TabDimmed, Base);
        Set(ImGuiCol.TabDimmedSelected, Panel);
        Set(ImGuiCol.TabDimmedSelectedOverline, new Vector4(0, 0, 0, 0));
        Set(ImGuiCol.DockingPreview, Amber with { W = 0.35f });
        Set(ImGuiCol.DockingEmptyBg, Base);
        Set(ImGuiCol.TableHeaderBg, Raised);
        Set(ImGuiCol.TableBorderStrong, new Vector4(0, 0, 0, 0.6f));
        Set(ImGuiCol.TableBorderLight, new Vector4(0, 0, 0, 0.35f));
        Set(ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0));
        Set(ImGuiCol.TableRowBgAlt, new Vector4(1, 1, 1, 0.018f));
        Set(ImGuiCol.TextSelectedBg, Amber with { W = 0.3f });
        Set(ImGuiCol.DragDropTarget, Amber);
        Set(ImGuiCol.NavCursor, Amber with { W = 0.7f });
        Set(ImGuiCol.ModalWindowDimBg, new Vector4(0, 0, 0, 0.5f));
    }
}
