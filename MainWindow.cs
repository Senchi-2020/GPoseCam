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

    private int _stepFramesForAdd = 60;
    private int _brioStepFramesForAdd = 30;
    private int _templateFrames = 180;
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
            MinimumSize = new Vector2(720, 560),
            MaximumSize = new Vector2(1400, 1000),
        };

        RefreshPresets();
    }

    public void RefreshPresets()
    {
        _cachedPresets = _storage.ListPresetNames();
    }

    public override void Draw()
    {
        var track = _config.CurrentTrack;

        if (!_clientState.IsGPosing)
        {
            ImGui.TextColored(new Vector4(1f, 0.78f, 0.25f, 1f), "提示：当前未在 GPose（集体动作）中。请输入 /gpose 进入拍照模式后再记录和播放运镜。");
            ImGui.Separator();
        }

        // CSP 风格可视化多轨时间轴
        _timeline.Draw(track);
        ImGui.Separator();

        if (ImGui.BeginTabBar("##GPoseCamTabs"))
        {
            if (ImGui.BeginTabItem("关键帧 & 模板"))
            {
                DrawKeyframesTab(track);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Brio 动作轨道"))
            {
                DrawBrioTab(track);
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

        // 添加关键帧操作行
        ImGui.BeginDisabled(!_clientState.IsGPosing);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.20f, 0.48f, 0.78f, 1f));
        if (ImGui.Button("+ 在末尾添加关键帧", new Vector2(155, 28)))
        {
            int nextFrame = track.Keyframes.Count == 0 ? 0 : track.CameraTotalFrames + Math.Max(1, _stepFramesForAdd);
            var kf = _engine.CaptureCurrentCamera(nextFrame, $"关键帧 {track.Keyframes.Count + 1}");
            if (kf != null)
            {
                track.Keyframes.Add(kf);
                track.SortKeyframes();
                _timeline.SelectedCameraIndex = track.Keyframes.IndexOf(kf);
                _plugin.SaveConfig();
            }
        }
        ImGui.PopStyleColor();

        ImGui.SameLine();
        if (ImGui.Button("+ 记录到当前时间轴帧", new Vector2(155, 28)))
        {
            int targetFrame = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
            var kf = _engine.CaptureCurrentCamera(targetFrame, $"第{targetFrame}帧");
            if (kf != null)
            {
                int existIdx = track.Keyframes.FindIndex(k => k.Frame == targetFrame);
                if (existIdx >= 0) track.Keyframes[existIdx] = kf;
                else track.Keyframes.Add(kf);
                track.SortKeyframes();
                _timeline.SelectedCameraIndex = track.Keyframes.IndexOf(kf);
                _plugin.SaveConfig();
            }
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.SetNextItemWidth(95);
        if (ImGui.InputInt("默认间隔帧", ref _stepFramesForAdd, 10, 30))
            _stepFramesForAdd = Math.Clamp(_stepFramesForAdd, 1, 3600);

        ImGui.SameLine();
        if (ImGui.Button("清空镜头帧"))
        {
            _engine.Stop();
            track.Keyframes.Clear();
            _timeline.SelectedCameraIndex = -1;
            _plugin.SaveConfig();
        }

        ImGui.Spacing();

        // 关键帧表格
        if (track.Keyframes.Count == 0)
        {
            ImGui.TextDisabled("还没有镜头关键帧。在 GPose 中摆好起始镜头后，点击「+ 在末尾添加关键帧」或右键点击时间轴打帧。");
        }
        else if (ImGui.BeginTable("##KeyframesTable", 6,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY,
            new Vector2(0, 185)))
        {
            ImGui.TableSetupColumn("帧号", ImGuiTableColumnFlags.WidthFixed, 68);
            ImGui.TableSetupColumn("FOV(°)", ImGuiTableColumnFlags.WidthFixed, 65);
            ImGui.TableSetupColumn("倾斜(°)", ImGuiTableColumnFlags.WidthFixed, 65);
            ImGui.TableSetupColumn("到下帧缓动", ImGuiTableColumnFlags.WidthFixed, 125);
            ImGui.TableSetupColumn("备注", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 130);
            ImGui.TableHeadersRow();

            int removeIdx = -1;
            bool needSort = false;

            for (int i = 0; i < track.Keyframes.Count; i++)
            {
                var kf = track.Keyframes[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();
                if (i == _timeline.SelectedCameraIndex)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(new Vector4(0.24f, 0.42f, 0.62f, 0.35f)));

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
                    _timeline.SelectedCameraIndex = i;
                    _engine.SeekFrame(kf.Frame, lockPreview: true);
                }
                ImGui.SameLine();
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
                ImGui.SameLine();
                if (ImGui.SmallButton("删"))
                    removeIdx = i;

                ImGui.PopID();
            }

            if (removeIdx >= 0)
            {
                track.Keyframes.RemoveAt(removeIdx);
                _timeline.SelectedCameraIndex = -1;
                _plugin.SaveConfig();
            }
            if (needSort)
                track.SortKeyframes();

            ImGui.EndTable();
        }

        // 一键运镜模板
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(new Vector4(0.6f, 0.85f, 1f, 1f), "一键运镜模板（以当前镜头为起点自动生成关键帧）：");
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputInt("模板总帧数", ref _templateFrames, 30, 60))
            _templateFrames = Math.Clamp(_templateFrames, 15, 3600);

        ImGui.BeginDisabled(!_clientState.IsGPosing);
        if (ImGui.Button("180° 环绕"))
        {
            _engine.GenerateOrbitTemplate(180f, _templateFrames, 5);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("360° 环绕"))
        {
            _engine.GenerateOrbitTemplate(360f, _templateFrames, 9);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("希区柯克变焦 (Dolly Zoom)"))
        {
            _engine.GenerateDollyZoomTemplate(_templateFrames, 0.45f);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("缓慢推近"))
        {
            _engine.GeneratePushInTemplate(_templateFrames, 0.45f);
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        if (ImGui.Button("缓慢拉远"))
        {
            _engine.GeneratePushInTemplate(_templateFrames, -0.7f);
            _plugin.SaveConfig();
        }
        ImGui.EndDisabled();
    }

    private void DrawBrioTab(CameraTrack track)
    {
        ImGui.Spacing();

        bool avail = _engine.Brio.IsAvailable;
        var actor = _engine.GetActiveActor();
        ImGui.TextColored(
            avail ? new Vector4(0.4f, 0.95f, 0.52f, 1f) : new Vector4(1f, 0.72f, 0.30f, 1f),
            $"Brio 状态：{_engine.Brio.StatusText}");
        ImGui.SameLine();
        ImGui.TextDisabled($"| 当前目标角色：{(actor != null ? actor.Name.ToString() : "无")}");

        ImGui.Spacing();
        var bs = track.Brio;

        bool en = bs.Enabled;
        if (ImGui.Checkbox("启用 Brio 动作轨道", ref en))
        {
            bs.Enabled = en;
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        bool ap = bs.ApplyPose;
        if (ImGui.Checkbox("按帧切换骨骼姿势", ref ap))
        {
            bs.ApplyPose = ap;
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        bool it = bs.InterpolateTransform;
        if (ImGui.Checkbox("平滑插值角色位移/旋转/缩放", ref it))
        {
            bs.InterpolateTransform = it;
            _plugin.SaveConfig();
        }
        ImGui.SameLine();
        bool af = bs.AutoFreezeOnPlay;
        if (ImGui.Checkbox("播放时自动冻结角色", ref af))
        {
            bs.AutoFreezeOnPlay = af;
            _plugin.SaveConfig();
        }

        ImGui.TextDisabled("说明：骨骼姿势按关键帧位置切换（类似逐帧动画定格），角色位置/旋转/缩放支持帧间平滑插值。");
        ImGui.Spacing();

        // 记录按钮
        ImGui.BeginDisabled(!_clientState.IsGPosing || !avail || actor == null);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.54f, 0.34f, 0.76f, 1f));
        if (ImGui.Button("+ 在末尾记录 Brio 姿势", new Vector2(165, 28)))
        {
            int nextFrame = track.BrioKeyframes.Count == 0 ? 0 : track.BrioTotalFrames + Math.Max(1, _brioStepFramesForAdd);
            var bk = _engine.CaptureBrioKeyframe(nextFrame, $"{track.BrioKeyframes.Count + 1}");
            if (bk != null)
            {
                track.BrioKeyframes.Add(bk);
                track.SortKeyframes();
                _timeline.SelectedBrioIndex = track.BrioKeyframes.IndexOf(bk);
                _plugin.SaveConfig();
            }
        }
        ImGui.PopStyleColor();

        ImGui.SameLine();
        if (ImGui.Button("+ 记录到当前时间轴帧", new Vector2(155, 28)))
        {
            int targetFrame = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
            var bk = _engine.CaptureBrioKeyframe(targetFrame, $"{track.BrioKeyframes.Count + 1}");
            if (bk != null)
            {
                int existIdx = track.BrioKeyframes.FindIndex(k => k.Frame == targetFrame);
                if (existIdx >= 0)
                {
                    bk.Note = track.BrioKeyframes[existIdx].Note;
                    bk.Easing = track.BrioKeyframes[existIdx].Easing;
                    track.BrioKeyframes[existIdx] = bk;
                }
                else
                {
                    track.BrioKeyframes.Add(bk);
                }
                track.SortKeyframes();
                _timeline.SelectedBrioIndex = track.BrioKeyframes.IndexOf(bk);
                _engine.Brio.ResetAppliedState();
                _plugin.SaveConfig();
            }
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("冻结角色"))
            _engine.Brio.FreezeActor(actor);
        ImGui.SameLine();
        if (ImGui.SmallButton("解冻角色"))
            _engine.Brio.UnFreezeActor(actor);
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.SetNextItemWidth(78);
        if (ImGui.InputInt("间隔帧##brioStep", ref _brioStepFramesForAdd, 5, 15))
            _brioStepFramesForAdd = Math.Clamp(_brioStepFramesForAdd, 1, 3600);

        ImGui.SameLine();
        if (ImGui.Button("清空动作轨"))
        {
            track.BrioKeyframes.Clear();
            _timeline.SelectedBrioIndex = -1;
            _engine.Brio.ResetAppliedState();
            _plugin.SaveConfig();
        }

        ImGui.Spacing();

        if (track.BrioKeyframes.Count == 0)
        {
            ImGui.TextDisabled("还没有 Brio 动作关键帧。在 Brio 中摆好动作后，点击上方按钮或右键点击时间轴记录。");
            return;
        }

        if (ImGui.BeginTable("##BrioKeyframesTable", 5,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY,
            new Vector2(0, 195)))
        {
            ImGui.TableSetupColumn("帧号", ImGuiTableColumnFlags.WidthFixed, 68);
            ImGui.TableSetupColumn("含位移", ImGuiTableColumnFlags.WidthFixed, 58);
            ImGui.TableSetupColumn("位移插值缓动", ImGuiTableColumnFlags.WidthFixed, 128);
            ImGui.TableSetupColumn("名称 / 备注（显示在格子上）", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 130);
            ImGui.TableHeadersRow();

            int removeIdx = -1;
            bool needSort = false;

            for (int i = 0; i < track.BrioKeyframes.Count; i++)
            {
                var bk = track.BrioKeyframes[i];
                ImGui.PushID(i + 10000);
                ImGui.TableNextRow();
                if (i == _timeline.SelectedBrioIndex)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(new Vector4(0.54f, 0.34f, 0.76f, 0.32f)));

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
                ImGui.TextUnformatted(bk.HasTransform ? "是" : "否");

                ImGui.TableSetColumnIndex(2);
                int ease = (int)bk.Easing;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##bease", ref ease, EasingNames, EasingNames.Length))
                {
                    bk.Easing = (EasingType)ease;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(3);
                string note = bk.Note;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##bnote", ref note, 32))
                {
                    bk.Note = note;
                    _plugin.SaveConfig();
                }

                ImGui.TableSetColumnIndex(4);
                if (ImGui.SmallButton("看"))
                {
                    _timeline.SelectedBrioIndex = i;
                    _engine.SeekFrame(bk.Frame, lockPreview: true, forceReapplyBrio: true);
                }
                ImGui.SameLine();
                ImGui.BeginDisabled(!_clientState.IsGPosing || !avail || actor == null);
                if (ImGui.SmallButton("覆盖"))
                {
                    var captured = _engine.CaptureBrioKeyframe(bk.Frame, bk.Note);
                    if (captured != null)
                    {
                        captured.Easing = bk.Easing;
                        track.BrioKeyframes[i] = captured;
                        _engine.Brio.ResetAppliedState();
                        _plugin.SaveConfig();
                    }
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.SmallButton("删"))
                    removeIdx = i;

                ImGui.PopID();
            }

            if (removeIdx >= 0)
            {
                track.BrioKeyframes.RemoveAt(removeIdx);
                _timeline.SelectedBrioIndex = -1;
                _engine.Brio.ResetAppliedState();
                _plugin.SaveConfig();
            }
            if (needSort)
                track.SortKeyframes();

            ImGui.EndTable();
        }
    }

    private void DrawEffectsTab(CameraTrack track)
    {
        ImGui.Spacing();

        bool liveOnly = _engine.LiveEffectsOnly;
        if (ImGui.Checkbox("实时特效预览（不播放时间轴时，也直接对当前 GPose 镜头应用下方跟踪/摇晃/变焦）", ref liveOnly))
            _engine.LiveEffectsOnly = liveOnly;

        ImGui.Separator();

        // 1. 跟踪镜头
        var tr = track.Tracking;
        ImGui.TextColored(new Vector4(0.6f, 0.85f, 1f, 1f), "1. 跟踪镜头（镜头移动时始终锁定目标）");
        bool trEn = tr.Enabled;
        if (ImGui.Checkbox("启用跟踪镜头##tr", ref trEn)) { tr.Enabled = trEn; _plugin.SaveConfig(); }

        if (tr.Enabled)
        {
            int src = (int)tr.Source;
            ImGui.SetNextItemWidth(180);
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
            ImGui.SetNextItemWidth(260);
            if (ImGui.DragFloat3("瞄准点偏移 (X/高度Y/Z)", ref off, 0.02f, -5f, 5f, "%.2f"))
            {
                tr.Offset = off;
                _plugin.SaveConfig();
            }

            float sm = tr.Smoothness;
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderFloat("跟踪平滑阻尼（0=死盯）", ref sm, 0f, 0.5f, "%.2f"))
            {
                tr.Smoothness = sm;
                _plugin.SaveConfig();
            }
        }

        ImGui.Spacing();
        ImGui.Separator();

        // 2. 镜头摇晃
        var sh = track.Shake;
        ImGui.TextColored(new Vector4(0.6f, 0.85f, 1f, 1f), "2. 镜头摇晃（手持摄影呼吸感 / 电影震动）");
        bool shEn = sh.Enabled;
        if (ImGui.Checkbox("启用镜头摇晃##sh", ref shEn)) { sh.Enabled = shEn; _plugin.SaveConfig(); }

        if (sh.Enabled)
        {
            ImGui.SameLine();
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

            float pAmp = sh.PositionAmplitude;
            ImGui.SetNextItemWidth(220);
            if (ImGui.SliderFloat("位移晃动幅度", ref pAmp, 0f, 0.35f, "%.3f"))
            {
                sh.PositionAmplitude = pAmp;
                _plugin.SaveConfig();
            }

            float rAmp = sh.RotationAmplitudeDeg;
            ImGui.SetNextItemWidth(220);
            if (ImGui.SliderFloat("视角/倾斜晃动(°)", ref rAmp, 0f, 5f, "%.2f"))
            {
                sh.RotationAmplitudeDeg = rAmp;
                _plugin.SaveConfig();
            }

            float freq = sh.Frequency;
            ImGui.SetNextItemWidth(220);
            if (ImGui.SliderFloat("晃动频率 (Hz)", ref freq, 0.2f, 15f, "%.2f"))
            {
                sh.Frequency = freq;
                _plugin.SaveConfig();
            }
        }

        ImGui.Spacing();
        ImGui.Separator();

        // 3. 变焦效果
        var zm = track.ZoomEffect;
        ImGui.TextColored(new Vector4(0.6f, 0.85f, 1f, 1f), "3. 变焦效果（除了关键帧 FOV 渐变外，可叠加呼吸/节奏变焦）");
        bool zmEn = zm.PulseEnabled;
        if (ImGui.Checkbox("启用动态变焦脉冲##zm", ref zmEn)) { zm.PulseEnabled = zmEn; _plugin.SaveConfig(); }

        if (zm.PulseEnabled)
        {
            float zAmp = zm.PulseAmplitudeDeg;
            ImGui.SetNextItemWidth(220);
            if (ImGui.SliderFloat("变焦幅度 (FOV°)", ref zAmp, 0.5f, 25f, "%.1f"))
            {
                zm.PulseAmplitudeDeg = zAmp;
                _plugin.SaveConfig();
            }

            float zFreq = zm.PulseFrequency;
            ImGui.SetNextItemWidth(220);
            if (ImGui.SliderFloat("变焦节奏 (Hz)", ref zFreq, 0.1f, 5f, "%.2f"))
            {
                zm.PulseFrequency = zFreq;
                _plugin.SaveConfig();
            }
        }
    }

    private void DrawSettingsTab(CameraTrack track)
    {
        ImGui.Spacing();

        float cd = track.CountdownSeconds;
        ImGui.SetNextItemWidth(160);
        if (ImGui.SliderFloat("开拍倒计时（秒）", ref cd, 0f, 10f, "%.1f 秒"))
        {
            track.CountdownSeconds = cd;
            _plugin.SaveConfig();
        }

        bool hideUi = track.HideUiDuringPlayback;
        if (ImGui.Checkbox("点击「录屏开拍」时自动隐藏本插件窗口（方便 OBS 录屏）", ref hideUi))
        {
            track.HideUiDuringPlayback = hideUi;
            _plugin.SaveConfig();
        }

        bool loop = track.Loop;
        if (ImGui.Checkbox("循环播放运镜", ref loop))
        {
            track.Loop = loop;
            _plugin.SaveConfig();
        }

        bool spline = track.UseCatmullRomPath;
        if (ImGui.Checkbox("3 个及以上关键帧启用 Catmull-Rom 丝滑弧线（关闭则分段直线）", ref spline))
        {
            track.UseCatmullRomPath = spline;
            _plugin.SaveConfig();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(new Vector4(0.6f, 0.85f, 1f, 1f), "游戏内聊天指令：");
        ImGui.BulletText("/gcam 或 /gposecam  — 打开/关闭运镜悬浮窗");
        ImGui.BulletText("/gcam add  — 在末尾快速记录当前镜头为关键帧");
        ImGui.BulletText("/gcam addpose  — 在当前时间轴帧记录 Brio 角色姿势与位移");
        ImGui.BulletText("/gcam play | pause | stop  — 播放 / 暂停 / 停止（隐窗时可用 /gcam stop 随时中止）");
        ImGui.BulletText("/gcam frame <帧号>  — 跳转预览指定帧");
    }

    private void DrawPresetsTab(CameraTrack track)
    {
        ImGui.Spacing();

        ImGui.SetNextItemWidth(200);
        ImGui.InputText("方案名称", ref _presetNameInput, 64);
        ImGui.SameLine();
        if (ImGui.Button("保存为本地方案"))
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
        if (ImGui.Button("复制 JSON 到剪贴板（发给朋友）"))
        {
            ImGui.SetClipboardText(PresetStorage.SerializeToJson(track));
            _presetFeedback = "已复制当前运镜方案 JSON（含镜头与 Brio 动作）到剪贴板！";
        }
        ImGui.SameLine();
        if (ImGui.Button("从剪贴板导入 JSON 方案"))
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
                    _timeline.SelectedCameraIndex = -1;
                    _timeline.SelectedBrioIndex = -1;
                    _plugin.SaveConfig();
                    _presetFeedback = $"已导入方案：{loaded.Name}（镜头 {loaded.Keyframes.Count} 帧，Brio {loaded.BrioKeyframes.Count} 帧）";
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
            ImGui.TextColored(new Vector4(0.45f, 0.95f, 0.55f, 1f), _presetFeedback);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Text($"本地已保存方案（目录：{_storage.PresetsDirectory}）：");

        if (_cachedPresets.Count == 0)
        {
            ImGui.TextDisabled("暂无本地保存的方案。");
        }
        else
        {
            foreach (var name in _cachedPresets.ToArray())
            {
                ImGui.PushID(name);
                if (ImGui.Button("加载"))
                {
                    var loaded = _storage.LoadPreset(name);
                    if (loaded != null)
                    {
                        _engine.Stop();
                        _config.CurrentTrack = loaded;
                        _presetNameInput = loaded.Name;
                        _timeline.SelectedCameraIndex = -1;
                        _timeline.SelectedBrioIndex = -1;
                        _plugin.SaveConfig();
                        _presetFeedback = $"已加载方案：{name}";
                    }
                }
                ImGui.SameLine();
                if (ImGui.Button("删除"))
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
    }
}
