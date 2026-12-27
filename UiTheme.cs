using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace GPoseCam;

/// <summary>
/// 专业剪辑暗黑风（CSP / DaVinci / Blender 风格）主题与自绘矢量控件库
/// 样式仅通过 PreDraw/PostDraw 作用于本插件窗口，不影响游戏原生 UI 与其他插件
/// </summary>
public static class UiTheme
{
    // 基础层级色（深炭灰）
    public static readonly Vector4 WindowBg = new(0.105f, 0.112f, 0.125f, 0.96f);
    public static readonly Vector4 TitleBg = new(0.075f, 0.082f, 0.095f, 1.00f);
    public static readonly Vector4 TitleBgActive = new(0.090f, 0.098f, 0.114f, 1.00f);
    public static readonly Vector4 CardBg = new(0.138f, 0.148f, 0.165f, 1.00f);
    public static readonly Vector4 PanelDarkBg = new(0.112f, 0.119f, 0.134f, 1.00f);
    public static readonly Vector4 FrameBg = new(0.175f, 0.190f, 0.215f, 1.00f);
    public static readonly Vector4 FrameBgHovered = new(0.225f, 0.245f, 0.280f, 1.00f);
    public static readonly Vector4 FrameBgActive = new(0.255f, 0.285f, 0.330f, 1.00f);
    public static readonly Vector4 Border = new(0.245f, 0.265f, 0.305f, 0.90f);

    // 语义强调色
    public static readonly Vector4 AccentCyan = new(0.18f, 0.56f, 0.84f, 1.00f);
    public static readonly Vector4 AccentCyanSoft = new(0.42f, 0.78f, 0.98f, 1.00f);
    public static readonly Vector4 AccentGreen = new(0.16f, 0.60f, 0.38f, 1.00f);
    public static readonly Vector4 AccentAmber = new(0.86f, 0.58f, 0.16f, 1.00f);
    public static readonly Vector4 AccentRed = new(0.86f, 0.25f, 0.28f, 1.00f);
    public static readonly Vector4 AccentPurple = new(0.56f, 0.36f, 0.84f, 1.00f);
    public static readonly Vector4 AccentPurpleSoft = new(0.78f, 0.62f, 0.98f, 1.00f);

    // 文字
    public static readonly Vector4 TextMain = new(0.93f, 0.94f, 0.96f, 1.00f);
    public static readonly Vector4 TextMuted = new(0.62f, 0.65f, 0.70f, 1.00f);

    private static int _pushedColors;
    private static int _pushedVars;

    public static void PushWindowTheme()
    {
        _pushedColors = 0;
        _pushedVars = 0;

        void PushC(ImGuiCol col, Vector4 v)
        {
            ImGui.PushStyleColor(col, v);
            _pushedColors++;
        }

        void PushF(ImGuiStyleVar var, float v)
        {
            ImGui.PushStyleVar(var, v);
            _pushedVars++;
        }

        void PushV(ImGuiStyleVar var, Vector2 v)
        {
            ImGui.PushStyleVar(var, v);
            _pushedVars++;
        }

        // 圆角与间距
        PushF(ImGuiStyleVar.WindowRounding, 8f);
        PushF(ImGuiStyleVar.ChildRounding, 6f);
        PushF(ImGuiStyleVar.FrameRounding, 4f);
        PushF(ImGuiStyleVar.GrabRounding, 4f);
        PushF(ImGuiStyleVar.TabRounding, 5f);
        PushF(ImGuiStyleVar.PopupRounding, 6f);
        PushF(ImGuiStyleVar.ScrollbarRounding, 6f);
        PushF(ImGuiStyleVar.WindowBorderSize, 1f);
        PushF(ImGuiStyleVar.ChildBorderSize, 1f);
        PushF(ImGuiStyleVar.FrameBorderSize, 0f);
        PushV(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f));
        PushV(ImGuiStyleVar.FramePadding, new Vector2(8f, 4f));
        PushV(ImGuiStyleVar.ItemSpacing, new Vector2(7f, 6f));

        // 色彩映射
        PushC(ImGuiCol.Text, TextMain);
        PushC(ImGuiCol.TextDisabled, TextMuted);
        PushC(ImGuiCol.WindowBg, WindowBg);
        PushC(ImGuiCol.ChildBg, CardBg);
        PushC(ImGuiCol.PopupBg, new Vector4(0.125f, 0.133f, 0.150f, 0.98f));
        PushC(ImGuiCol.Border, Border);
        PushC(ImGuiCol.BorderShadow, new Vector4(0f, 0f, 0f, 0f));

        PushC(ImGuiCol.TitleBg, TitleBg);
        PushC(ImGuiCol.TitleBgActive, TitleBgActive);
        PushC(ImGuiCol.TitleBgCollapsed, TitleBg);

        PushC(ImGuiCol.FrameBg, FrameBg);
        PushC(ImGuiCol.FrameBgHovered, FrameBgHovered);
        PushC(ImGuiCol.FrameBgActive, FrameBgActive);

        PushC(ImGuiCol.Button, new Vector4(0.205f, 0.220f, 0.248f, 1f));
        PushC(ImGuiCol.ButtonHovered, new Vector4(0.265f, 0.285f, 0.322f, 1f));
        PushC(ImGuiCol.ButtonActive, new Vector4(0.18f, 0.50f, 0.76f, 1f));

        PushC(ImGuiCol.Header, new Vector4(0.18f, 0.42f, 0.64f, 0.45f));
        PushC(ImGuiCol.HeaderHovered, new Vector4(0.20f, 0.48f, 0.74f, 0.65f));
        PushC(ImGuiCol.HeaderActive, new Vector4(0.20f, 0.52f, 0.80f, 0.85f));

        PushC(ImGuiCol.Tab, new Vector4(0.145f, 0.155f, 0.175f, 1f));
        PushC(ImGuiCol.TabHovered, new Vector4(0.20f, 0.48f, 0.74f, 0.80f));
        PushC(ImGuiCol.TabActive, new Vector4(0.18f, 0.52f, 0.78f, 1f));
        PushC(ImGuiCol.TabUnfocused, new Vector4(0.13f, 0.14f, 0.155f, 1f));
        PushC(ImGuiCol.TabUnfocusedActive, new Vector4(0.16f, 0.38f, 0.58f, 1f));

        PushC(ImGuiCol.CheckMark, AccentCyanSoft);
        PushC(ImGuiCol.SliderGrab, AccentCyan);
        PushC(ImGuiCol.SliderGrabActive, AccentCyanSoft);
        PushC(ImGuiCol.Separator, new Vector4(0.24f, 0.26f, 0.30f, 0.85f));

        PushC(ImGuiCol.TableHeaderBg, new Vector4(0.17f, 0.185f, 0.21f, 1f));
        PushC(ImGuiCol.TableRowBg, new Vector4(0f, 0f, 0f, 0f));
        PushC(ImGuiCol.TableRowBgAlt, new Vector4(1f, 1f, 1f, 0.028f));

        PushC(ImGuiCol.ScrollbarBg, new Vector4(0.085f, 0.092f, 0.105f, 0.90f));
        PushC(ImGuiCol.ScrollbarGrab, new Vector4(0.28f, 0.30f, 0.34f, 1f));
        PushC(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.36f, 0.39f, 0.44f, 1f));
        PushC(ImGuiCol.ScrollbarGrabActive, AccentCyan);
    }

    public static void PopWindowTheme()
    {
        if (_pushedColors > 0)
        {
            ImGui.PopStyleColor(_pushedColors);
            _pushedColors = 0;
        }
        if (_pushedVars > 0)
        {
            ImGui.PopStyleVar(_pushedVars);
            _pushedVars = 0;
        }
    }

    public static void DrawSectionHeader(string title, Vector4 accentColor)
    {
        var draw = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        float h = ImGui.GetTextLineHeight();
        draw.AddRectFilled(pos + new Vector2(0f, 1f), pos + new Vector2(3.5f, h - 1f), ImGui.GetColorU32(accentColor), 2f);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f);
        ImGui.TextColored(new Vector4(
            MathF.Min(1f, accentColor.X * 0.45f + 0.55f),
            MathF.Min(1f, accentColor.Y * 0.45f + 0.55f),
            MathF.Min(1f, accentColor.Z * 0.45f + 0.55f),
            1f), title);
    }

    public static bool ToggleSwitch(string id, ref bool value, string label = "")
    {
        var draw = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        float height = 18f;
        float width = 34f;
        float radius = height * 0.5f;

        bool clicked = ImGui.InvisibleButton(id, new Vector2(width, height));
        if (clicked)
            value = !value;

        bool hovered = ImGui.IsItemHovered();
        uint bgCol = ImGui.GetColorU32(value
            ? (hovered ? new Vector4(0.20f, 0.68f, 0.44f, 1f) : AccentGreen)
            : (hovered ? new Vector4(0.28f, 0.30f, 0.34f, 1f) : new Vector4(0.22f, 0.24f, 0.27f, 1f)));

        draw.AddRectFilled(pos, pos + new Vector2(width, height), bgCol, radius);
        float knobX = value ? pos.X + width - radius : pos.X + radius;
        draw.AddCircleFilled(new Vector2(knobX, pos.Y + radius), radius - 2.5f, ImGui.GetColorU32(new Vector4(0.96f, 0.97f, 0.99f, 1f)));

        if (!string.IsNullOrEmpty(label))
        {
            ImGui.SameLine(0f, 7f);
            ImGui.TextUnformatted(label);
        }

        return clicked;
    }

    public static bool IconFirstFrame(string id, float width = 26f, float height = 24f)
    {
        bool clicked = ImGui.Button($"##{id}", new Vector2(width, height));
        var (min, max) = GetItemRect();
        var c = (min + max) * 0.5f;
        var draw = ImGui.GetWindowDrawList();
        uint col = ImGui.GetColorU32(TextMain);

        draw.AddRectFilled(new Vector2(c.X - 5.5f, c.Y - 4.5f), new Vector2(c.X - 3.7f, c.Y + 4.5f), col, 0.5f);
        draw.AddTriangleFilled(
            new Vector2(c.X - 2.5f, c.Y),
            new Vector2(c.X + 4.8f, c.Y - 4.8f),
            new Vector2(c.X + 4.8f, c.Y + 4.8f),
            col);
        return clicked;
    }

    public static bool IconPrevFrame(string id, float width = 24f, float height = 24f)
    {
        bool clicked = ImGui.Button($"##{id}", new Vector2(width, height));
        var (min, max) = GetItemRect();
        var c = (min + max) * 0.5f;
        var draw = ImGui.GetWindowDrawList();
        uint col = ImGui.GetColorU32(TextMain);

        draw.AddTriangleFilled(
            new Vector2(c.X - 3.8f, c.Y),
            new Vector2(c.X + 3.8f, c.Y - 4.8f),
            new Vector2(c.X + 3.8f, c.Y + 4.8f),
            col);
        return clicked;
    }

    public static bool IconNextFrame(string id, float width = 24f, float height = 24f)
    {
        bool clicked = ImGui.Button($"##{id}", new Vector2(width, height));
        var (min, max) = GetItemRect();
        var c = (min + max) * 0.5f;
        var draw = ImGui.GetWindowDrawList();
        uint col = ImGui.GetColorU32(TextMain);

        draw.AddTriangleFilled(
            new Vector2(c.X + 3.8f, c.Y),
            new Vector2(c.X - 3.8f, c.Y - 4.8f),
            new Vector2(c.X - 3.8f, c.Y + 4.8f),
            col);
        return clicked;
    }

    public static bool IconLastFrame(string id, float width = 26f, float height = 24f)
    {
        bool clicked = ImGui.Button($"##{id}", new Vector2(width, height));
        var (min, max) = GetItemRect();
        var c = (min + max) * 0.5f;
        var draw = ImGui.GetWindowDrawList();
        uint col = ImGui.GetColorU32(TextMain);

        draw.AddTriangleFilled(
            new Vector2(c.X + 2.5f, c.Y),
            new Vector2(c.X - 4.8f, c.Y - 4.8f),
            new Vector2(c.X - 4.8f, c.Y + 4.8f),
            col);
        draw.AddRectFilled(new Vector2(c.X + 3.7f, c.Y - 4.5f), new Vector2(c.X + 5.5f, c.Y + 4.5f), col, 0.5f);
        return clicked;
    }

    public static bool IconStop(string id, float width = 26f, float height = 24f)
    {
        bool clicked = ImGui.Button($"##{id}", new Vector2(width, height));
        var (min, max) = GetItemRect();
        var c = (min + max) * 0.5f;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(c - new Vector2(4.2f, 4.2f), c + new Vector2(4.2f, 4.2f), ImGui.GetColorU32(TextMain), 1f);
        return clicked;
    }

    public static bool IconPlayButton(string id, string text, Vector4 bgColor, bool recordDot = false, float height = 24f)
    {
        var textSize = ImGui.CalcTextSize(text);
        float w = textSize.X + 30f;

        var hoveredCol = new Vector4(
            MathF.Min(1f, bgColor.X + 0.08f),
            MathF.Min(1f, bgColor.Y + 0.08f),
            MathF.Min(1f, bgColor.Z + 0.08f),
            bgColor.W);

        ImGui.PushStyleColor(ImGuiCol.Button, bgColor);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hoveredCol);
        bool clicked = ImGui.Button($"##{id}", new Vector2(w, height));
        ImGui.PopStyleColor(2);

        var (min, max) = GetItemRect();
        var draw = ImGui.GetWindowDrawList();
        float cy = (min.Y + max.Y) * 0.5f;
        uint fg = ImGui.GetColorU32(new Vector4(0.98f, 0.99f, 1f, 1f));

        if (recordDot)
        {
            draw.AddCircleFilled(new Vector2(min.X + 12f, cy), 4.2f, ImGui.GetColorU32(AccentRed));
            draw.AddCircle(new Vector2(min.X + 12f, cy), 5.8f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.7f)), 0, 1.2f);
        }
        else
        {
            draw.AddTriangleFilled(
                new Vector2(min.X + 16.5f, cy),
                new Vector2(min.X + 9f, cy - 4.8f),
                new Vector2(min.X + 9f, cy + 4.8f),
                fg);
        }

        draw.AddText(new Vector2(min.X + 22f, cy - textSize.Y * 0.5f), fg, text);
        return clicked;
    }

    public static bool IconPauseButton(string id, string text, Vector4 bgColor, float height = 24f)
    {
        var textSize = ImGui.CalcTextSize(text);
        float w = textSize.X + 30f;

        var hoveredCol = new Vector4(
            MathF.Min(1f, bgColor.X + 0.08f),
            MathF.Min(1f, bgColor.Y + 0.08f),
            MathF.Min(1f, bgColor.Z + 0.08f),
            bgColor.W);

        ImGui.PushStyleColor(ImGuiCol.Button, bgColor);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hoveredCol);
        bool clicked = ImGui.Button($"##{id}", new Vector2(w, height));
        ImGui.PopStyleColor(2);

        var (min, max) = GetItemRect();
        var draw = ImGui.GetWindowDrawList();
        float cy = (min.Y + max.Y) * 0.5f;
        uint fg = ImGui.GetColorU32(new Vector4(0.98f, 0.99f, 1f, 1f));

        draw.AddRectFilled(new Vector2(min.X + 9f, cy - 4.8f), new Vector2(min.X + 11.8f, cy + 4.8f), fg, 0.8f);
        draw.AddRectFilled(new Vector2(min.X + 14.2f, cy - 4.8f), new Vector2(min.X + 17f, cy + 4.8f), fg, 0.8f);
        draw.AddText(new Vector2(min.X + 22f, cy - textSize.Y * 0.5f), fg, text);
        return clicked;
    }

    public static bool PillToggleButton(string label, bool active, Vector4 activeColor, float height = 24f)
    {
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, activeColor);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(
                MathF.Min(1f, activeColor.X + 0.08f),
                MathF.Min(1f, activeColor.Y + 0.08f),
                MathF.Min(1f, activeColor.Z + 0.08f),
                1f));
        }

        bool clicked = ImGui.Button(label, new Vector2(0, height));

        if (active)
            ImGui.PopStyleColor(2);

        return clicked;
    }

    private static (Vector2 Min, Vector2 Max) GetItemRect()
        => (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
}
