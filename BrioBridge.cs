using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace GPoseCam;

public sealed unsafe class BrioBridge
{
    private sealed class TrackApplyState
    {
        public int LastIndex = -1;
        public nint LastActorAddress = nint.Zero;
        public int LastHash = 0;
        public ActorFrameKind LastKind = ActorFrameKind.StaticPose;
    }

    private readonly IPluginLog _log;
    private readonly ExcelSheet<ActionTimeline>? _timelineSheet;

    private readonly ICallGateSubscriber<(int, int)> _apiVersion;
    private readonly ICallGateSubscriber<bool> _isAvailable;
    private readonly ICallGateSubscriber<IGameObject, string> _getPoseAsJson;
    private readonly ICallGateSubscriber<IGameObject, bool, string, bool> _loadPoseFromJson;
    private readonly ICallGateSubscriber<IGameObject, bool, bool> _resetPose;
    private readonly ICallGateSubscriber<IGameObject, (Vector3?, Quaternion?, Vector3?)> _getModelTransform;
    private readonly ICallGateSubscriber<IGameObject, Vector3?, Quaternion?, Vector3?, bool, bool> _setModelTransform;
    private readonly ICallGateSubscriber<IGameObject, float> _getActorSpeed;
    private readonly ICallGateSubscriber<IGameObject, float, bool> _setActorSpeed;
    private readonly ICallGateSubscriber<IGameObject, bool> _freezeActor;
    private readonly ICallGateSubscriber<IGameObject, bool> _unfreezeActor;
    private readonly ICallGateSubscriber<IGameObject[]> _getAllActors;

    private DateTime _lastCheckAt = DateTime.MinValue;
    private bool _cachedAvailable;
    private (int Major, int Minor) _cachedVersion;

    private readonly Dictionary<ActorTrack, TrackApplyState> _trackStates = new();

    public bool IsAvailable
    {
        get
        {
            RefreshAvailabilityIfNeeded();
            return _cachedAvailable;
        }
    }

    public string StatusText
    {
        get
        {
            RefreshAvailabilityIfNeeded();
            return _cachedAvailable
                ? $"已连接 Brio IPC (v{_cachedVersion.Major}.{_cachedVersion.Minor})"
                : "未检测到 Brio（静态姿势不可用，动态动作可用）";
        }
    }

    public BrioBridge(IDalamudPluginInterface pluginInterface, IDataManager dataManager, IPluginLog log)
    {
        _log = log;
        _timelineSheet = dataManager.GetExcelSheet<ActionTimeline>();

        _apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("Brio.ApiVersion");
        _isAvailable = pluginInterface.GetIpcSubscriber<bool>("Brio.IsAvailable");
        _getPoseAsJson = pluginInterface.GetIpcSubscriber<IGameObject, string>("Brio.GetPoseAsJson.V3");
        _loadPoseFromJson = pluginInterface.GetIpcSubscriber<IGameObject, bool, string, bool>("Brio.LoadPoseFromJson.V3");
        _resetPose = pluginInterface.GetIpcSubscriber<IGameObject, bool, bool>("Brio.ResetPose.V3");
        _getModelTransform = pluginInterface.GetIpcSubscriber<IGameObject, (Vector3?, Quaternion?, Vector3?)>("Brio.GetModelTransform.V3");
        _setModelTransform = pluginInterface.GetIpcSubscriber<IGameObject, Vector3?, Quaternion?, Vector3?, bool, bool>("Brio.SetModelTransform.V3");
        _getActorSpeed = pluginInterface.GetIpcSubscriber<IGameObject, float>("Brio.GetActorSpeed.V3");
        _setActorSpeed = pluginInterface.GetIpcSubscriber<IGameObject, float, bool>("Brio.SetActorSpeed.V3");
        _freezeActor = pluginInterface.GetIpcSubscriber<IGameObject, bool>("Brio.FreezeActor.V3");
        _unfreezeActor = pluginInterface.GetIpcSubscriber<IGameObject, bool>("Brio.UnFreezeActor.V3");
        _getAllActors = pluginInterface.GetIpcSubscriber<IGameObject[]>("Brio.GetAllActors.V3");
    }

    private void RefreshAvailabilityIfNeeded()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastCheckAt).TotalSeconds < 1.0)
            return;

        _lastCheckAt = now;
        try
        {
            var ver = _apiVersion.InvokeFunc();
            bool avail = _isAvailable.InvokeFunc();
            _cachedVersion = ver;
            _cachedAvailable = avail;
        }
        catch
        {
            _cachedAvailable = false;
            _cachedVersion = (0, 0);
        }
    }

    public IGameObject[] GetAllActors()
    {
        if (!IsAvailable)
            return Array.Empty<IGameObject>();

        try
        {
            return _getAllActors.InvokeFunc() ?? Array.Empty<IGameObject>();
        }
        catch (Exception ex)
        {
            _log.Debug($"[GPoseCam] Brio.GetAllActors.V3 失败: {ex.Message}");
            return Array.Empty<IGameObject>();
        }
    }

    public bool FreezeActor(IGameObject? actor)
    {
        if (actor == null || !IsAvailable)
            return false;

        try
        {
            return _freezeActor.InvokeFunc(actor);
        }
        catch (Exception ex)
        {
            _log.Warning($"[GPoseCam] Brio.FreezeActor.V3 失败: {ex.Message}");
            return false;
        }
    }

    public bool UnFreezeActor(IGameObject? actor)
    {
        if (actor == null || !IsAvailable)
            return false;

        try
        {
            return _unfreezeActor.InvokeFunc(actor);
        }
        catch (Exception ex)
        {
            _log.Warning($"[GPoseCam] Brio.UnFreezeActor.V3 失败: {ex.Message}");
            return false;
        }
    }

    public bool ResetPose(IGameObject? actor)
    {
        if (actor == null || !IsAvailable)
            return false;

        try
        {
            return _resetPose.InvokeFunc(actor, false);
        }
        catch (Exception ex)
        {
            _log.Debug($"[GPoseCam] Brio.ResetPose.V3 失败: {ex.Message}");
            return false;
        }
    }

    public string ResolveAnimationName(ushort animId)
    {
        if (animId == 0)
            return "默认/无";

        if (_timelineSheet != null && _timelineSheet.TryGetRow(animId, out var row))
        {
            var key = row.Key.ToString();
            if (!string.IsNullOrWhiteSpace(key))
                return key;
        }

        return $"Anim#{animId}";
    }

    public static string ShortAnimName(string fullKey)
    {
        if (string.IsNullOrWhiteSpace(fullKey))
            return "动作";
        int idx = fullKey.LastIndexOf('/');
        return idx >= 0 && idx + 1 < fullKey.Length ? fullKey[(idx + 1)..] : fullKey;
    }

    public BrioPoseKeyframe? CaptureKeyframe(IGameObject? actor, int frame, string note)
    {
        if (actor == null)
            return null;

        if (!IsAvailable)
        {
            _log.Warning("[GPoseCam] 未检测到 Brio IPC，无法记录静态姿势关键帧。");
            return null;
        }

        try
        {
            string poseJson = _getPoseAsJson.InvokeFunc(actor) ?? string.Empty;
            var (pos, rot, scale) = _getModelTransform.InvokeFunc(actor);
            bool hasTransform = pos.HasValue && rot.HasValue && scale.HasValue;

            return new BrioPoseKeyframe
            {
                Frame = Math.Max(0, frame),
                Kind = ActorFrameKind.StaticPose,
                PoseJson = poseJson,
                HasTransform = hasTransform,
                ModelPosition = pos ?? actor.Position,
                ModelRotation = rot ?? Quaternion.Identity,
                ModelScale = scale ?? Vector3.One,
                Easing = EasingType.EaseInOut,
                Note = note,
            };
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[GPoseCam] 调用 Brio 记录静态姿势关键帧失败");
            return null;
        }
    }

    public BrioPoseKeyframe? CaptureDynamicAnimationKeyframe(IGameObject? actor, int frame, string note = "")
    {
        if (actor == null || actor.Address == nint.Zero)
            return null;

        try
        {
            var chara = (Character*)actor.Address;
            ushort baseOverride = chara->Timeline.BaseOverride;
            ushort slot0 = chara->Timeline.TimelineSequencer.GetSlotTimeline(0);
            ushort animId = baseOverride != 0 ? baseOverride : slot0;
            ushort lipsId = chara->Timeline.LipsOverride;

            float speed = chara->Timeline.OverallSpeed;
            if (IsAvailable)
            {
                try
                {
                    speed = _getActorSpeed.InvokeFunc(actor);
                }
                catch
                {
                    // 回退使用底层 OverallSpeed
                }
            }
            if (float.IsNaN(speed) || float.IsInfinity(speed))
                speed = 1.0f;
            speed = Math.Clamp(speed, 0f, 5f);

            string animName = ResolveAnimationName(animId);
            string finalNote = string.IsNullOrWhiteSpace(note) ? ShortAnimName(animName) : note;

            bool hasTransform = false;
            Vector3 modelPos = actor.Position;
            Quaternion modelRot = Quaternion.Identity;
            Vector3 modelScale = Vector3.One;

            if (IsAvailable)
            {
                try
                {
                    var (pos, rot, scale) = _getModelTransform.InvokeFunc(actor);
                    if (pos.HasValue && rot.HasValue && scale.HasValue)
                    {
                        hasTransform = true;
                        modelPos = pos.Value;
                        modelRot = rot.Value;
                        modelScale = scale.Value;
                    }
                }
                catch
                {
                    // 忽略无位移权限情况
                }
            }

            return new BrioPoseKeyframe
            {
                Frame = Math.Max(0, frame),
                Kind = ActorFrameKind.DynamicAnimation,
                AnimationId = animId,
                LipsOverrideId = lipsId,
                AnimationSpeed = speed,
                AnimationName = animName,
                HasTransform = hasTransform,
                ModelPosition = modelPos,
                ModelRotation = modelRot,
                ModelScale = modelScale,
                Easing = EasingType.EaseInOut,
                Note = finalNote,
            };
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[GPoseCam] 读取角色动态动作失败");
            return null;
        }
    }

    public void ResetAppliedState()
    {
        _trackStates.Clear();
    }

    public void ResetAppliedState(ActorTrack track)
    {
        _trackStates.Remove(track);
    }

    public void ApplyTrackAtFrame(ActorTrack actorTrack, IGameObject? actor, float currentFrame, bool forceReapply)
    {
        var kfs = actorTrack.Keyframes;
        if (actor == null || !actorTrack.Enabled || kfs.Count == 0)
            return;

        if (!_trackStates.TryGetValue(actorTrack, out var state))
        {
            state = new TrackApplyState();
            _trackStates[actorTrack] = state;
        }

        // 找出 Frame <= currentFrame 的最后一个动作关键帧
        int idx = -1;
        for (int i = 0; i < kfs.Count; i++)
        {
            if (kfs[i].Frame <= currentFrame)
                idx = i;
            else
                break;
        }

        if (idx < 0)
            idx = 0;

        var kf = kfs[idx];

        // 1. 姿势 / 动态动作应用（仅在切换关键帧/角色或强制刷新时触发）
        if (actorTrack.ApplyPose)
        {
            int hash = kf.Kind == ActorFrameKind.StaticPose
                ? kf.PoseJson.GetHashCode(StringComparison.Ordinal)
                : HashCode.Combine(kf.Kind, kf.AnimationId, kf.LipsOverrideId, (int)MathF.Round(kf.AnimationSpeed * 100f));

            bool changed = idx != state.LastIndex
                        || actor.Address != state.LastActorAddress
                        || hash != state.LastHash;

            if (changed || forceReapply)
            {
                if (kf.Kind == ActorFrameKind.StaticPose)
                {
                    if (IsAvailable && !string.IsNullOrEmpty(kf.PoseJson))
                    {
                        try
                        {
                            _loadPoseFromJson.InvokeFunc(actor, false, kf.PoseJson);
                            state.LastIndex = idx;
                            state.LastActorAddress = actor.Address;
                            state.LastHash = hash;
                            state.LastKind = ActorFrameKind.StaticPose;
                        }
                        catch (Exception ex)
                        {
                            _log.Warning($"[GPoseCam] [{actorTrack.TrackName}] Brio.LoadPoseFromJson.V3 失败: {ex.Message}");
                        }
                    }
                }
                else
                {
                    ApplyDynamicAnimation(actor, kf, state);
                    state.LastIndex = idx;
                    state.LastActorAddress = actor.Address;
                    state.LastHash = hash;
                    state.LastKind = ActorFrameKind.DynamicAnimation;
                }
            }
        }

        // 2. 模型位移 / 旋转 / 缩放平滑插值（需要 Brio 可用）
        if (actorTrack.InterpolateTransform && IsAvailable)
        {
            TryApplyInterpolatedTransform(kfs, actor, currentFrame);
        }
    }

    private void ApplyDynamicAnimation(IGameObject actor, BrioPoseKeyframe kf, TrackApplyState state)
    {
        if (actor.Address == nint.Zero)
            return;

        try
        {
            if (state.LastKind == ActorFrameKind.StaticPose && IsAvailable)
            {
                ResetPose(actor);
                UnFreezeActor(actor);
            }

            var chara = (Character*)actor.Address;

            if (kf.AnimationId > 0)
            {
                chara->Timeline.BaseOverride = kf.AnimationId;
                chara->Timeline.TimelineSequencer.PlayTimeline(kf.AnimationId, null);
            }

            if (kf.LipsOverrideId > 0)
            {
                chara->Timeline.SetLipsOverrideTimeline(kf.LipsOverrideId);
            }

            if (kf.AnimationSpeed <= 0.001f)
            {
                if (IsAvailable)
                    FreezeActor(actor);
                else
                {
                    chara->Timeline.OverallSpeed = 0f;
                    chara->Timeline.CalculateAndApplyOverallSpeed();
                }
            }
            else
            {
                if (IsAvailable)
                {
                    UnFreezeActor(actor);
                    try
                    {
                        _setActorSpeed.InvokeFunc(actor, kf.AnimationSpeed);
                    }
                    catch
                    {
                        chara->Timeline.OverallSpeed = kf.AnimationSpeed;
                        chara->Timeline.CalculateAndApplyOverallSpeed();
                    }
                }
                else
                {
                    chara->Timeline.OverallSpeed = kf.AnimationSpeed;
                    chara->Timeline.CalculateAndApplyOverallSpeed();
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warning($"[GPoseCam] 应用动态动作失败: {ex.Message}");
        }
    }

    private void TryApplyInterpolatedTransform(List<BrioPoseKeyframe> kfs, IGameObject actor, float currentFrame)
    {
        BrioPoseKeyframe? prev = null;
        BrioPoseKeyframe? next = null;

        for (int i = 0; i < kfs.Count; i++)
        {
            if (!kfs[i].HasTransform)
                continue;

            if (kfs[i].Frame <= currentFrame)
                prev = kfs[i];

            if (kfs[i].Frame >= currentFrame)
            {
                next = kfs[i];
                break;
            }
        }

        if (prev == null && next == null)
            return;

        Vector3 pos;
        Quaternion rot;
        Vector3 scale;

        if (prev == null)
        {
            pos = next!.ModelPosition;
            rot = next.ModelRotation;
            scale = next.ModelScale;
        }
        else if (next == null || prev == next || next.Frame <= prev.Frame)
        {
            pos = prev.ModelPosition;
            rot = prev.ModelRotation;
            scale = prev.ModelScale;
        }
        else
        {
            float t = Math.Clamp((currentFrame - prev.Frame) / Math.Max(0.0001f, next.Frame - prev.Frame), 0f, 1f);
            float u = CameraEngine.ApplyEasing(t, prev.Easing);
            pos = Vector3.Lerp(prev.ModelPosition, next.ModelPosition, u);
            rot = Quaternion.Slerp(prev.ModelRotation, next.ModelRotation, u);
            scale = Vector3.Lerp(prev.ModelScale, next.ModelScale, u);
        }

        try
        {
            _setModelTransform.InvokeFunc(actor, pos, rot, scale, false);
        }
        catch (Exception ex)
        {
            _log.Debug($"[GPoseCam] Brio.SetModelTransform.V3 失败: {ex.Message}");
        }
    }
}
