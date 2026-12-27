using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace GPoseCam;

public enum SelectedTrackKind
{
    None = 0,
    Camera = 1,
    Actor = 2,
}

public sealed class TimelineWidget
{
    private const float HeaderWidth = 176f;
    private const float RulerHeight = 38f;
    private const float CameraTrackHeight = 36f;
    private const float ActorTrackHeight = 42f;
    private const int MaxVisibleActorRows = 4;

    private static readonly string[] EasingNames = ["线性 Linear", "缓入缓出 Smooth", "缓入加速", "缓出减速", "强缓入缓出 Cubic"];

    // 多角色轨道区分色板（柔和且对比清晰）
    public static readonly Vector4[] ActorTrackColors =
    [
        new(0.56f, 0.36f, 0.84f, 1f), // 紫罗兰
        new(0.22f, 0.68f, 0.56f, 1f), // 翠绿青
        new(0.84f, 0.38f, 0.56f, 1f), // 玫瑰粉
        new(0.26f, 0.60f, 0.88f, 1f), // 天蓝
        new(0.82f, 0.60f, 0.24f, 1f), // 琥珀金
    ];

    public static Vector4 GetActorTrackColor(int trackIndex)
        => ActorTrackColors[Math.Abs(trackIndex) % ActorTrackColors.Length];

    private readonly Plugin _plugin;
    private readonly CameraEngine _engine;
    private readonly IClientState _clientState;

    public float PixelsPerFrame { get; set; } = 22f;
    public int SelectedCameraIndex { get; set; } = -1;
    public int SelectedActorTrackIndex { get; set; } = 0;
    public int SelectedActorKeyframeIndex { get; set; } = -1;
    public SelectedTrackKind ActiveSelection { get; set; } = SelectedTrackKind.None;
    public bool AutoFollowPlayhead { get; set; } = true;

    private bool _isScrubbing;
    private bool _isMiddlePanning;
    private float _panStartMouseX;
    private float _panStartScrollX;
    private int _draggingCameraIdx = -1;
    private int _draggingActorTrackIdx = -1;
    private int _draggingActorKfIdx = -1;
    private int _contextMenuFrame = 0;
    private int _contextMenuActorTrackIdx = 0;

    public TimelineWidget(Plugin plugin, CameraEngine engine, IClientState clientState)
    {
        _plugin = plugin;
        _engine = engine;
        _clientState = clientState;
    }

    public void ClampActorSelection(CameraTrack track)
    {
        track.EnsureActorTracksInitialized();
        SelectedActorTrackIndex = Math.Clamp(SelectedActorTrackIndex, 0, track.ActorTracks.Count - 1);
        var at = track.ActorTracks[SelectedActorTrackIndex];
        if (SelectedActorKeyframeIndex >= at.Keyframes.Count)
            SelectedActorKeyframeIndex = -1;
    }

    public ActorTrack GetActiveActorTrack(CameraTrack track)
    {
        ClampActorSelection(track);
        return track.ActorTracks[SelectedActorTrackIndex];
    }

    public void SelectCamera(int idx)
    {
        SelectedCameraIndex = idx;
        ActiveSelection = idx >= 0 ? SelectedTrackKind.Camera : SelectedTrackKind.None;
    }

    public void SelectActorKeyframe(int trackIdx, int kfIdx)
    {
        SelectedActorTrackIndex = Math.Max(0, trackIdx);
        SelectedActorKeyframeIndex = kfIdx;
        ActiveSelection = kfIdx >= 0 ? SelectedTrackKind.Actor : SelectedTrackKind.None;
    }

    public void ClearSelectionIfTrack(SelectedTrackKind kind)
    {
        if (kind == SelectedTrackKind.Camera)
        {
            SelectedCameraIndex = -1;
            if (ActiveSelection == SelectedTrackKind.Camera)
                ActiveSelection = SelectedActorKeyframeIndex >= 0 ? SelectedTrackKind.Actor : SelectedTrackKind.None;
        }
        else if (kind == SelectedTrackKind.Actor)
        {
            SelectedActorKeyframeIndex = -1;
            if (ActiveSelection == SelectedTrackKind.Actor)
                ActiveSelection = SelectedCameraIndex >= 0 ? SelectedTrackKind.Camera : SelectedTrackKind.None;
        }
    }

    public void Draw(CameraTrack track)
    {
        ClampActorSelection(track);
        DrawToolbar(track);
        ImGui.Spacing();
        DrawTimelineBody(track);
        ImGui.Spacing();
        DrawSelectedKeyframeBar(track);
    }

    private void DrawToolbar(CameraTrack track)
    {
        bool canPlay = _engine.CanPlay();
        bool isPlaying = _engine.State == PlaybackState.Playing || _engine.State == PlaybackState.Countdown;

        // 第一行：传输控制（自绘矢量按钮）+ 视图开关
        if (UiTheme.IconFirstFrame("tlFirst")) _engine.SeekFrame(0, lockPreview: true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("跳到第 0 帧");
        ImGui.SameLine(0f, 3f);

        if (UiTheme.IconPrevFrame("tlPrev")) _engine.SeekFrame(MathF.Max(0, MathF.Round(_engine.CurrentFrame) - 1), lockPreview: true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("上一帧 (-1)");
        ImGui.SameLine(0f, 6f);

        ImGui.BeginDisabled(!canPlay && !isPlaying);
        if (!isPlaying)
        {
            if (UiTheme.IconPlayButton("tlPreview", "播放预览", UiTheme.AccentGreen))
                _engine.Play(useCountdown: false, hideUi: false);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("立刻播放运镜与所有角色动作，并保持窗口显示");

            ImGui.SameLine(0f, 5f);
            string recLabel = track.CountdownSeconds > 0.05f
                ? $"录屏开拍({track.CountdownSeconds:0.#}s)"
                : "录屏开拍";
            if (UiTheme.IconPlayButton("tlRecord", recLabel, UiTheme.AccentCyan, recordDot: true))
                _engine.Play(useCountdown: true, hideUi: track.HideUiDuringPlayback);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("倒计时并在播放期间自动隐藏插件窗口（方便 OBS 录屏）");
        }
        else
        {
            if (UiTheme.IconPauseButton("tlPause", "暂停", UiTheme.AccentAmber))
                _engine.Pause();
        }
        ImGui.EndDisabled();

        ImGui.SameLine(0f, 6f);
        if (UiTheme.IconNextFrame("tlNext")) _engine.SeekFrame(MathF.Round(_engine.CurrentFrame) + 1, lockPreview: true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("下一帧 (+1)");
        ImGui.SameLine(0f, 3f);

        if (UiTheme.IconLastFrame("tlLast")) _engine.SeekFrame(track.TotalFrames, lockPreview: true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("跳到末尾帧");
        ImGui.SameLine(0f, 3f);

        if (UiTheme.IconStop("tlStop")) _engine.Stop();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("停止播放并释放镜头");

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();

        if (UiTheme.PillToggleButton("循环", track.Loop, UiTheme.AccentCyan))
        {
            track.Loop = !track.Loop;
            _plugin.SaveConfig();
        }
        ImGui.SameLine(0f, 4f);

        if (UiTheme.PillToggleButton("跟屏", AutoFollowPlayhead, UiTheme.AccentCyan))
            AutoFollowPlayhead = !AutoFollowPlayhead;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("播放时时间轴自动跟随红色游标横向滚动");

        ImGui.SameLine(0f, 4f);
        if (_engine.IsPreviewLocked)
        {
            if (UiTheme.PillToggleButton("释放镜头", true, UiTheme.AccentRed))
                _engine.IsPreviewLocked = false;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("归还 GPose 鼠标镜头控制权（在画面里直接拖鼠标或按 WASD 也会自动释放）");
        }
        else
        {
            bool hasAny = track.Keyframes.Count > 0 || track.BrioTotalFrames > 0;
            ImGui.BeginDisabled(!_clientState.IsGPosing || !hasAny);
            if (ImGui.Button("锁定预览", new Vector2(0, 24f)))
                _engine.IsPreviewLocked = true;
            ImGui.EndDisabled();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();

        if (ImGui.Button(" - ##zoomOut", new Vector2(24f, 24f)))
            PixelsPerFrame = Math.Clamp(PixelsPerFrame / 1.2f, 6f, 44f);
        ImGui.SameLine(0f, 3f);
        if (ImGui.Button(" + ##zoomIn", new Vector2(24f, 24f)))
            PixelsPerFrame = Math.Clamp(PixelsPerFrame * 1.2f, 6f, 44f);

        ImGui.SameLine();
        ImGui.TextDisabled($"{PixelsPerFrame:0}px/帧");

        // 第二行：快捷打帧 + 新增角色轨 + FPS(默认12) + 刻度
        int curFrameInt = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
        var activeTrack = track.ActorTracks[SelectedActorTrackIndex];
        var activeColor = GetActorTrackColor(SelectedActorTrackIndex);

        ImGui.BeginDisabled(!_clientState.IsGPosing);
        if (UiTheme.PillToggleButton("+ 镜头帧", true, UiTheme.AccentCyan, 23f))
            AddOrOverwriteCameraKeyframe(track, curFrameInt);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("记录当前 GPose 机位到红线所在帧，记录后不锁镜头，可直接挪去拍下一帧");

        ImGui.SameLine(0f, 4f);
        if (UiTheme.PillToggleButton("+ 角色轨", true, new Vector4(0.24f, 0.56f, 0.48f, 1f), 23f))
        {
            var created = _engine.CreateTrackForCurrentTarget(track);
            SelectedActorTrackIndex = track.ActorTracks.IndexOf(created);
            SelectedActorKeyframeIndex = -1;
            _plugin.SaveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("将当前 GPose 选中角色添加为新的一行独立动作轨道");

        ImGui.SameLine(0f, 4f);
        bool brioAvail = _engine.Brio.IsAvailable;
        ImGui.BeginDisabled(!brioAvail);
        if (UiTheme.PillToggleButton("+ 静态姿势", brioAvail, activeColor, 23f))
            AddOrOverwriteActorStaticKeyframe(track, SelectedActorTrackIndex, curFrameInt);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"记录到当前选中轨道「{activeTrack.TrackName}」的静态 Brio 姿势与位移");

        ImGui.SameLine(0f, 4f);
        if (UiTheme.PillToggleButton("+ 动态动作", true, UiTheme.AccentAmber, 23f))
            AddOrOverwriteActorDynamicKeyframe(track, SelectedActorTrackIndex, curFrameInt);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"记录到当前选中轨道「{activeTrack.TrackName}」的动态动画 ID 与倍速");
        ImGui.EndDisabled();

        ImGui.SameLine(0f, 4f);
        if (ImGui.Button("删当前帧", new Vector2(0, 23f)))
            DeleteAtFrame(track, SelectedActorTrackIndex, curFrameInt);

        ImGui.SameLine();
        ImGui.TextDisabled("| FPS:");
        ImGui.SameLine(0f, 4f);
        foreach (var presetFps in new[] { 12f, 24f, 30f, 60f })
        {
            bool active = MathF.Abs(track.Fps - presetFps) < 0.1f;
            if (UiTheme.PillToggleButton($"{presetFps:0}", active, UiTheme.AccentCyan, 23f))
            {
                track.Fps = presetFps;
                _plugin.SaveConfig();
            }
            ImGui.SameLine(0f, 3f);
        }

        float fps = track.Fps;
        ImGui.SetNextItemWidth(44);
        if (ImGui.InputFloat("##tlFps", ref fps, 0, 0, "%.0f"))
        {
            track.Fps = Math.Clamp(fps, 1f, 240f);
            _plugin.SaveConfig();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("刻度:");
        ImGui.SameLine(0f, 4f);
        int len = track.TimelineLengthFrames;
        ImGui.SetNextItemWidth(50);
        if (ImGui.InputInt("##tlLen", ref len, 0, 0))
        {
            track.TimelineLengthFrames = Math.Clamp(len, 24, 3600);
            _plugin.SaveConfig();
        }

        ImGui.SameLine();
        ImGui.TextColored(UiTheme.TextMuted, $"| {_engine.StatusText}");
    }

    private void DrawTimelineBody(CameraTrack track)
    {
        int actorCount = track.ActorTracks.Count;
        float totalGridHeight = RulerHeight + CameraTrackHeight + actorCount * ActorTrackHeight;
        int visibleActorRows = Math.Min(Math.Max(1, actorCount), MaxVisibleActorRows);
        float childHeight = RulerHeight + CameraTrackHeight + visibleActorRows * ActorTrackHeight + 18f;

        int maxFrames = track.EffectiveTimelineLength;
        float canvasWidth = Math.Max(420f, (maxFrames + 1) * PixelsPerFrame + 28f);

        // 左侧固定轨道头（多于4个角色时随右侧同步纵向滚动）
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.PanelDarkBg);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(0f, 0f));
        ImGui.BeginChild("##TimelineHeaders", new Vector2(HeaderWidth, childHeight), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawTrackHeaders(track);
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();

        ImGui.SameLine(0f, 3f);

        // 右侧可横向滚动、滚轮缩放的时间轴网格
        var canvasFlags = ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.PanelDarkBg);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(0f, 0f));
        ImGui.BeginChild("##TimelineCanvas", new Vector2(0, childHeight), true, canvasFlags);
        DrawTimelineGrid(track, maxFrames, canvasWidth, totalGridHeight);
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    private void DrawTrackHeaders(CameraTrack track)
    {
        var draw = ImGui.GetWindowDrawList();
        var winPos = ImGui.GetWindowPos();
        float w = ImGui.GetWindowWidth();

        // 顶部时码显示区
        draw.AddRectFilled(winPos, winPos + new Vector2(w, RulerHeight), ImGui.GetColorU32(new Vector4(0.145f, 0.155f, 0.175f, 1f)));
        draw.AddLine(winPos + new Vector2(0f, RulerHeight), winPos + new Vector2(w, RulerHeight), ImGui.GetColorU32(UiTheme.Border));

        float sec = _engine.CurrentFrame / Math.Max(1f, track.Fps);
        draw.AddText(winPos + new Vector2(10f, 5f), ImGui.GetColorU32(UiTheme.TextMain),
            $"第 {(int)MathF.Round(_engine.CurrentFrame):D3} / {track.TotalFrames:D3} 帧");
        draw.AddText(winPos + new Vector2(10f, 20f), ImGui.GetColorU32(UiTheme.AccentCyanSoft),
            $"{sec:0.00} s  ·  {track.Fps:0} FPS");

        // 镜头轨道头
        draw.AddRectFilled(winPos + new Vector2(0f, RulerHeight + 1f), winPos + new Vector2(3.5f, RulerHeight + CameraTrackHeight - 1f),
            ImGui.GetColorU32(UiTheme.AccentCyan));
        draw.AddLine(winPos + new Vector2(0f, RulerHeight + CameraTrackHeight), winPos + new Vector2(w, RulerHeight + CameraTrackHeight),
            ImGui.GetColorU32(UiTheme.Border));

        ImGui.SetCursorPos(new Vector2(8f, RulerHeight + 7f));
        bool camOn = track.CameraTrackEnabled;
        if (ImGui.Checkbox("##camEye", ref camOn))
        {
            track.CameraTrackEnabled = camOn;
            _plugin.SaveConfig();
        }
        ImGui.SameLine(0f, 6f);
        ImGui.TextColored(UiTheme.AccentCyanSoft, "镜头轨道");
        ImGui.SameLine(0f, 5f);
        ImGui.TextDisabled($"({track.Keyframes.Count})");

        // 多角色动作轨道头
        for (int i = 0; i < track.ActorTracks.Count; i++)
        {
            var at = track.ActorTracks[i];
            float yTop = RulerHeight + CameraTrackHeight + i * ActorTrackHeight;
            var color = GetActorTrackColor(i);
            bool isSelected = i == SelectedActorTrackIndex;

            if (isSelected)
            {
                draw.AddRectFilled(
                    winPos + new Vector2(0f, yTop),
                    winPos + new Vector2(w, yTop + ActorTrackHeight),
                    ImGui.GetColorU32(new Vector4(color.X * 0.25f, color.Y * 0.25f, color.Z * 0.25f, 0.55f)));
            }

            draw.AddRectFilled(
                winPos + new Vector2(0f, yTop + 1f),
                winPos + new Vector2(3.5f, yTop + ActorTrackHeight - 1f),
                ImGui.GetColorU32(color));
            draw.AddLine(
                winPos + new Vector2(0f, yTop + ActorTrackHeight),
                winPos + new Vector2(w, yTop + ActorTrackHeight),
                ImGui.GetColorU32(UiTheme.Border));

            ImGui.SetCursorPos(new Vector2(8f, yTop + 10f));
            bool en = at.Enabled;
            if (ImGui.Checkbox($"##actEye_{i}", ref en))
            {
                at.Enabled = en;
                _engine.Brio.ResetAppliedState(at);
                _plugin.SaveConfig();
            }

            ImGui.SameLine(0f, 5f);
            ImGui.PushStyleColor(ImGuiCol.Button, isSelected
                ? new Vector4(color.X * 0.40f, color.Y * 0.40f, color.Z * 0.40f, 0.85f)
                : new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(color.X * 0.35f, color.Y * 0.35f, color.Z * 0.35f, 0.70f));
            string display = at.TrackName.Length > 9 ? at.TrackName[..9] + "…" : at.TrackName;
            if (ImGui.Button($"{display} ({at.Keyframes.Count})##actSel_{i}", new Vector2(w - 54f, 22f)))
            {
                SelectedActorTrackIndex = i;
                SelectedActorKeyframeIndex = -1;
            }
            ImGui.PopStyleColor(2);
            if (ImGui.IsItemHovered())
            {
                string bindDesc = string.IsNullOrWhiteSpace(at.ActorName) ? "跟随当前 GPose 目标" : $"{at.ActorName} (#{at.ActorOccurrenceIndex + 1})";
                ImGui.SetTooltip($"{at.TrackName}\n绑定: {bindDesc}\n点击切换当前编辑轨道");
            }

            bool found = _clientState.IsGPosing && _engine.ResolveActorForTrack(at) != null;
            var dotPos = winPos + new Vector2(w - 13f, yTop + ActorTrackHeight * 0.5f);
            draw.AddCircleFilled(dotPos, 4.2f, ImGui.GetColorU32(found
                ? new Vector4(0.25f, 0.90f, 0.45f, 1f)
                : new Vector4(0.45f, 0.47f, 0.52f, 1f)));
        }
    }

    private void DrawTimelineGrid(CameraTrack track, int maxFrames, float canvasWidth, float totalGridHeight)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var canvasWinPos = ImGui.GetWindowPos();
        float winWidth = ImGui.GetWindowWidth();
        float scrollX = ImGui.GetScrollX();
        float fps = Math.Max(1f, track.Fps);
        var io = ImGui.GetIO();
        var mouse = ImGui.GetMousePos();

        // 滚轮锚点缩放 / Shift+滚轮横向滚动
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && MathF.Abs(io.MouseWheel) > 0.001f)
        {
            if (io.KeyShift)
            {
                ImGui.SetScrollX(Math.Max(0f, scrollX - io.MouseWheel * 56f));
                scrollX = ImGui.GetScrollX();
            }
            else
            {
                float oldPpf = PixelsPerFrame;
                float anchorFrame = Math.Max(0f, (mouse.X - origin.X) / oldPpf);
                float factor = io.MouseWheel > 0f ? 1.18f : 1f / 1.18f;
                PixelsPerFrame = Math.Clamp(oldPpf * factor, 6f, 44f);
                float mouseLocalX = mouse.X - canvasWinPos.X;
                float targetScroll = Math.Max(0f, anchorFrame * PixelsPerFrame - mouseLocalX);
                ImGui.SetScrollX(targetScroll);
                scrollX = targetScroll;
            }
        }

        // 播放自动跟屏
        if (AutoFollowPlayhead && _engine.State == PlaybackState.Playing && !_isScrubbing && !_isMiddlePanning)
        {
            float playheadLocalX = _engine.CurrentFrame * PixelsPerFrame;
            if (playheadLocalX < scrollX + 18f || playheadLocalX > scrollX + winWidth - 42f)
            {
                float targetScroll = Math.Max(0f, playheadLocalX - winWidth * 0.25f);
                ImGui.SetScrollX(targetScroll);
                scrollX = targetScroll;
            }
        }

        float ppf = PixelsPerFrame;
        canvasWidth = Math.Max(420f, (maxFrames + 1) * ppf + 28f);

        ImGui.InvisibleButton("##TimelineInteract", new Vector2(canvasWidth, totalGridHeight));
        bool isHovered = ImGui.IsItemHovered();
        bool isActive = ImGui.IsItemActive();

        // 中键拖拽平移
        if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            _isMiddlePanning = true;
            _panStartMouseX = mouse.X;
            _panStartScrollX = scrollX;
        }
        if (_isMiddlePanning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                ImGui.SetScrollX(Math.Max(0f, _panStartScrollX - (mouse.X - _panStartMouseX)));
            else
                _isMiddlePanning = false;
        }

        // 配色
        uint colRulerBg = ImGui.GetColorU32(new Vector4(0.145f, 0.155f, 0.175f, 1f));
        uint colTrackBg1 = ImGui.GetColorU32(new Vector4(0.112f, 0.120f, 0.136f, 1f));
        uint colTrackBgEven = ImGui.GetColorU32(new Vector4(0.100f, 0.108f, 0.122f, 1f));
        uint colTrackBgOdd = ImGui.GetColorU32(new Vector4(0.115f, 0.123f, 0.138f, 1f));
        uint colGridLine = ImGui.GetColorU32(new Vector4(0.21f, 0.225f, 0.255f, 0.65f));
        uint colGridMinor = ImGui.GetColorU32(new Vector4(0.27f, 0.29f, 0.33f, 0.85f));
        uint colGridSec = ImGui.GetColorU32(new Vector4(0.38f, 0.42f, 0.48f, 1f));
        uint colTextSec = ImGui.GetColorU32(new Vector4(0.84f, 0.90f, 0.96f, 1f));
        uint colTextFrame = ImGui.GetColorU32(new Vector4(0.60f, 0.64f, 0.70f, 1f));
        uint colBlueBound = ImGui.GetColorU32(new Vector4(0.20f, 0.56f, 0.86f, 0.92f));
        uint colRedBand = ImGui.GetColorU32(new Vector4(0.86f, 0.24f, 0.28f, 0.22f));
        uint colRedLine = ImGui.GetColorU32(new Vector4(0.92f, 0.28f, 0.30f, 1f));

        float yRulerEnd = origin.Y + RulerHeight;
        float yCamEnd = yRulerEnd + CameraTrackHeight;
        float yBottom = origin.Y + totalGridHeight;

        draw.AddRectFilled(origin, new Vector2(origin.X + canvasWidth, yRulerEnd), colRulerBg);
        draw.AddRectFilled(new Vector2(origin.X, yRulerEnd), new Vector2(origin.X + canvasWidth, yCamEnd), colTrackBg1);
        draw.AddLine(new Vector2(origin.X, yRulerEnd), new Vector2(origin.X + canvasWidth, yRulerEnd), colGridSec);
        draw.AddLine(new Vector2(origin.X, yCamEnd), new Vector2(origin.X + canvasWidth, yCamEnd), colGridSec);

        for (int i = 0; i < track.ActorTracks.Count; i++)
        {
            float y1 = yCamEnd + i * ActorTrackHeight;
            float y2 = y1 + ActorTrackHeight;
            draw.AddRectFilled(new Vector2(origin.X, y1), new Vector2(origin.X + canvasWidth, y2), i % 2 == 0 ? colTrackBgEven : colTrackBgOdd);
            draw.AddLine(new Vector2(origin.X, y2), new Vector2(origin.X + canvasWidth, y2), colGridSec);
        }

        // 帧网格竖线 + 双行刻度文字
        int labelStep = ppf >= 24f ? 1 : ppf >= 15f ? 2 : ppf >= 10f ? 4 : 6;
        int intFps = Math.Max(1, (int)MathF.Round(fps));
        int halfFps = Math.Max(1, intFps / 2);

        for (int f = 0; f <= maxFrames; f++)
        {
            float x = origin.X + f * ppf;
            bool isSec = f % intFps == 0;
            bool isHalf = f % halfFps == 0;

            draw.AddLine(
                new Vector2(x, isSec ? origin.Y : yRulerEnd),
                new Vector2(x, yBottom),
                isSec ? colGridSec : isHalf ? colGridMinor : colGridLine,
                isSec ? 1.4f : 1f);

            if (!isSec && isHalf)
                draw.AddLine(new Vector2(x, yRulerEnd - 6f), new Vector2(x, yRulerEnd), colGridSec);

            if (isSec)
                draw.AddText(new Vector2(x + 3f, origin.Y + 2f), colTextSec, $"{f / intFps}s");
            if (f % labelStep == 0 || isSec)
                draw.AddText(new Vector2(x + 2f, origin.Y + 19f), colTextFrame, f.ToString());
        }

        // 起止蓝色边界线
        draw.AddRectFilled(new Vector2(origin.X - 1f, origin.Y), new Vector2(origin.X + 2.5f, yBottom), colBlueBound);
        int endFrame = track.TotalFrames;
        if (endFrame > 0)
        {
            float xEnd = origin.X + (endFrame + 1) * ppf;
            draw.AddRectFilled(new Vector2(xEnd - 1.5f, origin.Y), new Vector2(xEnd + 1.5f, yBottom), colBlueBound);
        }

        // 轨道 1：镜头区间条 + 菱形关键帧
        if (track.Keyframes.Count >= 2)
        {
            int minF = track.Keyframes[0].Frame;
            int maxF = track.Keyframes[^1].Frame;
            float x1 = origin.X + minF * ppf + ppf * 0.5f;
            float x2 = origin.X + maxF * ppf + ppf * 0.5f;
            uint spanCol = ImGui.GetColorU32(track.CameraTrackEnabled
                ? new Vector4(0.18f, 0.56f, 0.84f, 0.28f)
                : new Vector4(0.45f, 0.47f, 0.50f, 0.14f));
            uint spanLine = ImGui.GetColorU32(track.CameraTrackEnabled
                ? new Vector4(0.32f, 0.72f, 0.96f, 0.65f)
                : new Vector4(0.45f, 0.47f, 0.50f, 0.30f));
            draw.AddRectFilled(new Vector2(x1, yRulerEnd + 8f), new Vector2(x2, yCamEnd - 8f), spanCol, 4f);
            draw.AddLine(new Vector2(x1, yRulerEnd + CameraTrackHeight * 0.5f), new Vector2(x2, yRulerEnd + CameraTrackHeight * 0.5f), spanLine, 1.5f);
        }

        for (int i = 0; i < track.Keyframes.Count; i++)
        {
            var kf = track.Keyframes[i];
            float cx = origin.X + kf.Frame * ppf + ppf * 0.5f;
            float cy = yRulerEnd + CameraTrackHeight * 0.5f;
            float r = Math.Clamp(ppf * 0.36f, 6f, 9.5f);
            bool sel = i == SelectedCameraIndex && ActiveSelection == SelectedTrackKind.Camera;

            uint fillCol = ImGui.GetColorU32(sel
                ? new Vector4(1.00f, 0.84f, 0.26f, 1f)
                : track.CameraTrackEnabled
                    ? new Vector4(0.32f, 0.80f, 1.00f, 1f)
                    : new Vector4(0.50f, 0.52f, 0.56f, 1f));
            uint borderCol = ImGui.GetColorU32(sel
                ? new Vector4(1f, 0.95f, 0.72f, 1f)
                : new Vector4(0.06f, 0.07f, 0.09f, 1f));

            draw.AddQuadFilled(new Vector2(cx, cy - r), new Vector2(cx + r, cy), new Vector2(cx, cy + r), new Vector2(cx - r, cy), fillCol);
            draw.AddQuad(new Vector2(cx, cy - r), new Vector2(cx + r, cy), new Vector2(cx, cy + r), new Vector2(cx - r, cy), borderCol, sel ? 1.8f : 1.3f);
        }

        // 轨道 2..N：多角色动作赛璐珞格
        for (int tIdx = 0; tIdx < track.ActorTracks.Count; tIdx++)
        {
            var at = track.ActorTracks[tIdx];
            var trackColor = GetActorTrackColor(tIdx);
            float rowTop = yCamEnd + tIdx * ActorTrackHeight;
            float rowBottom = rowTop + ActorTrackHeight;

            for (int i = 0; i < at.Keyframes.Count; i++)
            {
                var bk = at.Keyframes[i];
                int nextF = i + 1 < at.Keyframes.Count
                    ? at.Keyframes[i + 1].Frame
                    : Math.Max(bk.Frame + 1, endFrame + 1);
                if (nextF <= bk.Frame) nextF = bk.Frame + 1;

                float x1 = origin.X + bk.Frame * ppf + 1f;
                float x2 = origin.X + nextF * ppf - 1f;
                float y1 = rowTop + 4f;
                float y2 = rowBottom - 4f;
                bool sel = tIdx == SelectedActorTrackIndex && i == SelectedActorKeyframeIndex && ActiveSelection == SelectedTrackKind.Actor;
                bool isDyn = bk.Kind == ActorFrameKind.DynamicAnimation;

                Vector4 bgVec = !at.Enabled
                    ? new Vector4(0.18f, 0.19f, 0.21f, 0.50f)
                    : isDyn
                        ? (sel ? new Vector4(0.38f, 0.27f, 0.14f, 1f) : new Vector4(0.24f, 0.18f, 0.11f, 0.94f))
                        : (sel
                            ? new Vector4(trackColor.X * 0.48f, trackColor.Y * 0.48f, trackColor.Z * 0.48f, 1f)
                            : new Vector4(trackColor.X * 0.28f, trackColor.Y * 0.28f, trackColor.Z * 0.28f, 0.94f));

                Vector4 borderVec = isDyn
                    ? (sel ? new Vector4(1.00f, 0.74f, 0.30f, 1f) : new Vector4(0.54f, 0.38f, 0.18f, 0.95f))
                    : (sel ? new Vector4(MathF.Min(1f, trackColor.X + 0.25f), MathF.Min(1f, trackColor.Y + 0.25f), MathF.Min(1f, trackColor.Z + 0.25f), 1f)
                           : new Vector4(trackColor.X * 0.65f, trackColor.Y * 0.65f, trackColor.Z * 0.65f, 0.95f));

                Vector4 stripeVec = isDyn ? UiTheme.AccentAmber : trackColor;

                draw.AddRectFilled(new Vector2(x1, y1), new Vector2(x2, y2), ImGui.GetColorU32(bgVec), 3f);
                draw.AddRect(new Vector2(x1, y1), new Vector2(x2, y2), ImGui.GetColorU32(borderVec), 3f, ImDrawFlags.None, sel ? 1.8f : 1f);
                draw.AddRectFilled(new Vector2(x1, y1), new Vector2(Math.Min(x2, x1 + 4f), y2), ImGui.GetColorU32(stripeVec), 2f);

                string baseName = string.IsNullOrWhiteSpace(bk.Note)
                    ? (isDyn ? BrioBridge.ShortAnimName(bk.AnimationName) : $"{i + 1}")
                    : bk.Note;
                string label = isDyn ? $"[动] {baseName} ({bk.AnimationSpeed:0.#}x)" : $"[静] {baseName}";

                if (x2 - x1 >= 14f)
                {
                    draw.PushClipRect(new Vector2(x1 + 5f, y1), new Vector2(x2 - 2f, y2), true);
                    draw.AddText(new Vector2(x1 + 7f, y1 + 9f), ImGui.GetColorU32(at.Enabled ? UiTheme.TextMain : UiTheme.TextMuted), label);
                    draw.PopClipRect();
                }
            }
        }

        // 红色当前帧游标
        int curRounded = (int)MathF.Round(_engine.CurrentFrame);
        float curX = origin.X + curRounded * ppf;
        float lineX = curX + ppf * 0.5f;
        draw.AddRectFilled(new Vector2(curX, yRulerEnd), new Vector2(curX + ppf, yBottom), colRedBand);
        draw.AddLine(new Vector2(lineX, origin.Y + 17f), new Vector2(lineX, yBottom), colRedLine, 1.8f);

        string curLabel = curRounded.ToString();
        float badgeW = Math.Max(22f, ImGui.CalcTextSize(curLabel).X + 10f);
        float badgeX = Math.Max(origin.X, lineX - badgeW * 0.5f);
        draw.AddRectFilled(new Vector2(badgeX, origin.Y + 1f), new Vector2(badgeX + badgeW, origin.Y + 18f), colRedLine, 3f);
        draw.AddText(new Vector2(badgeX + (badgeW - ImGui.CalcTextSize(curLabel).X) * 0.5f, origin.Y + 2f),
            ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), curLabel);

        // 鼠标交互
        int hoverFrame = Math.Clamp((int)MathF.Floor((mouse.X - origin.X) / ppf), 0, maxFrames);
        int hoverActorTrack = mouse.Y >= yCamEnd && mouse.Y < yBottom
            ? Math.Clamp((int)MathF.Floor((mouse.Y - yCamEnd) / ActorTrackHeight), 0, track.ActorTracks.Count - 1)
            : SelectedActorTrackIndex;

        if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (mouse.Y >= yRulerEnd && mouse.Y < yCamEnd)
            {
                int hitCam = FindCameraKeyframeAt(track, origin.X, ppf, mouse.X);
                if (hitCam >= 0)
                {
                    SelectCamera(hitCam);
                    _draggingCameraIdx = hitCam;
                    _engine.SeekFrame(track.Keyframes[hitCam].Frame, lockPreview: true);
                }
                else
                {
                    _isScrubbing = true;
                    _engine.SeekFrame(hoverFrame, lockPreview: false);
                }
            }
            else if (mouse.Y >= yCamEnd && mouse.Y < yBottom)
            {
                SelectedActorTrackIndex = hoverActorTrack;
                int hitKf = FindActorKeyframeHeadAt(track.ActorTracks[hoverActorTrack], origin.X, ppf, mouse.X);
                if (hitKf >= 0)
                {
                    SelectActorKeyframe(hoverActorTrack, hitKf);
                    _draggingActorTrackIdx = hoverActorTrack;
                    _draggingActorKfIdx = hitKf;
                    _engine.SeekFrame(track.ActorTracks[hoverActorTrack].Keyframes[hitKf].Frame, lockPreview: true);
                }
                else
                {
                    _isScrubbing = true;
                    _engine.SeekFrame(hoverFrame, lockPreview: false);
                }
            }
            else
            {
                _isScrubbing = true;
                _engine.SeekFrame(hoverFrame, lockPreview: false);
            }
        }

        if (isActive && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (_draggingCameraIdx >= 0 && _draggingCameraIdx < track.Keyframes.Count)
            {
                if (track.Keyframes[_draggingCameraIdx].Frame != hoverFrame)
                {
                    track.Keyframes[_draggingCameraIdx].Frame = hoverFrame;
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
                }
            }
            else if (_draggingActorTrackIdx >= 0 && _draggingActorTrackIdx < track.ActorTracks.Count &&
                     _draggingActorKfIdx >= 0 && _draggingActorKfIdx < track.ActorTracks[_draggingActorTrackIdx].Keyframes.Count)
            {
                var dragged = track.ActorTracks[_draggingActorTrackIdx].Keyframes[_draggingActorKfIdx];
                if (dragged.Frame != hoverFrame)
                {
                    dragged.Frame = hoverFrame;
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
                }
            }
            else if (_isScrubbing)
            {
                if (curRounded != hoverFrame)
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
            }
        }

        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            if (_draggingCameraIdx >= 0 || _draggingActorKfIdx >= 0)
            {
                var selCam = (_draggingCameraIdx >= 0 && _draggingCameraIdx < track.Keyframes.Count) ? track.Keyframes[_draggingCameraIdx] : null;
                BrioPoseKeyframe? selActorKf = null;
                int selActorTr = _draggingActorTrackIdx;
                if (selActorTr >= 0 && selActorTr < track.ActorTracks.Count && _draggingActorKfIdx >= 0 && _draggingActorKfIdx < track.ActorTracks[selActorTr].Keyframes.Count)
                    selActorKf = track.ActorTracks[selActorTr].Keyframes[_draggingActorKfIdx];

                track.SortKeyframes();
                if (selCam != null) SelectCamera(track.Keyframes.IndexOf(selCam));
                if (selActorKf != null) SelectActorKeyframe(selActorTr, track.ActorTracks[selActorTr].Keyframes.IndexOf(selActorKf));
                _engine.Brio.ResetAppliedState();
                _plugin.SaveConfig();
            }

            _isScrubbing = false;
            _draggingCameraIdx = -1;
            _draggingActorTrackIdx = -1;
            _draggingActorKfIdx = -1;
        }

        // 右键菜单
        if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _contextMenuFrame = hoverFrame;
            _contextMenuActorTrackIdx = hoverActorTrack;
            SelectedActorTrackIndex = hoverActorTrack;
            _engine.SeekFrame(hoverFrame, lockPreview: false);
            ImGui.OpenPopup("##TimelineCtxMenu");
        }

        if (ImGui.BeginPopup("##TimelineCtxMenu"))
        {
            var ctxTrack = track.ActorTracks[Math.Clamp(_contextMenuActorTrackIdx, 0, track.ActorTracks.Count - 1)];
            ImGui.TextColored(UiTheme.AccentCyanSoft, $"第 {_contextMenuFrame} 帧 · {ctxTrack.TrackName}");
            ImGui.Separator();

            if (ImGui.MenuItem("在此帧打镜头关键帧", _clientState.IsGPosing))
                AddOrOverwriteCameraKeyframe(track, _contextMenuFrame);

            if (ImGui.MenuItem($"在此帧给 [{ctxTrack.TrackName}] 记录静态姿势 (Brio)", _clientState.IsGPosing && _engine.Brio.IsAvailable))
                AddOrOverwriteActorStaticKeyframe(track, _contextMenuActorTrackIdx, _contextMenuFrame);

            if (ImGui.MenuItem($"在此帧给 [{ctxTrack.TrackName}] 记录动态动作", _clientState.IsGPosing))
                AddOrOverwriteActorDynamicKeyframe(track, _contextMenuActorTrackIdx, _contextMenuFrame);

            ImGui.Separator();

            int camAt = track.Keyframes.FindIndex(k => k.Frame == _contextMenuFrame);
            if (ImGui.MenuItem("删除此帧镜头关键帧", camAt >= 0))
            {
                track.Keyframes.RemoveAt(camAt);
                ClearSelectionIfTrack(SelectedTrackKind.Camera);
                _plugin.SaveConfig();
            }

            int actAt = ctxTrack.Keyframes.FindIndex(k => k.Frame == _contextMenuFrame);
            if (ImGui.MenuItem($"删除此帧 [{ctxTrack.TrackName}] 动作", actAt >= 0))
            {
                ctxTrack.Keyframes.RemoveAt(actAt);
                ClearSelectionIfTrack(SelectedTrackKind.Actor);
                _engine.Brio.ResetAppliedState(ctxTrack);
                _plugin.SaveConfig();
            }

            ImGui.EndPopup();
        }
    }

    private void DrawSelectedKeyframeBar(CameraTrack track)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.CardBg);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 7f));
        ImGui.BeginChild("##QuickInspector", new Vector2(0, 38f), true, ImGuiWindowFlags.NoScrollbar);

        if (ActiveSelection == SelectedTrackKind.Camera && SelectedCameraIndex >= 0 && SelectedCameraIndex < track.Keyframes.Count)
        {
            var kf = track.Keyframes[SelectedCameraIndex];
            ImGui.TextColored(UiTheme.AccentCyanSoft, $"[镜头 #{SelectedCameraIndex + 1}]");
            ImGui.SameLine();

            int f = kf.Frame;
            ImGui.SetNextItemWidth(60f);
            if (ImGui.InputInt("帧##qiCamF", ref f, 0, 0))
            {
                kf.Frame = Math.Max(0, f);
                track.SortKeyframes();
                SelectCamera(track.Keyframes.IndexOf(kf));
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            float fovDeg = kf.FoVRadians * (180f / MathF.PI);
            ImGui.SetNextItemWidth(56f);
            if (ImGui.DragFloat("FOV##qiCamFov", ref fovDeg, 0.3f, 5f, 130f, "%.1f°"))
            {
                kf.FoVRadians = fovDeg * (MathF.PI / 180f);
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            float roll = kf.RollDegrees;
            ImGui.SetNextItemWidth(54f);
            if (ImGui.DragFloat("倾斜##qiCamRoll", ref roll, 0.5f, -180f, 180f, "%.1f°"))
            {
                kf.RollDegrees = roll;
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            int ease = (int)kf.Easing;
            ImGui.SetNextItemWidth(116f);
            if (ImGui.Combo("##qiCamEase", ref ease, EasingNames, EasingNames.Length))
            {
                kf.Easing = (EasingType)ease;
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            string note = kf.Note;
            ImGui.SetNextItemWidth(92f);
            if (ImGui.InputTextWithHint("##qiCamNote", "备注", ref note, 32))
            {
                kf.Note = note;
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            ImGui.BeginDisabled(!_clientState.IsGPosing);
            if (ImGui.Button("覆盖当前##qiCamOv"))
            {
                var captured = _engine.CaptureCurrentCamera(kf.Frame, kf.Note);
                if (captured != null)
                {
                    captured.Easing = kf.Easing;
                    track.Keyframes[SelectedCameraIndex] = captured;
                    _plugin.SaveConfig();
                }
            }
            ImGui.EndDisabled();

            ImGui.SameLine();
            if (UiTheme.PillToggleButton("删##qiCamDel", true, UiTheme.AccentRed, 22f))
            {
                track.Keyframes.RemoveAt(SelectedCameraIndex);
                ClearSelectionIfTrack(SelectedTrackKind.Camera);
                _plugin.SaveConfig();
            }
        }
        else if (ActiveSelection == SelectedTrackKind.Actor &&
                 SelectedActorTrackIndex >= 0 && SelectedActorTrackIndex < track.ActorTracks.Count &&
                 SelectedActorKeyframeIndex >= 0 && SelectedActorKeyframeIndex < track.ActorTracks[SelectedActorTrackIndex].Keyframes.Count)
        {
            var at = track.ActorTracks[SelectedActorTrackIndex];
            var bk = at.Keyframes[SelectedActorKeyframeIndex];
            bool isDyn = bk.Kind == ActorFrameKind.DynamicAnimation;
            var badgeCol = isDyn ? UiTheme.AccentAmber : GetActorTrackColor(SelectedActorTrackIndex);
            ImGui.TextColored(badgeCol, $"[{at.TrackName}·{(isDyn ? "动" : "静")} #{SelectedActorKeyframeIndex + 1}]");
            ImGui.SameLine();

            int f = bk.Frame;
            ImGui.SetNextItemWidth(56f);
            if (ImGui.InputInt("帧##qiBrF", ref f, 0, 0))
            {
                bk.Frame = Math.Max(0, f);
                at.SortKeyframes();
                SelectActorKeyframe(SelectedActorTrackIndex, at.Keyframes.IndexOf(bk));
                _engine.Brio.ResetAppliedState(at);
                _plugin.SaveConfig();
            }

            if (isDyn)
            {
                ImGui.SameLine();
                int animId = bk.AnimationId;
                ImGui.SetNextItemWidth(58f);
                if (ImGui.InputInt("ID##qiAnimId", ref animId, 0, 0))
                {
                    bk.AnimationId = (ushort)Math.Clamp(animId, 0, 65535);
                    bk.AnimationName = _engine.Brio.ResolveAnimationName(bk.AnimationId);
                    _engine.Brio.ResetAppliedState(at);
                    _plugin.SaveConfig();
                }

                ImGui.SameLine();
                float spd = bk.AnimationSpeed;
                ImGui.SetNextItemWidth(64f);
                if (ImGui.DragFloat("倍速##qiAnimSpd", ref spd, 0.05f, 0f, 3f, "%.2fx"))
                {
                    bk.AnimationSpeed = Math.Clamp(spd, 0f, 5f);
                    _engine.Brio.ResetAppliedState(at);
                    _plugin.SaveConfig();
                }
            }

            ImGui.SameLine();
            int ease = (int)bk.Easing;
            ImGui.SetNextItemWidth(isDyn ? 96f : 118f);
            if (ImGui.Combo("##qiBrEase", ref ease, EasingNames, EasingNames.Length))
            {
                bk.Easing = (EasingType)ease;
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            string note = bk.Note;
            ImGui.SetNextItemWidth(isDyn ? 82f : 116f);
            if (ImGui.InputTextWithHint("##qiBrNote", "名称/备注", ref note, 32))
            {
                bk.Note = note;
                _plugin.SaveConfig();
            }

            ImGui.SameLine();
            bool canOv = _clientState.IsGPosing && _engine.ResolveActorForTrack(at) != null && (isDyn || _engine.Brio.IsAvailable);
            ImGui.BeginDisabled(!canOv);
            if (ImGui.Button(isDyn ? "覆盖动作##qiBrOv" : "覆盖姿势##qiBrOv"))
            {
                var captured = isDyn
                    ? _engine.CaptureDynamicAnimForTrack(at, bk.Frame, bk.Note)
                    : _engine.CaptureStaticPoseForTrack(at, bk.Frame, bk.Note);
                if (captured != null)
                {
                    captured.Easing = bk.Easing;
                    at.Keyframes[SelectedActorKeyframeIndex] = captured;
                    _engine.Brio.ResetAppliedState(at);
                    _plugin.SaveConfig();
                }
            }
            ImGui.EndDisabled();

            ImGui.SameLine();
            if (UiTheme.PillToggleButton("删##qiBrDel", true, UiTheme.AccentRed, 22f))
            {
                at.Keyframes.RemoveAt(SelectedActorKeyframeIndex);
                ClearSelectionIfTrack(SelectedTrackKind.Actor);
                _engine.Brio.ResetAppliedState(at);
                _plugin.SaveConfig();
            }
        }
        else
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 2f);
            ImGui.TextColored(UiTheme.TextMuted, "点「+ 角色轨」添加多个角色同步编排  ·  滚轮缩放时间轴  ·  Shift+滚轮/中键拖拽平移  ·  右键任意角色行快捷打帧");
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    private int FindCameraKeyframeAt(CameraTrack track, float originX, float ppf, float mouseX)
    {
        float threshold = Math.Max(8f, ppf * 0.5f);
        for (int i = 0; i < track.Keyframes.Count; i++)
        {
            float cx = originX + track.Keyframes[i].Frame * ppf + ppf * 0.5f;
            if (MathF.Abs(mouseX - cx) <= threshold)
                return i;
        }
        return -1;
    }

    private int FindActorKeyframeHeadAt(ActorTrack at, float originX, float ppf, float mouseX)
    {
        float threshold = Math.Max(10f, ppf * 0.65f);
        for (int i = 0; i < at.Keyframes.Count; i++)
        {
            float x1 = originX + at.Keyframes[i].Frame * ppf;
            if (mouseX >= x1 - 4f && mouseX <= x1 + threshold)
                return i;
        }
        return -1;
    }

    private void AddOrOverwriteCameraKeyframe(CameraTrack track, int frame)
    {
        var kf = _engine.CaptureCurrentCamera(frame, $"第{frame}帧");
        if (kf == null)
            return;

        int exist = track.Keyframes.FindIndex(k => k.Frame == frame);
        if (exist >= 0) track.Keyframes[exist] = kf;
        else track.Keyframes.Add(kf);

        track.SortKeyframes();
        SelectCamera(track.Keyframes.IndexOf(kf));
        _engine.IsPreviewLocked = false;
        _plugin.SaveConfig();
    }

    private void AddOrOverwriteActorStaticKeyframe(CameraTrack track, int trackIdx, int frame)
    {
        var at = track.ActorTracks[Math.Clamp(trackIdx, 0, track.ActorTracks.Count - 1)];
        var bk = _engine.CaptureStaticPoseForTrack(at, frame, $"{at.Keyframes.Count + 1}");
        if (bk == null)
            return;

        int exist = at.Keyframes.FindIndex(k => k.Frame == frame);
        if (exist >= 0)
        {
            bk.Note = at.Keyframes[exist].Note;
            bk.Easing = at.Keyframes[exist].Easing;
            at.Keyframes[exist] = bk;
        }
        else
        {
            at.Keyframes.Add(bk);
        }

        at.SortKeyframes();
        SelectActorKeyframe(trackIdx, at.Keyframes.IndexOf(bk));
        _engine.Brio.ResetAppliedState(at);
        _plugin.SaveConfig();
    }

    private void AddOrOverwriteActorDynamicKeyframe(CameraTrack track, int trackIdx, int frame)
    {
        var at = track.ActorTracks[Math.Clamp(trackIdx, 0, track.ActorTracks.Count - 1)];
        var bk = _engine.CaptureDynamicAnimForTrack(at, frame);
        if (bk == null)
            return;

        int exist = at.Keyframes.FindIndex(k => k.Frame == frame);
        if (exist >= 0)
        {
            if (at.Keyframes[exist].Kind == ActorFrameKind.DynamicAnimation && !string.IsNullOrWhiteSpace(at.Keyframes[exist].Note))
                bk.Note = at.Keyframes[exist].Note;
            bk.Easing = at.Keyframes[exist].Easing;
            at.Keyframes[exist] = bk;
        }
        else
        {
            at.Keyframes.Add(bk);
        }

        at.SortKeyframes();
        SelectActorKeyframe(trackIdx, at.Keyframes.IndexOf(bk));
        _engine.Brio.ResetAppliedState(at);
        _plugin.SaveConfig();
    }

    private void DeleteAtFrame(CameraTrack track, int trackIdx, int frame)
    {
        bool changed = false;
        int camAt = track.Keyframes.FindIndex(k => k.Frame == frame);
        if (camAt >= 0)
        {
            track.Keyframes.RemoveAt(camAt);
            ClearSelectionIfTrack(SelectedTrackKind.Camera);
            changed = true;
        }

        var at = track.ActorTracks[Math.Clamp(trackIdx, 0, track.ActorTracks.Count - 1)];
        int actAt = at.Keyframes.FindIndex(k => k.Frame == frame);
        if (actAt >= 0)
        {
            at.Keyframes.RemoveAt(actAt);
            ClearSelectionIfTrack(SelectedTrackKind.Actor);
            _engine.Brio.ResetAppliedState(at);
            changed = true;
        }

        if (changed)
            _plugin.SaveConfig();
    }
}
