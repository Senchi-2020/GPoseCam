using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Configuration;

namespace GPoseCam;

public enum EasingType
{
    Linear = 0,
    EaseInOut = 1,
    EaseIn = 2,
    EaseOut = 3,
    CubicInOut = 4,
}

public enum TrackingSource
{
    GPoseTarget = 0,
    LocalPlayer = 1,
    FixedPoint = 2,
}

public enum ActorFrameKind
{
    StaticPose = 0,
    DynamicAnimation = 1,
}

[Serializable]
public class CameraKeyframe
{
    public int Frame { get; set; } = 0;
    public Vector3 Position { get; set; }
    public Vector3 LookAt { get; set; }
    public float RollDegrees { get; set; } = 0f;
    public float FoVRadians { get; set; } = 0.78f;
    public EasingType Easing { get; set; } = EasingType.EaseInOut;
    public string Note { get; set; } = string.Empty;
}

[Serializable]
public class BrioPoseKeyframe
{
    public int Frame { get; set; } = 0;
    public ActorFrameKind Kind { get; set; } = ActorFrameKind.StaticPose;
    public string PoseJson { get; set; } = string.Empty;

    // 动态动作（场景 A：读取/切换游戏角色 ActionTimeline 与倍速）
    public ushort AnimationId { get; set; } = 0;
    public ushort LipsOverrideId { get; set; } = 0;
    public float AnimationSpeed { get; set; } = 1.0f;
    public string AnimationName { get; set; } = string.Empty;

    // 模型位移 / 旋转 / 缩放（静态与动态帧均支持平滑插值）
    public bool HasTransform { get; set; } = false;
    public Vector3 ModelPosition { get; set; }
    public Quaternion ModelRotation { get; set; } = Quaternion.Identity;
    public Vector3 ModelScale { get; set; } = Vector3.One;
    public EasingType Easing { get; set; } = EasingType.EaseInOut;
    public string Note { get; set; } = string.Empty;
}

[Serializable]
public class BrioTrackSettings
{
    public bool Enabled { get; set; } = true;
    public bool ApplyPose { get; set; } = true;
    public bool InterpolateTransform { get; set; } = true;
    public bool AutoFreezeOnPlay { get; set; } = false;
}

[Serializable]
public class TrackingSettings
{
    public bool Enabled { get; set; } = false;
    public TrackingSource Source { get; set; } = TrackingSource.GPoseTarget;
    public Vector3 Offset { get; set; } = new Vector3(0f, 1.35f, 0f);
    public Vector3 FixedTargetPoint { get; set; } = Vector3.Zero;
    public float Smoothness { get; set; } = 0.12f;
}

[Serializable]
public class ShakeSettings
{
    public bool Enabled { get; set; } = false;
    public float PositionAmplitude { get; set; } = 0.025f;
    public float RotationAmplitudeDeg { get; set; } = 0.35f;
    public float Frequency { get; set; } = 1.6f;
    public int Seed { get; set; } = 42;
}

[Serializable]
public class ZoomEffectSettings
{
    public bool PulseEnabled { get; set; } = false;
    public float PulseAmplitudeDeg { get; set; } = 3.0f;
    public float PulseFrequency { get; set; } = 0.5f;
}

[Serializable]
public class CameraTrack
{
    public string Name { get; set; } = "未命名运镜";
    public float Fps { get; set; } = 12f;
    public bool Loop { get; set; } = false;
    public float CountdownSeconds { get; set; } = 3f;
    public bool HideUiDuringPlayback { get; set; } = true;
    public bool UseCatmullRomPath { get; set; } = true;
    public bool CameraTrackEnabled { get; set; } = true;
    public int TimelineLengthFrames { get; set; } = 72;
    public List<CameraKeyframe> Keyframes { get; set; } = new();
    public List<BrioPoseKeyframe> BrioKeyframes { get; set; } = new();
    public BrioTrackSettings Brio { get; set; } = new();
    public TrackingSettings Tracking { get; set; } = new();
    public ShakeSettings Shake { get; set; } = new();
    public ZoomEffectSettings ZoomEffect { get; set; } = new();

    public int CameraTotalFrames => Keyframes.Count == 0 ? 0 : Keyframes.Max(k => k.Frame);
    public int BrioTotalFrames => BrioKeyframes.Count == 0 ? 0 : BrioKeyframes.Max(k => k.Frame);
    public int TotalFrames => Math.Max(CameraTotalFrames, BrioTotalFrames);
    public int EffectiveTimelineLength => Math.Max(Math.Max(24, TimelineLengthFrames), TotalFrames + 12);

    public void SortKeyframes()
    {
        Keyframes.Sort((a, b) => a.Frame.CompareTo(b.Frame));
        BrioKeyframes.Sort((a, b) => a.Frame.CompareTo(b.Frame));
    }
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;
    public bool AutoOpenOnEnterGPose { get; set; } = true;
    public bool AutoCloseOnExitGPose { get; set; } = true;
    public CameraTrack CurrentTrack { get; set; } = new();
}
