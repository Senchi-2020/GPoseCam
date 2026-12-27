using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace GPoseCam;

public sealed class MainWindow : Window
{
    private readonly Plugin _plugin;
    private readonly Configuration _config;
    private readonly CameraEngine _engine;
    private readonly PresetStorage _storage;
    private readonly IClientState _clientState;
    private readonly TimelineWidget _timeline;

    private int _stepFramesForAdd = 12;
    private int _brioStepFramesForAdd = 12;
    private int _templateFrames = 60;
    private string _presetNameInput = "我的运镜1";
    private string _presetFeedback = string.Empty;
    private List<string> _cachedPresets = new();

    private static readonly string[] EasingNames = ["线性 Linear", "缓入缓出 Smooth", "缓入加速", "缓出减速", "强缓入缓出 Cubic"];
    private static readonly string[] TrackingSourceNames = ["GPose 选中目标", "玩家自己", "固定坐标点"];

    public MainWindow(
        Plugin plugin,
        Configuration config,
        CameraEngine engine,
        PresetStorage storage,
        IClientState clientState)
        : base("GPoseCam 运镜时间轴##GPoseCamMainWindow", ImGuiWindowFlags.None)
    {
        _plugin = plugin;
        _config = config;
        _engine = engine;
        _storage = storage;
        _clientState = clientState;
        _timeline = new TimelineWidget(plugin, engine, clientState);

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(820, 620),
            MaximumSize = new Vector2(1600, 1080),
        };

        RefreshPresets();
    }

    public void RefreshPresets()
    {
        _cachedPresets = _storage.ListPresetNames();
    }

    public override void PreDraw()
    {
        UiTheme.PushWindowTheme();
    }

    public override void PostDraw()
    {
        UiTheme.PopWindowTheme();
    }

    public override void Draw()
    {
        var track = _config.CurrentTrack;

        if (!_clientState.IsGPosing)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.26f, 0.20f, 0.10f, 0.65f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.76f, 0.56f, 0.18f, 0.85f));
            ImGui.BeginChild("##NotGposeBanner", new Vector2(0, 30f), true, ImGuiWindowFlags.NoScrollbar);
            ImGui.TextColored(new Vector4(1f, 0.84f, 0.42f, 1f), "提示：当前未在 GPose（集体动作）中，请输入 /gpose 进入拍照模式后再记录和播放运镜。");
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
            ImGui.Spacing();
        }

        // CSP 风格可视化多轨时间轴 + 选中帧快捷参数条
        _timeline.Draw(track);
        ImGui.Spacing();

        if (ImGui.BeginTabBar("##GPoseCamTabs"))
        {
            if (ImGui.BeginTabItem("关键帧 & 模板"))
            {
                DrawKeyframesTab(track);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("角色动作轨道"))
            {
                DrawActorTrackTab(track);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("特效（跟踪 / 摇晃 / 变焦）"))
            {
                DrawEffectsTab(track);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("拍片设置"))
            {
                DrawSettingsTab(track);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("方案管理 & 分享"))
            {
                DrawPresetsTab(track);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }
    }

    private void DrawKeyframesTab(CameraTrack track)
    {
        ImGui.Spacing();

        // 卡片 1：镜头关键帧列表
        ImGui.BeginChild("##CamListCard", new Vector2(0, 210f), true);
        UiTheme.DrawSectionHeader("镜头关键帧列表", UiTheme.AccentCyan);
        ImGui.Spacing();

        ImGui.BeginDisabled(!_clientState.IsGPosing);
        if (UiTheme.PillToggleButton("+ 在末尾添加关键帧", true, UiTheme.AccentCyan, 26f))
        {
            int nextFrame = track.Keyframes.Count == 0 ? 0 : track.CameraTotalFrames + Math.Max(1, _stepFramesForAdd);
            var kf = _engine.CaptureCurrentCamera(nextFrame, $"关键帧 {track.Keyframes.Count + 1}");
            if (kf != null)
            {
                track.Keyframes.Add(kf);
                track.SortKeyframes();
                _timeline.SelectCamera(track.Keyframes.IndexOf(kf));
                _engine.IsPreviewLocked = false;
                _plugin.SaveConfig();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("+ 记录到当前时间轴帧", new Vector2(0, 26f)))
        {
            int targetFrame = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
            var kf = _engine.CaptureCurrentCamera(targetFrame, $"第{targetFrame}帧");
            if (kf != null)
            {
                int existIdx = track.Keyframes.FindIndex(k => k.Frame == targetFrame);
                if (existIdx >= 0) track.Keyframes[existIdx] = kf;
                else track.Keyframes.Add(kf);
                track.SortKeyframes();
                _timeline.SelectCamera(track.Keyframes.IndexOf(kf));
                _engine.IsPreviewLocked = false;
                _plugin.SaveConfig();
            }
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.SetNextItemWidth(92f);
        if (ImGui.InputInt("默认间隔帧", ref _stepFramesForAdd, 6, 12))
            _stepFramesForAdd = Math.Clamp(_stepFramesForAdd, 1, 3600);

        ImGui.SameLine();
        if (ImGui.Button("清空镜头帧", new Vector2(0, 26f)))
        {
            _engine.Stop();
            track.Keyframes.Clear();
            _timeline.ClearSelectionIfTrack(SelectedTrackKind.Camera);
            _plugin.SaveConfig();
        }

        ImGui.Spacing();

        if (track.Keyframes.Count == 0)
        {
            ImGui.TextColored(UiTheme.TextMuted, "还没有镜头关键帧。在 GPose 中摆好起始镜头后，点击「+ 在末尾添加关键帧」或右键点击时间轴打帧。");
        }
        else if (ImGui.BeginTable("##KeyframesTable", 6,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY,
            new Vector2(0, 0)))
        {
            ImGui.TableSetupColumn("帧号", ImGuiTableColumnFlags.WidthFixed, 68);
            ImGui.TableSetupColumn("FOV(°)", ImGuiTableColumnFlags.WidthFixed, 68);
            ImGui.TableSetupColumn("倾斜(°)", ImGuiTableColumnFlags.WidthFixed, 68);
            ImGui.TableSetupColumn("到下帧缓动", ImGuiTableColumnFlags.WidthFixed, 128);
            ImGui.TableSetupColumn("备注", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 128);
            ImGui.TableHeadersRow();

            int removeIdx = -1;
            bool needSort = false;

            for (int i = 0; i < track.Keyframes.Count; i++)
            {
                var kf = track.Keyframes[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();
                if (i == _timeline.SelectedCameraIndex && _timeline.ActiveSelection == SelectedTrackKind.Camera)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(new Vector4(0.18f, 0.44f, 0.68f, 0.32f)));

                ImGui.TableSetColumnIndex(0);
                int f = kf.Frame;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt("##frame", ref f, 0, 0))
                {
                    kf.Frame = Math.Max(0, f);
                    needSort = true;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(1);
                float fovDeg = kf.FoVRadians * (180f / MathF.PI);
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat("##fov", ref fovDeg, 0.3f, 5f, 130f, "%.1f"))
                {
                    kf.FoVRadians = fovDeg * (MathF.PI / 180f);
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(2);
                float roll = kf.RollDegrees;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat("##roll", ref roll, 0.5f, -180f, 180f, "%.1f"))
                {
                    kf.RollDegrees = roll;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(3);
                int ease = (int)kf.Easing;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##ease", ref ease, EasingNames, EasingNames.Length))
                {
                    kf.Easing = (EasingType)ease;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(4);
                string note = kf.Note;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##note", ref note, 32))
                {
                    kf.Note = note;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(5);
                if (ImGui.SmallButton("看"))
                {
                    _timeline.SelectCamera(i);
                    _engine.SeekFrame(kf.Frame, lockPreview: true);
                }
                ImGui.SameLine(0f, 4f);
                ImGui.BeginDisabled(!_clientState.IsGPosing);
                if (ImGui.SmallButton("覆盖"))
                {
                    var captured = _engine.CaptureCurrentCamera(kf.Frame, kf.Note);
                    if (captured != null)
                    {
                        captured.Easing = kf.Easing;
                        track.Keyframes[i] = captured;
                        _plugin.SaveConfig();
                    }
                }
                ImGui.EndDisabled();
                ImGui.SameLine(0f, 4f);
                if (ImGui.SmallButton("删"))
                    removeIdx = i;

                ImGui.PopID();
            }

            if (removeIdx >= 0)
            {
                track.Keyframes.RemoveAt(removeIdx);
                _timeline.ClearSelectionIfTrack(SelectedTrackKind.Camera);
                _plugin.SaveConfig();
            }
            if (needSort)
                track.SortKeyframes();

            ImGui.EndTable();
        }
        ImGui.EndChild();

        ImGui.Spacing();

        // 卡片 2：一键运镜模板
        ImGui.BeginChild("##TemplateCard", new Vector2(0, 88f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("一键运镜模板（以当前镜头为起点自动生成关键帧）", UiTheme.AccentCyan);
        ImGui.SameLine();
        ImGui.TextDisabled("  总帧数:");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(78f);
        if (ImGui.InputInt("##tplFrames", ref _templateFrames, 12, 24))
            _templateFrames = Math.Clamp(_templateFrames, 6, 3600);

        ImGui.Spacing();
        ImGui.BeginDisabled(!_clientState.IsGPosing);
        if (ImGui.Button("180° 环绕", new Vector2(0, 26f)))
        {
            _engine.GenerateOrbitTemplate(180f, _templateFrames, 5);
            _timeline.SelectCamera(0);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("360° 环绕", new Vector2(0, 26f)))
        {
            _engine.GenerateOrbitTemplate(360f, _templateFrames, 9);
            _timeline.SelectCamera(0);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("希区柯克变焦 (Dolly Zoom)", new Vector2(0, 26f)))
        {
            _engine.GenerateDollyZoomTemplate(_templateFrames, 0.45f);
            _timeline.SelectCamera(0);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("缓慢推近", new Vector2(0, 26f)))
        {
            _engine.GeneratePushInTemplate(_templateFrames, 0.45f);
            _timeline.SelectCamera(0);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("缓慢拉远", new Vector2(0, 26f)))
        {
            _engine.GeneratePushInTemplate(_templateFrames, -0.7f);
            _timeline.SelectCamera(0);
            _plugin.SaveConfig();
        }
        ImGui.EndDisabled();
        ImGui.EndChild();
    }

    private void DrawActorTrackTab(CameraTrack track)
    {
        ImGui.Spacing();

        bool avail = _engine.Brio.IsAvailable;
        var actor = _engine.GetActiveActor();
        var bs = track.Brio;

        // 卡片 1：状态与联动开关
        ImGui.BeginChild("##BrioStatusCard", new Vector2(0, 102f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("角色动作轨道（支持静态 Brio 姿势 + 动态动画/倍速）", UiTheme.AccentPurple);
        ImGui.SameLine();
        ImGui.TextColored(
            avail ? new Vector4(0.38f, 0.92f, 0.50f, 1f) : new Vector4(1f, 0.72f, 0.30f, 1f),
            $"  · {_engine.Brio.StatusText}");
        ImGui.SameLine();
        ImGui.TextDisabled($"| 目标：{(actor != null ? actor.Name.ToString() : "无")}");

        ImGui.Spacing();
        bool en = bs.Enabled;
        if (UiTheme.ToggleSwitch("##brEn", ref en, "启用动作轨道"))
        {
            bs.Enabled = en;
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }
        ImGui.SameLine(0f, 16f);
        bool ap = bs.ApplyPose;
        if (UiTheme.ToggleSwitch("##brPose", ref ap, "按帧切换姿势/动作"))
        {
            bs.ApplyPose = ap;
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }
        ImGui.SameLine(0f, 16f);
        bool it = bs.InterpolateTransform;
        if (UiTheme.ToggleSwitch("##brTf", ref it, "平滑插值位移/旋转/缩放"))
        {
            bs.InterpolateTransform = it;
            _plugin.SaveConfig();
        }
        ImGui.SameLine(0f, 16f);
        bool af = bs.AutoFreezeOnPlay;
        if (UiTheme.ToggleSwitch("##brFrz", ref af, "播放时自动冻结角色"))
        {
            bs.AutoFreezeOnPlay = af;
            _plugin.SaveConfig();
        }

        ImGui.Spacing();
        ImGui.TextColored(UiTheme.TextMuted, "说明：[静] 记录 Brio 骨骼定格姿势；[动] 直接读取角色当前播放的技能/表情/Brio 动态动画 ID 与倍速（设为 0x 可中途子弹时间定格）。");
        ImGui.EndChild();

        ImGui.Spacing();

        // 卡片 2：动作帧列表
        ImGui.BeginChild("##BrioListCard", new Vector2(0, 198f), true);
        ImGui.BeginDisabled(!_clientState.IsGPosing || actor == null);
        ImGui.BeginDisabled(!avail);
        if (UiTheme.PillToggleButton("+ 末尾静态姿势(Brio)", avail, UiTheme.AccentPurple, 26f))
        {
            int nextFrame = track.BrioKeyframes.Count == 0 ? 0 : track.BrioTotalFrames + Math.Max(1, _brioStepFramesForAdd);
            var bk = _engine.CaptureBrioKeyframe(nextFrame, $"{track.BrioKeyframes.Count + 1}");
            if (bk != null)
            {
                track.BrioKeyframes.Add(bk);
                track.SortKeyframes();
                _timeline.SelectBrio(track.BrioKeyframes.IndexOf(bk));
                _plugin.SaveConfig();
            }
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (UiTheme.PillToggleButton("+ 末尾动态动作", true, UiTheme.AccentAmber, 26f))
        {
            int nextFrame = track.BrioKeyframes.Count == 0 ? 0 : track.BrioTotalFrames + Math.Max(1, _brioStepFramesForAdd);
            var bk = _engine.CaptureDynamicAnimationKeyframe(nextFrame);
            if (bk != null)
            {
                track.BrioKeyframes.Add(bk);
                track.SortKeyframes();
                _timeline.SelectBrio(track.BrioKeyframes.IndexOf(bk));
                _plugin.SaveConfig();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("冻结", new Vector2(0, 26f)))
            _engine.Brio.FreezeActor(actor);
        ImGui.SameLine();
        if (ImGui.Button("解冻", new Vector2(0, 26f)))
            _engine.Brio.UnFreezeActor(actor);
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.SetNextItemWidth(74f);
        if (ImGui.InputInt("间隔帧##brioStep", ref _brioStepFramesForAdd, 6, 12))
            _brioStepFramesForAdd = Math.Clamp(_brioStepFramesForAdd, 1, 3600);

        ImGui.SameLine();
        if (ImGui.Button("清空动作轨", new Vector2(0, 26f)))
        {
            track.BrioKeyframes.Clear();
            _timeline.ClearSelectionIfTrack(SelectedTrackKind.Brio);
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }

        ImGui.Spacing();

        if (track.BrioKeyframes.Count == 0)
        {
            ImGui.TextColored(UiTheme.TextMuted, "还没有角色动作关键帧。在 GPose/Brio 中摆好静态姿势或播放动态动画后，点击上方按钮或右键时间轴记录。");
        }
        else if (ImGui.BeginTable("##BrioKeyframesTable", 7,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY,
            new Vector2(0, 0)))
        {
            ImGui.TableSetupColumn("帧号", ImGuiTableColumnFlags.WidthFixed, 58);
            ImGui.TableSetupColumn("类型", ImGuiTableColumnFlags.WidthFixed, 44);
            ImGui.TableSetupColumn("动作 ID / 倍速", ImGuiTableColumnFlags.WidthFixed, 128);
            ImGui.TableSetupColumn("位移", ImGuiTableColumnFlags.WidthFixed, 40);
            ImGui.TableSetupColumn("位移缓动", ImGuiTableColumnFlags.WidthFixed, 118);
            ImGui.TableSetupColumn("名称 / 备注", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 118);
            ImGui.TableHeadersRow();

            int removeIdx = -1;
            bool needSort = false;

            for (int i = 0; i < track.BrioKeyframes.Count; i++)
            {
                var bk = track.BrioKeyframes[i];
                bool isDyn = bk.Kind == ActorFrameKind.DynamicAnimation;
                ImGui.PushID(i + 10000);
                ImGui.TableNextRow();
                if (i == _timeline.SelectedBrioIndex && _timeline.ActiveSelection == SelectedTrackKind.Brio)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(isDyn
                        ? new Vector4(0.55f, 0.38f, 0.14f, 0.32f)
                        : new Vector4(0.54f, 0.34f, 0.76f, 0.32f)));

                ImGui.TableSetColumnIndex(0);
                int f = bk.Frame;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt("##bframe", ref f, 0, 0))
                {
                    bk.Frame = Math.Max(0, f);
                    needSort = true;
                    _engine.Brio.ResetAppliedState();
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(1);
                ImGui.TextColored(isDyn ? UiTheme.AccentAmber : UiTheme.AccentPurpleSoft, isDyn ? "动态" : "静态");

                ImGui.TableSetColumnIndex(2);
                if (isDyn)
                {
                    int aid = bk.AnimationId;
                    ImGui.SetNextItemWidth(54f);
                    if (ImGui.InputInt("##baid", ref aid, 0, 0))
                    {
                        bk.AnimationId = (ushort)Math.Clamp(aid, 0, 65535);
                        bk.AnimationName = _engine.Brio.ResolveAnimationName(bk.AnimationId);
                        _engine.Brio.ResetAppliedState();
                        _plugin.SaveConfig();
                    }
                    ImGui.SameLine(0f, 4f);
                    float spd = bk.AnimationSpeed;
                    ImGui.SetNextItemWidth(64f);
                    if (ImGui.DragFloat("##bspd", ref spd, 0.05f, 0f, 3f, "%.2fx"))
                    {
                        bk.AnimationSpeed = Math.Clamp(spd, 0f, 5f);
                        _engine.Brio.ResetAppliedState();
                        _plugin.SaveConfig();
                    }
                }
                else
                {
                    ImGui.TextDisabled("Brio Pose");
                }

                ImGui.TableSetColumnIndex(3);
                ImGui.TextUnformatted(bk.HasTransform ? "是" : "否");

                ImGui.TableSetColumnIndex(4);
                int ease = (int)bk.Easing;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##bease", ref ease, EasingNames, EasingNames.Length))
                {
                    bk.Easing = (EasingType)ease;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(5);
                string note = bk.Note;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##bnote", ref note, 32))
                {
                    bk.Note = note;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(6);
                if (ImGui.SmallButton("看"))
                {
                    _timeline.SelectBrio(i);
                    _engine.SeekFrame(bk.Frame, lockPreview: true, forceReapplyBrio: true);
                }
                ImGui.SameLine(0f, 4f);
                ImGui.BeginDisabled(!_clientState.IsGPosing || actor == null || (!isDyn && !avail));
                if (ImGui.SmallButton("覆盖"))
                {
                    var captured = isDyn
                        ? _engine.CaptureDynamicAnimationKeyframe(bk.Frame, bk.Note)
                        : _engine.CaptureBrioKeyframe(bk.Frame, bk.Note);
                    if (captured != null)
                    {
                        captured.Easing = bk.Easing;
                        track.BrioKeyframes[i] = captured;
                        _engine.Brio.ResetAppliedState();
                        _plugin.SaveConfig();
                    }
                }
                ImGui.EndDisabled();
                ImGui.SameLine(0f, 4f);
                if (ImGui.SmallButton("删"))
                    removeIdx = i;

                ImGui.PopID();
            }

            if (removeIdx >= 0)
            {
                track.BrioKeyframes.RemoveAt(removeIdx);
                _timeline.ClearSelectionIfTrack(SelectedTrackKind.Brio);
                _engine.Brio.ResetAppliedState();
                _plugin.SaveConfig();
            }
            if (needSort)
                track.SortKeyframes();

            ImGui.EndTable();
        }
        ImGui.EndChild();
    }

    private void DrawEffectsTab(CameraTrack track)
    {
        ImGui.Spacing();

        bool liveOnly = _engine.LiveEffectsOnly;
        if (UiTheme.ToggleSwitch("##liveFx", ref liveOnly, "实时特效预览（不播放时间轴时，也直接对当前 GPose 镜头应用下方特效）"))
            _engine.LiveEffectsOnly = liveOnly;

        ImGui.Spacing();

        // 卡片 1：跟踪镜头
        var tr = track.Tracking;
        ImGui.BeginChild("##FxTrackCard", new Vector2(0, tr.Enabled ? 128f : 42f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("跟踪镜头（镜头移动时始终锁定目标）", UiTheme.AccentCyan);
        ImGui.SameLine();
        bool trEn = tr.Enabled;
        if (UiTheme.ToggleSwitch("##trEn", ref trEn)) { tr.Enabled = trEn; _plugin.SaveConfig(); }

        if (tr.Enabled)
        {
            ImGui.Spacing();
            int src = (int)tr.Source;
            ImGui.SetNextItemWidth(180f);
            if (ImGui.Combo("跟踪目标", ref src, TrackingSourceNames, TrackingSourceNames.Length))
            {
                tr.Source = (TrackingSource)src;
                _plugin.SaveConfig();
            }

            if (tr.Source == TrackingSource.FixedPoint)
            {
                ImGui.SameLine();
                ImGui.BeginDisabled(!_clientState.IsGPosing);
                if (ImGui.Button("设为当前视线点"))
                {
                    var cur = _engine.CaptureCurrentCamera(0);
                    if (cur != null)
                    {
                        tr.FixedTargetPoint = cur.LookAt;
                        tr.Offset = Vector3.Zero;
                        _plugin.SaveConfig();
                    }
                }
                ImGui.EndDisabled();
            }

            Vector3 off = tr.Offset;
            ImGui.SetNextItemWidth(260f);
            if (ImGui.DragFloat3("瞄准点偏移 (X/高度Y/Z)", ref off, 0.02f, -5f, 5f, "%.2f"))
            {
                tr.Offset = off;
                _plugin.SaveConfig();
            }

            float sm = tr.Smoothness;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("跟踪平滑阻尼（0=死盯）", ref sm, 0f, 0.5f, "%.2f"))
            {
                tr.Smoothness = sm;
                _plugin.SaveConfig();
            }
        }
        ImGui.EndChild();

        ImGui.Spacing();

        // 卡片 2：镜头摇晃
        var sh = track.Shake;
        ImGui.BeginChild("##FxShakeCard", new Vector2(0, sh.Enabled ? 128f : 42f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("镜头摇晃（手持呼吸感 / 电影震动）", UiTheme.AccentAmber);
        ImGui.SameLine();
        bool shEn = sh.Enabled;
        if (UiTheme.ToggleSwitch("##shEn", ref shEn)) { sh.Enabled = shEn; _plugin.SaveConfig(); }

        if (sh.Enabled)
        {
            ImGui.SameLine(0f, 16f);
            if (ImGui.SmallButton("手持呼吸感"))
            {
                sh.PositionAmplitude = 0.02f;
                sh.RotationAmplitudeDeg = 0.30f;
                sh.Frequency = 1.2f;
                _plugin.SaveConfig();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("轻度抖动"))
            {
                sh.PositionAmplitude = 0.05f;
                sh.RotationAmplitudeDeg = 0.8f;
                sh.Frequency = 3.5f;
                _plugin.SaveConfig();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("剧烈震动"))
            {
                sh.PositionAmplitude = 0.14f;
                sh.RotationAmplitudeDeg = 2.2f;
                sh.Frequency = 9.0f;
                _plugin.SaveConfig();
            }

            ImGui.Spacing();
            float pAmp = sh.PositionAmplitude;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("位移晃动幅度", ref pAmp, 0f, 0.35f, "%.3f"))
            {
                sh.PositionAmplitude = pAmp;
                _plugin.SaveConfig();
            }

            float rAmp = sh.RotationAmplitudeDeg;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("视角/倾斜晃动(°)", ref rAmp, 0f, 5f, "%.2f"))
            {
                sh.RotationAmplitudeDeg = rAmp;
                _plugin.SaveConfig();
            }

            float freq = sh.Frequency;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("晃动频率 (Hz)", ref freq, 0.2f, 15f, "%.2f"))
            {
                sh.Frequency = freq;
                _plugin.SaveConfig();
            }
        }
        ImGui.EndChild();

        ImGui.Spacing();

        // 卡片 3：变焦效果
        var zm = track.ZoomEffect;
        ImGui.BeginChild("##FxZoomCard", new Vector2(0, zm.PulseEnabled ? 96f : 42f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("变焦效果（叠加动态呼吸/节奏变焦）", UiTheme.AccentPurple);
        ImGui.SameLine();
        bool zmEn = zm.PulseEnabled;
        if (UiTheme.ToggleSwitch("##zmEn", ref zmEn)) { zm.PulseEnabled = zmEn; _plugin.SaveConfig(); }

        if (zm.PulseEnabled)
        {
            ImGui.Spacing();
            float zAmp = zm.PulseAmplitudeDeg;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("变焦幅度 (FOV°)", ref zAmp, 0.5f, 25f, "%.1f"))
            {
                zm.PulseAmplitudeDeg = zAmp;
                _plugin.SaveConfig();
            }
            ImGui.SameLine(0f, 20f);
            float zFreq = zm.PulseFrequency;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("变焦节奏 (Hz)", ref zFreq, 0.1f, 5f, "%.2f"))
            {
                zm.PulseFrequency = zFreq;
                _plugin.SaveConfig();
            }
        }
        ImGui.EndChild();
    }

    private void DrawSettingsTab(CameraTrack track)
    {
        ImGui.Spacing();

        // 卡片 1：录屏与自动弹窗设置
        ImGui.BeginChild("##SettingsCard", new Vector2(0, 198f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("自动弹窗、录屏与插值曲线设置", UiTheme.AccentCyan);
        ImGui.Spacing();

        bool autoOpen = _config.AutoOpenOnEnterGPose;
        if (UiTheme.ToggleSwitch("##autoOpenGp", ref autoOpen, "进入 GPose 时自动弹出插件窗口"))
        {
            _config.AutoOpenOnEnterGPose = autoOpen;
            _plugin.SaveConfig();
        }
        ImGui.SameLine(0f, 20f);
        bool autoClose = _config.AutoCloseOnExitGPose;
        if (UiTheme.ToggleSwitch("##autoCloseGp", ref autoClose, "退出 GPose 时自动关闭插件窗口"))
        {
            _config.AutoCloseOnExitGPose = autoClose;
            _plugin.SaveConfig();
        }

        float cd = track.CountdownSeconds;
        ImGui.SetNextItemWidth(180f);
        if (ImGui.SliderFloat("开拍倒计时（秒）", ref cd, 0f, 10f, "%.1f 秒"))
        {
            track.CountdownSeconds = cd;
            _plugin.SaveConfig();
        }

        bool hideUi = track.HideUiDuringPlayback;
        if (UiTheme.ToggleSwitch("##hideUi", ref hideUi, "点击「录屏开拍」时自动隐藏本插件窗口（方便 OBS 录屏）"))
        {
            track.HideUiDuringPlayback = hideUi;
            _plugin.SaveConfig();
        }

        bool loop = track.Loop;
        if (UiTheme.ToggleSwitch("##loopOpt", ref loop, "循环播放运镜"))
        {
            track.Loop = loop;
            _plugin.SaveConfig();
        }

        bool spline = track.UseCatmullRomPath;
        if (UiTheme.ToggleSwitch("##splineOpt", ref spline, "3 个及以上关键帧启用 Catmull-Rom 丝滑弧线（关闭则分段直线）"))
        {
            track.UseCatmullRomPath = spline;
            _plugin.SaveConfig();
        }
        ImGui.EndChild();

        ImGui.Spacing();

        // 卡片 2：指令速查
        ImGui.BeginChild("##CmdCard", new Vector2(0, 146f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("游戏内聊天指令速查", UiTheme.AccentGreen);
        ImGui.Spacing();
        ImGui.BulletText("/gcam 或 /gposecam  — 打开/关闭运镜悬浮窗");
        ImGui.BulletText("/gcam add  — 在末尾快速记录当前镜头为关键帧");
        ImGui.BulletText("/gcam addpose  — 在当前时间轴帧记录 Brio 静态姿势");
        ImGui.BulletText("/gcam addanim  — 在当前时间轴帧记录角色动态动作与倍速");
        ImGui.BulletText("/gcam play | pause | stop  — 播放 / 暂停 / 停止");
        ImGui.BulletText("/gcam frame <帧号>  — 跳转预览指定帧");
        ImGui.EndChild();
    }

    private void DrawPresetsTab(CameraTrack track)
    {
        ImGui.Spacing();

        // 卡片 1：保存与剪贴板分享
        ImGui.BeginChild("##PresetSaveCard", new Vector2(0, 118f), true, ImGuiWindowFlags.NoScrollbar);
        UiTheme.DrawSectionHeader("保存与剪贴板分享", UiTheme.AccentCyan);
        ImGui.Spacing();

        ImGui.SetNextItemWidth(220f);
        ImGui.InputText("方案名称", ref _presetNameInput, 64);
        ImGui.SameLine();
        if (UiTheme.PillToggleButton("保存为本地方案", true, UiTheme.AccentCyan, 26f))
        {
            try
            {
                _storage.SavePreset(_presetNameInput, track);
                RefreshPresets();
                _presetFeedback = $"已保存方案：{_presetNameInput}";
            }
            catch (Exception ex)
            {
                _presetFeedback = $"保存失败：{ex.Message}";
            }
        }

        ImGui.Spacing();
        if (ImGui.Button("复制 JSON 到剪贴板（发给朋友）", new Vector2(0, 26f)))
        {
            ImGui.SetClipboardText(PresetStorage.SerializeToJson(track));
            _presetFeedback = "已复制当前运镜方案 JSON（含镜头与角色动作）到剪贴板！";
        }
        ImGui.SameLine();
        if (ImGui.Button("从剪贴板导入 JSON 方案", new Vector2(0, 26f)))
        {
            try
            {
                var clip = ImGui.GetClipboardText();
                var loaded = PresetStorage.DeserializeFromJson(clip);
                if (loaded != null)
                {
                    _engine.Stop();
                    _config.CurrentTrack = loaded;
                    _presetNameInput = loaded.Name;
                    _timeline.ClearSelectionIfTrack(SelectedTrackKind.Camera);
                    _timeline.ClearSelectionIfTrack(SelectedTrackKind.Brio);
                    _plugin.SaveConfig();
                    _presetFeedback = $"已导入方案：{loaded.Name}（镜头 {loaded.Keyframes.Count} 帧，动作 {loaded.BrioKeyframes.Count} 帧）";
                }
                else
                {
                    _presetFeedback = "剪贴板内容不是有效的运镜 JSON";
                }
            }
            catch (Exception ex)
            {
                _presetFeedback = $"导入失败：{ex.Message}";
            }
        }

        if (!string.IsNullOrEmpty(_presetFeedback))
        {
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(0.45f, 0.95f, 0.55f, 1f), _presetFeedback);
        }
        ImGui.EndChild();

        ImGui.Spacing();

        // 卡片 2：本地方案列表
        ImGui.BeginChild("##PresetListCard", new Vector2(0, 178f), true);
        UiTheme.DrawSectionHeader($"本地已保存方案（{_storage.PresetsDirectory}）", UiTheme.AccentPurple);
        ImGui.Spacing();

        if (_cachedPresets.Count == 0)
        {
            ImGui.TextColored(UiTheme.TextMuted, "暂无本地保存的方案。");
        }
        else
        {
            foreach (var name in _cachedPresets.ToArray())
            {
                ImGui.PushID(name);
                if (UiTheme.PillToggleButton("加载", true, UiTheme.AccentCyan, 24f))
                {
                    var loaded = _storage.LoadPreset(name);
                    if (loaded != null)
                    {
                        _engine.Stop();
                        _config.CurrentTrack = loaded;
                        _presetNameInput = loaded.Name;
                        _timeline.ClearSelectionIfTrack(SelectedTrackKind.Camera);
                        _timeline.ClearSelectionIfTrack(SelectedTrackKind.Brio);
                        _plugin.SaveConfig();
                        _presetFeedback = $"已加载方案：{name}";
                    }
                }
                ImGui.SameLine();
                if (ImGui.Button("删除", new Vector2(0, 24f)))
                {
                    _storage.DeletePreset(name);
                    RefreshPresets();
                    _presetFeedback = $"已删除方案：{name}";
                }
                ImGui.SameLine();
                ImGui.TextUnformatted(name);
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
    }
}
