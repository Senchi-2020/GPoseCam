using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace GPoseCam;

public sealed class TimelineWidget
{
    private const float HeaderWidth = 158f;
    private const float RulerHeight = 36f;
    private const float CameraTrackHeight = 34f;
    private const float BrioTrackHeight = 46f;
    private const float TotalGridHeight = RulerHeight + CameraTrackHeight + BrioTrackHeight;

    private readonly Plugin _plugin;
    private readonly CameraEngine _engine;
    private readonly IClientState _clientState;

    public float PixelsPerFrame { get; set; } = 16f;
    public int SelectedCameraIndex { get; set; } = -1;
    public int SelectedBrioIndex { get; set; } = -1;

    private bool _isScrubbing;
    private int _draggingCameraIdx = -1;
    private int _draggingBrioIdx = -1;
    private int _contextMenuFrame = 0;

    public TimelineWidget(Plugin plugin, CameraEngine engine, IClientState clientState)
    {
        _plugin = plugin;
        _engine = engine;
        _clientState = clientState;
    }

    public void Draw(CameraTrack track)
    {
        DrawToolbar(track);
        ImGui.Spacing();
        DrawTimelineBody(track);
    }

    private void DrawToolbar(CameraTrack track)
    {
        bool canPlay = _engine.CanPlay();
        bool isPlaying = _engine.State == PlaybackState.Playing || _engine.State == PlaybackState.Countdown;

        // 缩放
        if (ImGui.SmallButton("缩放-"))
            PixelsPerFrame = Math.Clamp(PixelsPerFrame - 3f, 8f, 36f);
        ImGui.SameLine();
        if (ImGui.SmallButton("缩放+"))
            PixelsPerFrame = Math.Clamp(PixelsPerFrame + 3f, 8f, 36f);

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();

        // 播放控制
        if (ImGui.SmallButton("|<<")) _engine.SeekFrame(0, lockPreview: true);
        ImGui.SameLine();
        if (ImGui.SmallButton("<")) _engine.SeekFrame(MathF.Max(0, MathF.Round(_engine.CurrentFrame) - 1), lockPreview: true);
        ImGui.SameLine();

        ImGui.BeginDisabled(!canPlay && !isPlaying);
        if (!isPlaying)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.18f, 0.58f, 0.30f, 1f));
            if (ImGui.SmallButton("播放预览"))
                _engine.Play(useCountdown: false, hideUi: false);
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("立刻播放运镜，并保持插件窗口显示（方便调试与查看时间轴）");

            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.20f, 0.48f, 0.78f, 1f));
            string recLabel = track.CountdownSeconds > 0.05f
                ? $"录屏开拍({track.CountdownSeconds:0.#}s)"
                : "录屏开拍";
            if (ImGui.SmallButton(recLabel))
                _engine.Play(useCountdown: true, hideUi: track.HideUiDuringPlayback);
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("按「拍片设置」倒计时并在播放期间自动隐藏插件窗口（方便 OBS 录屏）");
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.75f, 0.48f, 0.12f, 1f));
            if (ImGui.SmallButton("暂停"))
                _engine.Pause();
            ImGui.PopStyleColor();
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.SmallButton(">")) _engine.SeekFrame(MathF.Round(_engine.CurrentFrame) + 1, lockPreview: true);
        ImGui.SameLine();
        if (ImGui.SmallButton(">>|")) _engine.SeekFrame(track.TotalFrames, lockPreview: true);
        ImGui.SameLine();
        if (ImGui.SmallButton("停止")) _engine.Stop();

        ImGui.SameLine();
        bool loop = track.Loop;
        if (loop) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.24f, 0.48f, 0.78f, 1f));
        if (ImGui.SmallButton("循环"))
        {
            track.Loop = !loop;
            _plugin.SaveConfig();
        }
        if (loop) ImGui.PopStyleColor();

        ImGui.SameLine();
        if (_engine.IsPreviewLocked)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.68f, 0.24f, 0.24f, 1f));
            if (ImGui.SmallButton("释放镜头"))
                _engine.IsPreviewLocked = false;
            ImGui.PopStyleColor();
        }
        else
        {
            ImGui.BeginDisabled(!_clientState.IsGPosing || (track.Keyframes.Count == 0 && track.BrioKeyframes.Count == 0));
            if (ImGui.SmallButton("锁定预览"))
                _engine.IsPreviewLocked = true;
            ImGui.EndDisabled();
        }

        ImGui.SameLine();
        ImGui.TextDisabled($"  第 {_engine.CurrentFrame:0} / {track.TotalFrames} 帧");

        // 第二行：快捷打帧 + FPS + 总刻度长度
        int curFrameInt = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
        ImGui.BeginDisabled(!_clientState.IsGPosing);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.18f, 0.46f, 0.74f, 1f));
        if (ImGui.SmallButton("+ 镜头帧"))
            AddOrOverwriteCameraKeyframe(track, curFrameInt);
        ImGui.PopStyleColor();

        ImGui.SameLine();
        bool brioAvail = _engine.Brio.IsAvailable;
        ImGui.BeginDisabled(!brioAvail);
        ImGui.PushStyleColor(ImGuiCol.Button, brioAvail ? new Vector4(0.54f, 0.34f, 0.76f, 1f) : new Vector4(0.35f, 0.35f, 0.35f, 1f));
        if (ImGui.SmallButton("+ Brio动作帧"))
            AddOrOverwriteBrioKeyframe(track, curFrameInt);
        ImGui.PopStyleColor();
        ImGui.EndDisabled();
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.SmallButton("删除当前帧"))
            DeleteAtFrame(track, curFrameInt);

        ImGui.SameLine();
        ImGui.TextDisabled("| FPS:");
        ImGui.SameLine();
        foreach (var presetFps in new[] { 24f, 30f, 60f })
        {
            bool active = MathF.Abs(track.Fps - presetFps) < 0.1f;
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.24f, 0.48f, 0.78f, 1f));
            if (ImGui.SmallButton($"{presetFps:0}"))
            {
                track.Fps = presetFps;
                _plugin.SaveConfig();
            }
            if (active) ImGui.PopStyleColor();
            ImGui.SameLine();
        }

        float fps = track.Fps;
        ImGui.SetNextItemWidth(48);
        if (ImGui.InputFloat("##tlFps", ref fps, 0, 0, "%.0f"))
        {
            track.Fps = Math.Clamp(fps, 1f, 240f);
            _plugin.SaveConfig();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("刻度:");
        ImGui.SameLine();
        int len = track.TimelineLengthFrames;
        ImGui.SetNextItemWidth(56);
        if (ImGui.InputInt("##tlLen", ref len, 0, 0))
        {
            track.TimelineLengthFrames = Math.Clamp(len, 30, 3600);
            _plugin.SaveConfig();
        }

        ImGui.SameLine();
        ImGui.TextDisabled($"| {_engine.StatusText}");
    }

    private void DrawTimelineBody(CameraTrack track)
    {
        float childHeight = TotalGridHeight + 18f;
        int maxFrames = track.EffectiveTimelineLength;
        float canvasWidth = Math.Max(400f, (maxFrames + 1) * PixelsPerFrame + 24f);

        // 左侧固定轨道头
        ImGui.BeginGroup();
        ImGui.BeginChild("##TimelineHeaders", new Vector2(HeaderWidth, childHeight), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawTrackHeaders(track);
        ImGui.EndChild();
        ImGui.EndGroup();

        ImGui.SameLine(0f, 2f);

        // 右侧可横向滚动时间轴网格
        ImGui.BeginChild("##TimelineCanvas", new Vector2(0, childHeight), true, ImGuiWindowFlags.HorizontalScrollbar);
        DrawTimelineGrid(track, maxFrames, canvasWidth);
        ImGui.EndChild();
    }

    private void DrawTrackHeaders(CameraTrack track)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;

        // 刻度尺左上角
        draw.AddRectFilled(origin, origin + new Vector2(w, RulerHeight - 4f), ImGui.GetColorU32(new Vector4(0.18f, 0.19f, 0.21f, 1f)));
        float sec = _engine.CurrentFrame / Math.Max(1f, track.Fps);
        draw.AddText(origin + new Vector2(6f, 8f), ImGui.GetColorU32(new Vector4(0.92f, 0.92f, 0.94f, 1f)),
            $"帧 {_engine.CurrentFrame:0} ({sec:0.00}s)");

        // 镜头轨道头
        ImGui.SetCursorPosY(RulerHeight + 2f);
        bool camOn = track.CameraTrackEnabled;
        if (ImGui.Checkbox("##camEye", ref camOn))
        {
            track.CameraTrackEnabled = camOn;
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.45f, 0.80f, 1f, 1f), "镜头");
        ImGui.SameLine();
        ImGui.TextDisabled($"({track.Keyframes.Count})");

        // Brio 动作轨道头
        ImGui.SetCursorPosY(RulerHeight + CameraTrackHeight + 8f);
        bool brioOn = track.Brio.Enabled;
        if (ImGui.Checkbox("##brioEye", ref brioOn))
        {
            track.Brio.Enabled = brioOn;
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.80f, 0.62f, 1f, 1f), "Brio");
        ImGui.SameLine();
        ImGui.TextDisabled($"({track.BrioKeyframes.Count})");
        ImGui.SameLine();
        bool brioConn = _engine.Brio.IsAvailable;
        var dotPos = ImGui.GetCursorScreenPos() + new Vector2(4f, 8f);
        draw.AddCircleFilled(dotPos, 4.5f, ImGui.GetColorU32(brioConn
            ? new Vector4(0.25f, 0.92f, 0.42f, 1f)
            : new Vector4(0.55f, 0.55f, 0.55f, 1f)));
    }

    private void DrawTimelineGrid(CameraTrack track, int maxFrames, float canvasWidth)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        float ppf = PixelsPerFrame;
        float fps = Math.Max(1f, track.Fps);

        // 创建整块交互区域
        ImGui.InvisibleButton("##TimelineInteract", new Vector2(canvasWidth, TotalGridHeight));
        bool isHovered = ImGui.IsItemHovered();
        bool isActive = ImGui.IsItemActive();
        var mouse = ImGui.GetMousePos();

        // 配色（参考 CSP 深灰时间轴）
        uint colRulerBg = ImGui.GetColorU32(new Vector4(0.20f, 0.21f, 0.23f, 1f));
        uint colTrackBg1 = ImGui.GetColorU32(new Vector4(0.15f, 0.16f, 0.18f, 1f));
        uint colTrackBg2 = ImGui.GetColorU32(new Vector4(0.13f, 0.14f, 0.16f, 1f));
        uint colGridLine = ImGui.GetColorU32(new Vector4(0.26f, 0.27f, 0.30f, 0.8f));
        uint colGridMajor = ImGui.GetColorU32(new Vector4(0.40f, 0.42f, 0.46f, 1f));
        uint colTextDim = ImGui.GetColorU32(new Vector4(0.75f, 0.77f, 0.80f, 1f));
        uint colTextBright = ImGui.GetColorU32(new Vector4(0.95f, 0.95f, 0.97f, 1f));
        uint colBlueBound = ImGui.GetColorU32(new Vector4(0.18f, 0.56f, 0.88f, 1f));
        uint colRedBand = ImGui.GetColorU32(new Vector4(0.78f, 0.22f, 0.24f, 0.36f));
        uint colRedSolid = ImGui.GetColorU32(new Vector4(0.86f, 0.22f, 0.24f, 1f));

        float yRulerEnd = origin.Y + RulerHeight;
        float yCamEnd = yRulerEnd + CameraTrackHeight;
        float yBrioEnd = yCamEnd + BrioTrackHeight;

        // 背景带
        draw.AddRectFilled(origin, new Vector2(origin.X + canvasWidth, yRulerEnd), colRulerBg);
        draw.AddRectFilled(new Vector2(origin.X, yRulerEnd), new Vector2(origin.X + canvasWidth, yCamEnd), colTrackBg1);
        draw.AddRectFilled(new Vector2(origin.X, yCamEnd), new Vector2(origin.X + canvasWidth, yBrioEnd), colTrackBg2);

        // 水平分隔线
        draw.AddLine(new Vector2(origin.X, yRulerEnd), new Vector2(origin.X + canvasWidth, yRulerEnd), colGridMajor);
        draw.AddLine(new Vector2(origin.X, yCamEnd), new Vector2(origin.X + canvasWidth, yCamEnd), colGridMajor);
        draw.AddLine(new Vector2(origin.X, yBrioEnd), new Vector2(origin.X + canvasWidth, yBrioEnd), colGridMajor);

        // 帧网格竖线 + 刻度文字
        int labelStep = ppf >= 24f ? 1 : ppf >= 15f ? 3 : ppf >= 11f ? 5 : 10;
        int intFps = Math.Max(1, (int)MathF.Round(fps));

        for (int f = 0; f <= maxFrames; f++)
        {
            float x = origin.X + f * ppf;
            bool isSec = f % intFps == 0;
            bool isMajor = isSec || (f % 5 == 0);

            draw.AddLine(
                new Vector2(x, isSec ? origin.Y : yRulerEnd),
                new Vector2(x, yBrioEnd),
                isSec ? colGridMajor : colGridLine,
                isSec ? 1.5f : 1f);

            if (isSec)
            {
                draw.AddText(new Vector2(x + 3f, origin.Y + 2f), colTextBright, $"{f / intFps}s");
            }
            if (f % labelStep == 0 || isSec)
            {
                draw.AddText(new Vector2(x + 2f, origin.Y + 18f), colTextDim, f.ToString());
            }
            _ = isMajor;
        }

        // 蓝色起止竖线（Frame 0 与 TotalFrames）
        float xStart = origin.X;
        draw.AddRectFilled(new Vector2(xStart - 1f, origin.Y), new Vector2(xStart + 3f, yBrioEnd), colBlueBound);
        int endFrame = track.TotalFrames;
        if (endFrame > 0)
        {
            float xEnd = origin.X + (endFrame + 1) * ppf;
            draw.AddRectFilled(new Vector2(xEnd - 2f, origin.Y), new Vector2(xEnd + 2f, yBrioEnd), colBlueBound);
        }

        // 轨道 1：镜头区间条 + 菱形关键帧
        if (track.Keyframes.Count >= 2)
        {
            int minF = track.Keyframes[0].Frame;
            int maxF = track.Keyframes[^1].Frame;
            float x1 = origin.X + minF * ppf + ppf * 0.5f;
            float x2 = origin.X + maxF * ppf + ppf * 0.5f;
            uint spanCol = ImGui.GetColorU32(track.CameraTrackEnabled
                ? new Vector4(0.20f, 0.55f, 0.85f, 0.28f)
                : new Vector4(0.45f, 0.45f, 0.45f, 0.18f));
            draw.AddRectFilled(new Vector2(x1, yRulerEnd + 7f), new Vector2(x2, yCamEnd - 7f), spanCol, 3f);
        }

        for (int i = 0; i < track.Keyframes.Count; i++)
        {
            var kf = track.Keyframes[i];
            float cx = origin.X + kf.Frame * ppf + ppf * 0.5f;
            float cy = yRulerEnd + CameraTrackHeight * 0.5f;
            float r = Math.Clamp(ppf * 0.36f, 5.5f, 9f);
            bool sel = i == SelectedCameraIndex;

            uint fillCol = ImGui.GetColorU32(sel
                ? new Vector4(1f, 0.86f, 0.25f, 1f)
                : track.CameraTrackEnabled
                    ? new Vector4(0.35f, 0.82f, 1f, 1f)
                    : new Vector4(0.55f, 0.55f, 0.58f, 1f));
            uint borderCol = ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.10f, 1f));

            draw.AddQuadFilled(
                new Vector2(cx, cy - r),
                new Vector2(cx + r, cy),
                new Vector2(cx, cy + r),
                new Vector2(cx - r, cy),
                fillCol);
            draw.AddQuad(
                new Vector2(cx, cy - r),
                new Vector2(cx + r, cy),
                new Vector2(cx, cy + r),
                new Vector2(cx - r, cy),
                borderCol, 1.5f);
        }

        // 轨道 2：Brio 动作赛璐珞格（仿 CSP 动画格）
        for (int i = 0; i < track.BrioKeyframes.Count; i++)
        {
            var bk = track.BrioKeyframes[i];
            int nextF = i + 1 < track.BrioKeyframes.Count
                ? track.BrioKeyframes[i + 1].Frame
                : Math.Max(bk.Frame + 1, endFrame + 1);
            if (nextF <= bk.Frame) nextF = bk.Frame + 1;

            float x1 = origin.X + bk.Frame * ppf + 1f;
            float x2 = origin.X + nextF * ppf - 1f;
            float y1 = yCamEnd + 5f;
            float y2 = yBrioEnd - 5f;
            bool sel = i == SelectedBrioIndex;

            uint celBg = ImGui.GetColorU32(sel
                ? new Vector4(0.95f, 0.88f, 1.0f, 0.96f)
                : track.Brio.Enabled
                    ? new Vector4(0.86f, 0.84f, 0.92f, 0.90f)
                    : new Vector4(0.45f, 0.45f, 0.48f, 0.55f));
            uint celBorder = ImGui.GetColorU32(sel
                ? new Vector4(0.68f, 0.34f, 0.95f, 1f)
                : new Vector4(0.18f, 0.14f, 0.24f, 1f));
            uint celText = ImGui.GetColorU32(new Vector4(0.10f, 0.10f, 0.14f, 1f));

            draw.AddRectFilled(new Vector2(x1, y1), new Vector2(x2, y2), celBg, 2f);
            draw.AddRect(new Vector2(x1, y1), new Vector2(x2, y2), celBorder, 2f, ImDrawFlags.None, sel ? 2f : 1f);

            // 左侧小色条标识帧头
            draw.AddRectFilled(new Vector2(x1, y1), new Vector2(Math.Min(x2, x1 + 4f), y2),
                ImGui.GetColorU32(new Vector4(0.56f, 0.30f, 0.84f, 1f)));

            string label = string.IsNullOrWhiteSpace(bk.Note) ? $"{i + 1}" : bk.Note;
            float cellW = x2 - x1;
            if (cellW >= 14f)
            {
                draw.PushClipRect(new Vector2(x1 + 4f, y1), new Vector2(x2 - 2f, y2), true);
                draw.AddText(new Vector2(x1 + 6f, y1 + 10f), celText, label);
                draw.PopClipRect();
            }
        }

        // 红色当前帧游标列（贯穿刻度尺与所有轨道）
        float curX = origin.X + MathF.Round(_engine.CurrentFrame) * ppf;
        draw.AddRectFilled(new Vector2(curX, origin.Y), new Vector2(curX + ppf, yBrioEnd), colRedBand);
        draw.AddRectFilled(new Vector2(curX, origin.Y), new Vector2(curX + Math.Max(ppf, 22f), origin.Y + 17f), colRedSolid, 2f);
        draw.AddText(new Vector2(curX + 3f, origin.Y + 1f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)),
            $"{(int)MathF.Round(_engine.CurrentFrame)}");

        // 鼠标交互：点击/拖动关键帧或拖动红线游标
        int hoverFrame = Math.Clamp((int)MathF.Floor((mouse.X - origin.X) / ppf), 0, maxFrames);

        if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (mouse.Y >= yRulerEnd && mouse.Y < yCamEnd)
            {
                int hitCam = FindCameraKeyframeAt(track, origin.X, ppf, mouse.X);
                if (hitCam >= 0)
                {
                    SelectedCameraIndex = hitCam;
                    _draggingCameraIdx = hitCam;
                    _engine.SeekFrame(track.Keyframes[hitCam].Frame, lockPreview: true);
                }
                else
                {
                    _isScrubbing = true;
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
                }
            }
            else if (mouse.Y >= yCamEnd && mouse.Y < yBrioEnd)
            {
                int hitBrio = FindBrioKeyframeHeadAt(track, origin.X, ppf, mouse.X);
                if (hitBrio >= 0)
                {
                    SelectedBrioIndex = hitBrio;
                    _draggingBrioIdx = hitBrio;
                    _engine.SeekFrame(track.BrioKeyframes[hitBrio].Frame, lockPreview: true);
                }
                else
                {
                    _isScrubbing = true;
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
                }
            }
            else
            {
                _isScrubbing = true;
                _engine.SeekFrame(hoverFrame, lockPreview: true);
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
            else if (_draggingBrioIdx >= 0 && _draggingBrioIdx < track.BrioKeyframes.Count)
            {
                if (track.BrioKeyframes[_draggingBrioIdx].Frame != hoverFrame)
                {
                    track.BrioKeyframes[_draggingBrioIdx].Frame = hoverFrame;
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
                }
            }
            else if (_isScrubbing)
            {
                if ((int)MathF.Round(_engine.CurrentFrame) != hoverFrame)
                    _engine.SeekFrame(hoverFrame, lockPreview: true);
            }
        }

        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            if (_draggingCameraIdx >= 0 || _draggingBrioIdx >= 0)
            {
                var selCam = (_draggingCameraIdx >= 0 && _draggingCameraIdx < track.Keyframes.Count) ? track.Keyframes[_draggingCameraIdx] : null;
                var selBrio = (_draggingBrioIdx >= 0 && _draggingBrioIdx < track.BrioKeyframes.Count) ? track.BrioKeyframes[_draggingBrioIdx] : null;
                track.SortKeyframes();
                if (selCam != null) SelectedCameraIndex = track.Keyframes.IndexOf(selCam);
                if (selBrio != null) SelectedBrioIndex = track.BrioKeyframes.IndexOf(selBrio);
                _engine.Brio.ResetAppliedState();
                _plugin.SaveConfig();
            }

            _isScrubbing = false;
            _draggingCameraIdx = -1;
            _draggingBrioIdx = -1;
        }

        // 右键菜单：在此帧打帧 / 删除
        if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _contextMenuFrame = hoverFrame;
            _engine.SeekFrame(hoverFrame, lockPreview: false);
            ImGui.OpenPopup("##TimelineCtxMenu");
        }

        if (ImGui.BeginPopup("##TimelineCtxMenu"))
        {
            ImGui.TextDisabled($"第 {_contextMenuFrame} 帧");
            ImGui.Separator();

            if (ImGui.MenuItem("在此帧打镜头关键帧", _clientState.IsGPosing))
                AddOrOverwriteCameraKeyframe(track, _contextMenuFrame);

            if (ImGui.MenuItem("在此帧记录 Brio 姿势", _clientState.IsGPosing && _engine.Brio.IsAvailable))
                AddOrOverwriteBrioKeyframe(track, _contextMenuFrame);

            ImGui.Separator();

            int camAt = track.Keyframes.FindIndex(k => k.Frame == _contextMenuFrame);
            if (ImGui.MenuItem("删除此帧镜头关键帧", camAt >= 0))
            {
                track.Keyframes.RemoveAt(camAt);
                SelectedCameraIndex = -1;
                _plugin.SaveConfig();
            }

            int brioAt = track.BrioKeyframes.FindIndex(k => k.Frame == _contextMenuFrame);
            if (ImGui.MenuItem("删除此帧 Brio 姿势", brioAt >= 0))
            {
                track.BrioKeyframes.RemoveAt(brioAt);
                SelectedBrioIndex = -1;
                _engine.Brio.ResetAppliedState();
                _plugin.SaveConfig();
            }

            ImGui.EndPopup();
        }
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

    private int FindBrioKeyframeHeadAt(CameraTrack track, float originX, float ppf, float mouseX)
    {
        float threshold = Math.Max(10f, ppf * 0.65f);
        for (int i = 0; i < track.BrioKeyframes.Count; i++)
        {
            float x1 = originX + track.BrioKeyframes[i].Frame * ppf;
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
        SelectedCameraIndex = track.Keyframes.IndexOf(kf);
        _plugin.SaveConfig();
    }

    private void AddOrOverwriteBrioKeyframe(CameraTrack track, int frame)
    {
        var bk = _engine.CaptureBrioKeyframe(frame, $"{track.BrioKeyframes.Count + 1}");
        if (bk == null)
            return;

        int exist = track.BrioKeyframes.FindIndex(k => k.Frame == frame);
        if (exist >= 0)
        {
            bk.Note = track.BrioKeyframes[exist].Note;
            bk.Easing = track.BrioKeyframes[exist].Easing;
            track.BrioKeyframes[exist] = bk;
        }
        else
        {
            track.BrioKeyframes.Add(bk);
        }

        track.SortKeyframes();
        SelectedBrioIndex = track.BrioKeyframes.IndexOf(bk);
        _engine.Brio.ResetAppliedState();
        _plugin.SaveConfig();
    }

    private void DeleteAtFrame(CameraTrack track, int frame)
    {
        bool changed = false;
        int camAt = track.Keyframes.FindIndex(k => k.Frame == frame);
        if (camAt >= 0)
        {
            track.Keyframes.RemoveAt(camAt);
            SelectedCameraIndex = -1;
            changed = true;
        }

        int brioAt = track.BrioKeyframes.FindIndex(k => k.Frame == frame);
        if (brioAt >= 0)
        {
            track.BrioKeyframes.RemoveAt(brioAt);
            SelectedBrioIndex = -1;
            _engine.Brio.ResetAppliedState();
            changed = true;
        }

        if (changed)
            _plugin.SaveConfig();
    }
}
