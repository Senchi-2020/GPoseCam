using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace GPoseCam;

public sealed class BrioBridge
{
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<(int, int)> _apiVersion;
    private readonly ICallGateSubscriber<bool> _isAvailable;
    private readonly ICallGateSubscriber<IGameObject, string> _getPoseAsJson;
    private readonly ICallGateSubscriber<IGameObject, bool, string, bool> _loadPoseFromJson;
    private readonly ICallGateSubscriber<IGameObject, (Vector3?, Quaternion?, Vector3?)> _getModelTransform;
    private readonly ICallGateSubscriber<IGameObject, Vector3?, Quaternion?, Vector3?, bool, bool> _setModelTransform;
    private readonly ICallGateSubscriber<IGameObject, bool> _freezeActor;
    private readonly ICallGateSubscriber<IGameObject, bool> _unfreezeActor;
    private readonly ICallGateSubscriber<IGameObject[]> _getAllActors;

    private DateTime _lastCheckAt = DateTime.MinValue;
    private bool _cachedAvailable;
    private (int Major, int Minor) _cachedVersion;

    private int _lastAppliedPoseIndex = -1;
    private nint _lastAppliedActorAddress = nint.Zero;
    private int _lastAppliedPoseHash = 0;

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
                : "未检测到 Brio（仅镜头轨道可用）";
        }
    }

    public BrioBridge(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        _log = log;
        _apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("Brio.ApiVersion");
        _isAvailable = pluginInterface.GetIpcSubscriber<bool>("Brio.IsAvailable");
        _getPoseAsJson = pluginInterface.GetIpcSubscriber<IGameObject, string>("Brio.GetPoseAsJson.V3");
        _loadPoseFromJson = pluginInterface.GetIpcSubscriber<IGameObject, bool, string, bool>("Brio.LoadPoseFromJson.V3");
        _getModelTransform = pluginInterface.GetIpcSubscriber<IGameObject, (Vector3?, Quaternion?, Vector3?)>("Brio.GetModelTransform.V3");
        _setModelTransform = pluginInterface.GetIpcSubscriber<IGameObject, Vector3?, Quaternion?, Vector3?, bool, bool>("Brio.SetModelTransform.V3");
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

    public BrioPoseKeyframe? CaptureKeyframe(IGameObject? actor, int frame, string note)
    {
        if (actor == null)
            return null;

        if (!IsAvailable)
        {
            _log.Warning("[GPoseCam] 未检测到 Brio IPC，无法记录动作关键帧。");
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
            _log.Error(ex, "[GPoseCam] 调用 Brio 记录关键帧失败");
            return null;
        }
    }

    public void ResetAppliedState()
    {
        _lastAppliedPoseIndex = -1;
        _lastAppliedActorAddress = nint.Zero;
        _lastAppliedPoseHash = 0;
    }

    public void ApplyAtFrame(CameraTrack track, IGameObject? actor, float currentFrame, bool forceReapplyPose)
    {
        var brioSettings = track.Brio;
        var kfs = track.BrioKeyframes;
        if (actor == null || !brioSettings.Enabled || kfs.Count == 0 || !IsAvailable)
            return;

        // 找出 Frame <= currentFrame 的最后一个关键帧
        int poseIdx = -1;
        for (int i = 0; i < kfs.Count; i++)
        {
            if (kfs[i].Frame <= currentFrame)
                poseIdx = i;
            else
                break;
        }

        if (poseIdx < 0)
            poseIdx = 0;

        // 1. 姿势应用（仅在切换关键帧/角色或强制刷新时调用 IPC）
        if (brioSettings.ApplyPose)
        {
            var kf = kfs[poseIdx];
            int poseHash = kf.PoseJson.GetHashCode(StringComparison.Ordinal);
            bool changed = poseIdx != _lastAppliedPoseIndex
                        || actor.Address != _lastAppliedActorAddress
                        || poseHash != _lastAppliedPoseHash;

            if ((changed || forceReapplyPose) && !string.IsNullOrEmpty(kf.PoseJson))
            {
                try
                {
                    _loadPoseFromJson.InvokeFunc(actor, false, kf.PoseJson);
                    _lastAppliedPoseIndex = poseIdx;
                    _lastAppliedActorAddress = actor.Address;
                    _lastAppliedPoseHash = poseHash;
                }
                catch (Exception ex)
                {
                    _log.Warning($"[GPoseCam] Brio.LoadPoseFromJson.V3 失败: {ex.Message}");
                }
            }
        }

        // 2. 模型位移 / 旋转 / 缩放平滑插值
        if (brioSettings.InterpolateTransform)
        {
            TryApplyInterpolatedTransform(kfs, actor, currentFrame);
        }
    }

    private void TryApplyInterpolatedTransform(System.Collections.Generic.List<BrioPoseKeyframe> kfs, IGameObject actor, float currentFrame)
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
