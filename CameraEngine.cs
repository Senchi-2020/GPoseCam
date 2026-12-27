using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace GPoseCam;

public enum PlaybackState
{
    Idle = 0,
    Countdown = 1,
    Playing = 2,
    Paused = 3,
}

public sealed record SceneActorOption(
    IGameObject Actor,
    string Name,
    int OccurrenceIndex,
    string DisplayLabel);

public sealed unsafe class CameraEngine : IDisposable
{
    private delegate void CameraUpdateDelegate(GameCamera* camera);

    private readonly Configuration _config;
    private readonly IGameInteropProvider _interop;
    private readonly IClientState _clientState;
    private readonly ITargetManager _targetManager;
    private readonly IObjectTable _objectTable;
    private readonly IPluginLog _log;
    private readonly BrioBridge _brio;

    private Hook<CameraUpdateDelegate>? _cameraUpdateHook;
    private readonly Stopwatch _clock = new();
    private double _lastClockSec;
    private Vector3 _smoothedTrackPos;
    private bool _hasSmoothedTrack;
    private bool _hideUiForCurrentPlayback;

    public BrioBridge Brio => _brio;
    public PlaybackState State { get; private set; } = PlaybackState.Idle;
    public float CurrentFrame { get; private set; } = 0f;
    public float CountdownRemaining { get; private set; } = 0f;

    public bool IsPreviewLocked { get; set; } = false;
    public bool LiveEffectsOnly { get; set; } = false;

    public bool IsHookReady => _cameraUpdateHook != null;
    public bool ShouldHideUiNow =>
        _hideUiForCurrentPlayback &&
        (State == PlaybackState.Playing || State == PlaybackState.Countdown);

    public string StatusText { get; private set; } = "等待进入 GPose";

    public CameraEngine(
        Configuration config,
        IGameInteropProvider interop,
        IClientState clientState,
        ITargetManager targetManager,
        IObjectTable objectTable,
        IPluginLog log,
        BrioBridge brio)
    {
        _config = config;
        _interop = interop;
        _clientState = clientState;
        _targetManager = targetManager;
        _objectTable = objectTable;
        _log = log;
        _brio = brio;

        _clock.Start();
        _lastClockSec = _clock.Elapsed.TotalSeconds;
        TryInstallHook();
    }

    public IGameObject? GetActiveActor()
        => _targetManager.GPoseTarget ?? _targetManager.Target ?? _objectTable.LocalPlayer;

    public List<SceneActorOption> GetSceneActors()
    {
        var rawActors = new List<IGameObject>();
        var seenAddresses = new HashSet<nint>();

        void AddIfValid(IGameObject? obj)
        {
            if (obj == null || obj.Address == nint.Zero)
                return;
            if (seenAddresses.Add(obj.Address))
                rawActors.Add(obj);
        }

        // 优先通过 Brio 获取 GPose 全场景角色（含刷出的分身/NPC）
        foreach (var a in _brio.GetAllActors())
            AddIfValid(a);

        // 若未装 Brio 或未返回，回退扫描 ObjectTable 的 GPose 角色区间
        if (rawActors.Count == 0 && _clientState.IsGPosing)
        {
            for (int idx = 200; idx < 248 && idx < _objectTable.Length; idx++)
                AddIfValid(_objectTable[idx]);
        }

        AddIfValid(_targetManager.GPoseTarget);
        AddIfValid(_targetManager.Target);
        AddIfValid(_objectTable.LocalPlayer);

        // 统计同名角色数量（用于区分分身 #1 / #2）
        var nameTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in rawActors)
        {
            var n = GetSafeActorName(a);
            nameTotals[n] = nameTotals.TryGetValue(n, out var c) ? c + 1 : 1;
        }

        var nameSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SceneActorOption>(rawActors.Count);
        foreach (var a in rawActors)
        {
            var n = GetSafeActorName(a);
            int occ = nameSeen.TryGetValue(n, out var c) ? c : 0;
            nameSeen[n] = occ + 1;
            string label = nameTotals[n] > 1 ? $"{n} (#{occ + 1})" : n;
            result.Add(new SceneActorOption(a, n, occ, label));
        }

        return result;
    }

    public IGameObject? ResolveActorForTrack(ActorTrack track)
    {
        if (string.IsNullOrWhiteSpace(track.ActorName))
            return GetActiveActor();

        var scene = GetSceneActors();
        var exact = scene.FirstOrDefault(o =>
            string.Equals(o.Name, track.ActorName, StringComparison.OrdinalIgnoreCase) &&
            o.OccurrenceIndex == track.ActorOccurrenceIndex);
        if (exact != null)
            return exact.Actor;

        var fallback = scene.FirstOrDefault(o =>
            string.Equals(o.Name, track.ActorName, StringComparison.OrdinalIgnoreCase));
        return fallback?.Actor;
    }

    public ActorTrack CreateTrackForCurrentTarget(CameraTrack cameraTrack)
    {
        cameraTrack.EnsureActorTracksInitialized();
        var active = GetActiveActor();
        if (active == null)
        {
            var empty = new ActorTrack { TrackName = $"角色 {cameraTrack.ActorTracks.Count + 1}" };
            cameraTrack.ActorTracks.Add(empty);
            return empty;
        }

        var scene = GetSceneActors();
        var match = scene.FirstOrDefault(o => o.Actor.Address == active.Address);
        string trackName = match?.DisplayLabel ?? GetSafeActorName(active);
        string actorName = match?.Name ?? GetSafeActorName(active);
        int occ = match?.OccurrenceIndex ?? 0;

        var newTrack = new ActorTrack
        {
            TrackName = trackName,
            ActorName = actorName,
            ActorOccurrenceIndex = occ,
            Enabled = true,
            ApplyPose = true,
            InterpolateTransform = true,
            AutoFreezeOnPlay = false,
        };
        cameraTrack.ActorTracks.Add(newTrack);
        return newTrack;
    }

    private static string GetSafeActorName(IGameObject obj)
    {
        var name = obj.Name.ToString();
        return string.IsNullOrWhiteSpace(name) ? $"Actor#{obj.ObjectIndex}" : name;
    }

    public void TryInstallHook()
    {
        if (_cameraUpdateHook != null)
            return;

        var mgr = CameraManager.Instance();
        if (mgr == null)
            return;

        var cam = mgr->GetActiveCamera();
        if (cam == null || cam->VirtualTable == null)
            return;

        var updatePtr = (nint)cam->VirtualTable->Update;
        if (updatePtr == nint.Zero)
            return;

        try
        {
            _cameraUpdateHook = _interop.HookFromAddress<CameraUpdateDelegate>(updatePtr, OnCameraUpdate);
            _cameraUpdateHook.Enable();
            _log.Information($"[GPoseCam] 已成功 Hook Camera.Update: 0x{updatePtr:X}");
            StatusText = "镜头引擎已就绪";
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[GPoseCam] Hook Camera.Update 失败");
            StatusText = $"Hook 失败: {ex.Message}";
        }
    }

    public void OnFrameworkUpdate()
    {
        if (_cameraUpdateHook == null)
            TryInstallHook();

        double nowSec = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(nowSec - _lastClockSec, 0.0, 0.1);
        _lastClockSec = nowSec;

        if (!_clientState.IsGPosing)
        {
            if (State != PlaybackState.Idle || IsPreviewLocked || LiveEffectsOnly)
            {
                Stop();
                IsPreviewLocked = false;
                LiveEffectsOnly = false;
            }
            StatusText = "未在 GPose 中";
            return;
        }

        var track = _config.CurrentTrack;
        track.EnsureActorTracksInitialized();

        if (State == PlaybackState.Countdown)
        {
            CountdownRemaining -= dt;
            if (CountdownRemaining <= 0f)
            {
                CountdownRemaining = 0f;
                State = PlaybackState.Playing;
                _hasSmoothedTrack = false;
                _brio.ResetAppliedState();
                StatusText = "正在播放运镜...";
            }
            else
            {
                StatusText = $"倒计时开拍: {CountdownRemaining:0.0}s";
            }
        }
        else if (State == PlaybackState.Playing)
        {
            int total = track.TotalFrames;
            if (total <= 0 || !CanPlay())
            {
                Stop();
                return;
            }

            float fps = Math.Clamp(track.Fps, 1f, 240f);
            CurrentFrame += dt * fps;

            if (CurrentFrame >= total)
            {
                if (track.Loop)
                {
                    CurrentFrame %= total;
                    _brio.ResetAppliedState();
                }
                else
                {
                    CurrentFrame = total;
                    ApplyAllActorTracks(track, forceReapply: false);
                    State = PlaybackState.Idle;
                    IsPreviewLocked = false;
                    _hideUiForCurrentPlayback = false;
                    StatusText = "播放完成";
                    return;
                }
            }
            else
            {
                StatusText = $"播放中 {CurrentFrame:0.0} / {total} 帧";
            }
        }
        else if (IsPreviewLocked)
        {
            StatusText = $"预览第 {CurrentFrame:0} 帧（挪视角自动释放）";
        }
        else if (LiveEffectsOnly)
        {
            StatusText = "实时特效模式（跟踪/摇晃/变焦生效中）";
        }
        else
        {
            StatusText = "GPose 就绪（自由控制中）";
        }

        // 同步驱动全部启用的角色动作轨道
        if (State == PlaybackState.Playing || State == PlaybackState.Paused || IsPreviewLocked)
        {
            ApplyAllActorTracks(track, forceReapply: false);
        }
    }

    private void ApplyAllActorTracks(CameraTrack track, bool forceReapply)
    {
        if (!_clientState.IsGPosing)
            return;

        foreach (var at in track.ActorTracks)
        {
            if (!at.Enabled || at.Keyframes.Count == 0)
                continue;

            var actor = ResolveActorForTrack(at);
            if (actor != null)
                _brio.ApplyTrackAtFrame(at, actor, CurrentFrame, forceReapply);
        }
    }

    public bool CanPlay()
    {
        if (!_clientState.IsGPosing)
            return false;

        var track = _config.CurrentTrack;
        bool hasCam = track.CameraTrackEnabled && track.Keyframes.Count >= 2;
        bool hasActor = track.ActorTracks.Any(t => t.Enabled && t.Keyframes.Count >= 2);
        return (hasCam || hasActor) && track.TotalFrames > 0;
    }

    public void Play(bool useCountdown = true, bool? hideUi = null)
    {
        var track = _config.CurrentTrack;
        track.EnsureActorTracksInitialized();
        if (!CanPlay())
            return;

        track.SortKeyframes();
        if (CurrentFrame >= track.TotalFrames)
            CurrentFrame = 0f;

        IsPreviewLocked = true;
        _hasSmoothedTrack = false;
        _hideUiForCurrentPlayback = hideUi ?? track.HideUiDuringPlayback;
        _brio.ResetAppliedState();

        foreach (var at in track.ActorTracks)
        {
            if (at.Enabled && at.AutoFreezeOnPlay)
            {
                var actor = ResolveActorForTrack(at);
                if (actor != null)
                    _brio.FreezeActor(actor);
            }
        }

        if (useCountdown && track.CountdownSeconds > 0.05f)
        {
            CountdownRemaining = track.CountdownSeconds;
            State = PlaybackState.Countdown;
        }
        else
        {
            CountdownRemaining = 0f;
            State = PlaybackState.Playing;
        }
    }

    public void Pause()
    {
        if (State == PlaybackState.Playing || State == PlaybackState.Countdown)
        {
            State = PlaybackState.Paused;
            CountdownRemaining = 0f;
            _hideUiForCurrentPlayback = false;
            StatusText = $"已暂停在第 {CurrentFrame:0} 帧";
        }
    }

    public void Stop()
    {
        State = PlaybackState.Idle;
        CountdownRemaining = 0f;
        IsPreviewLocked = false;
        _hasSmoothedTrack = false;
        _hideUiForCurrentPlayback = false;
        _brio.ResetAppliedState();
    }

    public void SeekFrame(float frame, bool lockPreview = true, bool forceReapplyActors = false)
    {
        var track = _config.CurrentTrack;
        track.EnsureActorTracksInitialized();
        int maxFrame = Math.Max(0, track.EffectiveTimelineLength);
        CurrentFrame = Math.Clamp(frame, 0f, maxFrame);
        _brio.ResetAppliedState();

        bool hasAnyFrame = (track.CameraTrackEnabled && track.Keyframes.Count > 0)
                        || track.ActorTracks.Any(t => t.Enabled && t.Keyframes.Count > 0);
        if (lockPreview && hasAnyFrame && _clientState.IsGPosing)
            IsPreviewLocked = true;

        if (lockPreview || forceReapplyActors)
            ApplyAllActorTracks(track, forceReapply: forceReapplyActors);
    }

    public CameraKeyframe? CaptureCurrentCamera(int frame, string note = "")
    {
        var mgr = CameraManager.Instance();
        if (mgr == null)
            return null;

        var cam = mgr->GetActiveCamera();
        if (cam == null)
            return null;

        var pos = cam->SceneCamera.Position;
        var lookAt = cam->SceneCamera.LookAtVector;
        var up = cam->SceneCamera.Vector_1;
        float fov = cam->FoV;
        if (fov <= 0.01f && cam->SceneCamera.RenderCamera != null)
            fov = cam->SceneCamera.RenderCamera->FoV;
        if (fov <= 0.01f)
            fov = 0.78f;

        float rollDeg = ExtractRollDegrees(pos, lookAt, up);
        return new CameraKeyframe
        {
            Frame = Math.Max(0, frame),
            Position = pos,
            LookAt = lookAt,
            RollDegrees = rollDeg,
            FoVRadians = fov,
            Easing = EasingType.EaseInOut,
            Note = note,
        };
    }

    public BrioPoseKeyframe? CaptureStaticPoseForTrack(ActorTrack actorTrack, int frame, string note = "")
    {
        var actor = ResolveActorForTrack(actorTrack);
        if (actor == null)
            return null;

        return _brio.CaptureKeyframe(actor, frame, note);
    }

    public BrioPoseKeyframe? CaptureDynamicAnimForTrack(ActorTrack actorTrack, int frame, string note = "")
    {
        var actor = ResolveActorForTrack(actorTrack);
        if (actor == null)
            return null;

        return _brio.CaptureDynamicAnimationKeyframe(actor, frame, note);
    }

    public void GenerateOrbitTemplate(float degrees, int totalFrames, int keyframeCount = 5)
    {
        var current = CaptureCurrentCamera(0);
        if (current == null)
            return;

        var track = _config.CurrentTrack;
        track.Keyframes.Clear();

        Vector3 center = TryGetTrackingTargetPosition(out var targetPos) ? targetPos : current.LookAt;
        Vector3 offset = current.Position - center;
        float radius = new Vector2(offset.X, offset.Z).Length();
        if (radius < 0.2f) radius = 2.5f;
        float startAngle = MathF.Atan2(offset.Z, offset.X);
        float height = offset.Y;
        float totalRad = degrees * (MathF.PI / 180f);

        keyframeCount = Math.Clamp(keyframeCount, 3, 16);
        for (int i = 0; i < keyframeCount; i++)
        {
            float t = i / (float)(keyframeCount - 1);
            float ang = startAngle + totalRad * t;
            var pos = center + new Vector3(MathF.Cos(ang) * radius, height, MathF.Sin(ang) * radius);
            track.Keyframes.Add(new CameraKeyframe
            {
                Frame = (int)MathF.Round(totalFrames * t),
                Position = pos,
                LookAt = center,
                RollDegrees = current.RollDegrees,
                FoVRadians = current.FoVRadians,
                Easing = EasingType.Linear,
                Note = $"环绕 {i + 1}/{keyframeCount}",
            });
        }

        track.CameraTrackEnabled = true;
        track.UseCatmullRomPath = true;
        track.SortKeyframes();
        CurrentFrame = 0;
    }

    public void GenerateDollyZoomTemplate(int totalFrames, float zoomFactor = 0.45f)
    {
        var current = CaptureCurrentCamera(0);
        if (current == null)
            return;

        var track = _config.CurrentTrack;
        track.Keyframes.Clear();

        Vector3 target = TryGetTrackingTargetPosition(out var targetPos) ? targetPos : current.LookAt;
        Vector3 dir = current.Position - target;
        float dist0 = dir.Length();
        if (dist0 < 0.2f)
        {
            dir = new Vector3(0, 0, 2.5f);
            dist0 = 2.5f;
        }
        Vector3 dirNorm = Vector3.Normalize(dir);

        float fov0 = Math.Clamp(current.FoVRadians, 0.2f, 1.8f);
        float fov1 = Math.Clamp(fov0 * zoomFactor, 0.12f, 1.7f);
        float dist1 = dist0 * (MathF.Tan(fov0 * 0.5f) / MathF.Tan(fov1 * 0.5f));
        dist1 = Math.Clamp(dist1, 0.5f, 35f);

        track.Keyframes.Add(new CameraKeyframe
        {
            Frame = 0,
            Position = current.Position,
            LookAt = target,
            RollDegrees = current.RollDegrees,
            FoVRadians = fov0,
            Easing = EasingType.EaseInOut,
            Note = "希区柯克-起",
        });

        track.Keyframes.Add(new CameraKeyframe
        {
            Frame = Math.Max(10, totalFrames),
            Position = target + dirNorm * dist1,
            LookAt = target,
            RollDegrees = current.RollDegrees,
            FoVRadians = fov1,
            Easing = EasingType.EaseInOut,
            Note = "希区柯克-终",
        });

        track.CameraTrackEnabled = true;
        track.UseCatmullRomPath = false;
        track.SortKeyframes();
        CurrentFrame = 0;
    }

    public void GeneratePushInTemplate(int totalFrames, float moveRatio = 0.5f)
    {
        var current = CaptureCurrentCamera(0);
        if (current == null)
            return;

        var track = _config.CurrentTrack;
        track.Keyframes.Clear();

        Vector3 target = TryGetTrackingTargetPosition(out var targetPos) ? targetPos : current.LookAt;
        Vector3 endPos = Vector3.Lerp(current.Position, target, Math.Clamp(moveRatio, -1.5f, 0.85f));

        track.Keyframes.Add(new CameraKeyframe
        {
            Frame = 0,
            Position = current.Position,
            LookAt = target,
            RollDegrees = current.RollDegrees,
            FoVRadians = current.FoVRadians,
            Easing = EasingType.EaseInOut,
            Note = "推拉-起",
        });

        track.Keyframes.Add(new CameraKeyframe
        {
            Frame = Math.Max(10, totalFrames),
            Position = endPos,
            LookAt = target,
            RollDegrees = current.RollDegrees,
            FoVRadians = current.FoVRadians,
            Easing = EasingType.EaseInOut,
            Note = "推拉-终",
        });

        track.CameraTrackEnabled = true;
        track.SortKeyframes();
        CurrentFrame = 0;
    }

    private void OnCameraUpdate(GameCamera* camera)
    {
        _cameraUpdateHook!.Original(camera);

        if (!_clientState.IsGPosing || camera == null)
            return;

        var mgr = CameraManager.Instance();
        if (mgr == null || mgr->GetActiveCamera() != camera)
            return;

        var track = _config.CurrentTrack;

        // 非播放/倒计时状态下，一旦检测到用户在游戏画面内挪动视角/滚轮/WASD，立刻自动释放镜头控制权，绝不卡死
        if (IsPreviewLocked && State != PlaybackState.Playing && State != PlaybackState.Countdown)
        {
            bool hasCamDelta =
                MathF.Abs(camera->InputDeltaH) > 0.0005f ||
                MathF.Abs(camera->InputDeltaV) > 0.0005f ||
                MathF.Abs(camera->InputDeltaHAdjusted) > 0.0005f ||
                MathF.Abs(camera->InputDeltaVAdjusted) > 0.0005f;

            var io = ImGui.GetIO();
            bool hasMouseCamMove = !io.WantCaptureMouse &&
                (ImGui.IsMouseDragging(ImGuiMouseButton.Right, 2f) ||
                 ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4f) ||
                 MathF.Abs(io.MouseWheel) > 0.01f);

            bool hasKeyCamMove = !io.WantCaptureKeyboard &&
                (ImGui.IsKeyDown(ImGuiKey.W) ||
                 ImGui.IsKeyDown(ImGuiKey.A) ||
                 ImGui.IsKeyDown(ImGuiKey.S) ||
                 ImGui.IsKeyDown(ImGuiKey.D));

            if (hasCamDelta || hasMouseCamMove || hasKeyCamMove)
            {
                IsPreviewLocked = false;
                State = PlaybackState.Idle;
                StatusText = "GPose 就绪（已自动释放镜头）";
                return;
            }
        }

        bool controlByTimeline = (State == PlaybackState.Playing || State == PlaybackState.Countdown || State == PlaybackState.Paused || IsPreviewLocked)
                                 && track.CameraTrackEnabled
                                 && track.Keyframes.Count > 0;

        if (!controlByTimeline && !LiveEffectsOnly)
            return;

        Vector3 pos;
        Vector3 lookAt;
        float rollDeg;
        float fov;
        float effectTimeSec;

        if (controlByTimeline)
        {
            EvaluateTrackAtFrame(track, CurrentFrame, out pos, out lookAt, out rollDeg, out fov);
            float fps = Math.Clamp(track.Fps, 1f, 240f);
            effectTimeSec = CurrentFrame / fps;
        }
        else
        {
            pos = camera->SceneCamera.Position;
            lookAt = camera->SceneCamera.LookAtVector;
            rollDeg = ExtractRollDegrees(pos, lookAt, camera->SceneCamera.Vector_1);
            fov = camera->FoV > 0.01f ? camera->FoV : 0.78f;
            effectTimeSec = (float)_clock.Elapsed.TotalSeconds;
        }

        if (track.Tracking.Enabled && TryGetTrackingTargetPosition(out var targetPos))
        {
            if (!_hasSmoothedTrack || track.Tracking.Smoothness <= 0.001f || State != PlaybackState.Playing)
            {
                _smoothedTrackPos = targetPos;
                _hasSmoothedTrack = true;
            }
            else
            {
                float alpha = 1f - MathF.Exp(-(1f / 60f) / Math.Max(0.01f, track.Tracking.Smoothness));
                _smoothedTrackPos = Vector3.Lerp(_smoothedTrackPos, targetPos, Math.Clamp(alpha, 0.01f, 1f));
            }
            lookAt = _smoothedTrackPos;
        }

        if (track.ZoomEffect.PulseEnabled)
        {
            float ampRad = track.ZoomEffect.PulseAmplitudeDeg * (MathF.PI / 180f);
            fov += MathF.Sin(effectTimeSec * track.ZoomEffect.PulseFrequency * MathF.Tau) * ampRad;
        }

        if (track.Shake.Enabled)
        {
            ApplyCameraShake(track.Shake, effectTimeSec, ref pos, ref lookAt, ref rollDeg);
        }

        fov = Math.Clamp(fov, 0.08f, 2.3f);
        var up = BuildUpVector(pos, lookAt, rollDeg);

        camera->SceneCamera.Position = pos;
        camera->SceneCamera.LookAtVector = lookAt;
        camera->SceneCamera.Vector_1 = up;
        camera->FoV = fov;
        camera->SceneCamera.ViewMatrix = Matrix4x4.CreateLookAt(pos, lookAt, up);

        if (camera->SceneCamera.RenderCamera != null)
        {
            camera->SceneCamera.RenderCamera->FoV = fov;
            camera->SceneCamera.RenderCamera->FoV_2 = fov;
        }

        camera->SceneCamera.UpdateRender();
    }

    private static void EvaluateTrackAtFrame(
        CameraTrack track,
        float frame,
        out Vector3 pos,
        out Vector3 lookAt,
        out float rollDeg,
        out float fov)
    {
        var kfs = track.Keyframes;
        if (kfs.Count == 1 || frame <= kfs[0].Frame)
        {
            pos = kfs[0].Position;
            lookAt = kfs[0].LookAt;
            rollDeg = kfs[0].RollDegrees;
            fov = kfs[0].FoVRadians;
            return;
        }

        if (frame >= kfs[^1].Frame)
        {
            var last = kfs[^1];
            pos = last.Position;
            lookAt = last.LookAt;
            rollDeg = last.RollDegrees;
            fov = last.FoVRadians;
            return;
        }

        int idx = 0;
        for (int i = 0; i < kfs.Count - 1; i++)
        {
            if (frame >= kfs[i].Frame && frame <= kfs[i + 1].Frame)
            {
                idx = i;
                break;
            }
        }

        var k1 = kfs[idx];
        var k2 = kfs[idx + 1];
        float span = Math.Max(0.0001f, k2.Frame - k1.Frame);
        float t = Math.Clamp((frame - k1.Frame) / span, 0f, 1f);
        float u = ApplyEasing(t, k1.Easing);

        if (track.UseCatmullRomPath && kfs.Count >= 3)
        {
            var k0 = kfs[Math.Max(0, idx - 1)];
            var k3 = kfs[Math.Min(kfs.Count - 1, idx + 2)];
            pos = CatmullRom(k0.Position, k1.Position, k2.Position, k3.Position, u);
            lookAt = CatmullRom(k0.LookAt, k1.LookAt, k2.LookAt, k3.LookAt, u);
        }
        else
        {
            pos = Vector3.Lerp(k1.Position, k2.Position, u);
            lookAt = Vector3.Lerp(k1.LookAt, k2.LookAt, u);
        }

        rollDeg = LerpAngleDeg(k1.RollDegrees, k2.RollDegrees, u);
        fov = k1.FoVRadians + (k2.FoVRadians - k1.FoVRadians) * u;
    }

    private bool TryGetTrackingTargetPosition(out Vector3 targetPos)
    {
        var tracking = _config.CurrentTrack.Tracking;
        switch (tracking.Source)
        {
            case TrackingSource.GPoseTarget:
                var gTarget = _targetManager.GPoseTarget ?? _targetManager.Target ?? _objectTable.LocalPlayer;
                if (gTarget != null)
                {
                    targetPos = gTarget.Position + tracking.Offset;
                    return true;
                }
                break;

            case TrackingSource.LocalPlayer:
                var lp = _objectTable.LocalPlayer;
                if (lp != null)
                {
                    targetPos = lp.Position + tracking.Offset;
                    return true;
                }
                break;

            case TrackingSource.FixedPoint:
                targetPos = tracking.FixedTargetPoint + tracking.Offset;
                return true;
        }

        targetPos = Vector3.Zero;
        return false;
    }

    private static void ApplyCameraShake(ShakeSettings shake, float timeSec, ref Vector3 pos, ref Vector3 lookAt, ref float rollDeg)
    {
        float f = Math.Max(0.05f, shake.Frequency);
        float s = shake.Seed * 1.37f;

        float nx = MultiSine(timeSec * f, s + 0.1f);
        float ny = MultiSine(timeSec * f, s + 17.3f);
        float nz = MultiSine(timeSec * f, s + 31.7f);
        float nr = MultiSine(timeSec * f * 0.85f, s + 53.9f);

        Vector3 forward = lookAt - pos;
        float dist = forward.Length();
        if (dist < 0.001f) return;
        forward /= dist;

        Vector3 worldUp = MathF.Abs(Vector3.Dot(forward, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, worldUp));
        Vector3 up = Vector3.Normalize(Vector3.Cross(right, forward));

        Vector3 posDelta = (right * nx + up * ny + forward * (nz * 0.4f)) * shake.PositionAmplitude;
        pos += posDelta;

        float rotAmpRad = shake.RotationAmplitudeDeg * (MathF.PI / 180f);
        lookAt += (right * (nx * 0.7f) + up * (ny * 0.7f)) * (dist * MathF.Tan(rotAmpRad));
        rollDeg += nr * shake.RotationAmplitudeDeg;
    }

    private static float MultiSine(float t, float phase)
    {
        return (MathF.Sin(t * MathF.Tau + phase) * 0.55f
              + MathF.Sin(t * MathF.Tau * 2.17f + phase * 1.7f) * 0.30f
              + MathF.Sin(t * MathF.Tau * 3.73f + phase * 2.9f) * 0.15f);
    }

    internal static float ApplyEasing(float t, EasingType easing) => easing switch
    {
        EasingType.Linear => t,
        EasingType.EaseInOut => t * t * (3f - 2f * t),
        EasingType.EaseIn => t * t,
        EasingType.EaseOut => 1f - (1f - t) * (1f - t),
        EasingType.CubicInOut => t < 0.5f ? 4f * t * t * t : 1f - MathF.Pow(-2f * t + 2f, 3f) * 0.5f,
        _ => t,
    };

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    private static float LerpAngleDeg(float a, float b, float t)
    {
        float diff = ((b - a + 180f) % 360f + 360f) % 360f - 180f;
        return a + diff * t;
    }

    private static float ExtractRollDegrees(Vector3 pos, Vector3 lookAt, Vector3 up)
    {
        Vector3 forward = lookAt - pos;
        if (forward.LengthSquared() < 1e-6f || up.LengthSquared() < 1e-6f)
            return 0f;

        forward = Vector3.Normalize(forward);
        Vector3 worldUp = MathF.Abs(Vector3.Dot(forward, Vector3.UnitY)) > 0.995f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 baseRight = Vector3.Normalize(Vector3.Cross(forward, worldUp));
        Vector3 baseUp = Vector3.Normalize(Vector3.Cross(baseRight, forward));

        Vector3 upProj = up - forward * Vector3.Dot(up, forward);
        if (upProj.LengthSquared() < 1e-6f)
            return 0f;

        upProj = Vector3.Normalize(upProj);
        float rollRad = MathF.Atan2(Vector3.Dot(upProj, baseRight), Vector3.Dot(upProj, baseUp));
        return rollRad * (180f / MathF.PI);
    }

    private static Vector3 BuildUpVector(Vector3 pos, Vector3 lookAt, float rollDegrees)
    {
        Vector3 forward = lookAt - pos;
        if (forward.LengthSquared() < 1e-6f)
            return Vector3.UnitY;

        forward = Vector3.Normalize(forward);
        Vector3 worldUp = MathF.Abs(Vector3.Dot(forward, Vector3.UnitY)) > 0.995f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 baseRight = Vector3.Normalize(Vector3.Cross(forward, worldUp));
        Vector3 baseUp = Vector3.Normalize(Vector3.Cross(baseRight, forward));

        float rollRad = rollDegrees * (MathF.PI / 180f);
        return Vector3.Normalize(baseUp * MathF.Cos(rollRad) + baseRight * MathF.Sin(rollRad));
    }

    public void Dispose()
    {
        _cameraUpdateHook?.Dispose();
        _cameraUpdateHook = null;
    }
}
