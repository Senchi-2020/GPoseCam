using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace GPoseCam;

public sealed class Plugin : IDalamudPlugin
{
    private const string MainCommand = "/gposecam";
    private const string ShortCommand = "/gcam";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IChatGui _chatGui;

    public Configuration Config { get; }
    private readonly BrioBridge _brio;
    private readonly CameraEngine _engine;
    private readonly PresetStorage _storage;
    private readonly WindowSystem _windowSystem = new("GPoseCam");
    private readonly MainWindow _mainWindow;

    private bool _wasInGPose;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IGameInteropProvider interop,
        IClientState clientState,
        IDataManager dataManager,
        ITargetManager targetManager,
        IObjectTable objectTable,
        IChatGui chatGui,
        IPluginLog pluginLog)
    {
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;
        _chatGui = chatGui;

        Config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.CurrentTrack.EnsureActorTracksInitialized();
        SaveConfig();

        _storage = new PresetStorage(_pluginInterface.GetPluginConfigDirectory());
        _brio = new BrioBridge(pluginInterface, dataManager, pluginLog);
        _engine = new CameraEngine(Config, interop, clientState, targetManager, objectTable, pluginLog, _brio);
        _mainWindow = new MainWindow(this, Config, _engine, _storage, clientState);
        _windowSystem.AddWindow(_mainWindow);

        _wasInGPose = _clientState.IsGPosing;
        if (_wasInGPose && Config.AutoOpenOnEnterGPose)
            _mainWindow.IsOpen = true;

        var cmdInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "打开/关闭 GPoseCam 运镜悬浮窗；支持 add / addpose / addanim / play / pause / stop / frame <N>",
        };
        _commandManager.AddHandler(MainCommand, cmdInfo);
        _commandManager.AddHandler(ShortCommand, cmdInfo);

        _pluginInterface.UiBuilder.DisableGposeUiHide = true;
        _pluginInterface.UiBuilder.Draw += DrawUI;
        _pluginInterface.UiBuilder.OpenConfigUi += ToggleMainWindow;
        _pluginInterface.UiBuilder.OpenMainUi += ToggleMainWindow;
        _framework.Update += OnFrameworkUpdate;
    }

    public void SaveConfig()
    {
        _pluginInterface.SavePluginConfig(Config);
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        bool inGPose = _clientState.IsGPosing;
        if (inGPose != _wasInGPose)
        {
            _wasInGPose = inGPose;
            if (inGPose && Config.AutoOpenOnEnterGPose)
                _mainWindow.IsOpen = true;
            else if (!inGPose && Config.AutoCloseOnExitGPose)
                _mainWindow.IsOpen = false;
        }

        _engine.OnFrameworkUpdate();
    }

    private void DrawUI()
    {
        if (_engine.ShouldHideUiNow)
        {
            if (_engine.State == PlaybackState.Countdown)
                DrawCountdownBadge();
            return;
        }

        _windowSystem.Draw();
    }

    private void DrawCountdownBadge()
    {
        var flags = ImGuiWindowFlags.NoDecoration
                  | ImGuiWindowFlags.AlwaysAutoResize
                  | ImGuiWindowFlags.NoSavedSettings
                  | ImGuiWindowFlags.NoFocusOnAppearing
                  | ImGuiWindowFlags.NoNav
                  | ImGuiWindowFlags.NoInputs;

        ImGui.SetNextWindowPos(new Vector2(24, 24), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0.55f);
        if (ImGui.Begin("##GPoseCamCountdown", flags))
        {
            ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), $"即将开拍: {_engine.CountdownRemaining:0.0}s");
        }
        ImGui.End();
    }

    private void ToggleMainWindow()
    {
        _mainWindow.IsOpen = !_mainWindow.IsOpen;
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            ToggleMainWindow();
            return;
        }

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sub = parts[0].ToLowerInvariant();
        var track = Config.CurrentTrack;
        track.EnsureActorTracksInitialized();

        switch (sub)
        {
            case "add":
                int step = Math.Max(1, (int)MathF.Round(track.Fps));
                int nextFrame = track.Keyframes.Count == 0 ? 0 : track.CameraTotalFrames + step;
                var kf = _engine.CaptureCurrentCamera(nextFrame, $"关键帧 {track.Keyframes.Count + 1}");
                if (kf != null)
                {
                    track.Keyframes.Add(kf);
                    track.SortKeyframes();
                    _engine.IsPreviewLocked = false;
                    SaveConfig();
                    _chatGui.Print($"[GPoseCam] 已添加镜头关键帧（第 {kf.Frame} 帧，共 {track.Keyframes.Count} 个）");
                }
                break;

            case "addpose":
                var poseAt = _mainWindow.GetActiveActorTrack(track);
                int targetFrame = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
                var bk = _engine.CaptureStaticPoseForTrack(poseAt, targetFrame, $"{poseAt.Keyframes.Count + 1}");
                if (bk != null)
                {
                    int exist = poseAt.Keyframes.FindIndex(k => k.Frame == targetFrame);
                    if (exist >= 0)
                    {
                        bk.Note = poseAt.Keyframes[exist].Note;
                        bk.Easing = poseAt.Keyframes[exist].Easing;
                        poseAt.Keyframes[exist] = bk;
                    }
                    else
                    {
                        poseAt.Keyframes.Add(bk);
                    }
                    poseAt.SortKeyframes();
                    _brio.ResetAppliedState(poseAt);
                    SaveConfig();
                    _chatGui.Print($"[GPoseCam] 已记录 [{poseAt.TrackName}] 静态姿势（第 {bk.Frame} 帧，共 {poseAt.Keyframes.Count} 个）");
                }
                else
                {
                    _chatGui.Print($"[GPoseCam] 记录静态姿势失败：请确认已进入 GPose、[{poseAt.TrackName}] 目标存在且 Brio 正在运行");
                }
                break;

            case "addanim":
                var animAt = _mainWindow.GetActiveActorTrack(track);
                int animFrame = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
                var ak = _engine.CaptureDynamicAnimForTrack(animAt, animFrame);
                if (ak != null)
                {
                    int exist = animAt.Keyframes.FindIndex(k => k.Frame == animFrame);
                    if (exist >= 0)
                    {
                        if (animAt.Keyframes[exist].Kind == ActorFrameKind.DynamicAnimation && !string.IsNullOrWhiteSpace(animAt.Keyframes[exist].Note))
                            ak.Note = animAt.Keyframes[exist].Note;
                        ak.Easing = animAt.Keyframes[exist].Easing;
                        animAt.Keyframes[exist] = ak;
                    }
                    else
                    {
                        animAt.Keyframes.Add(ak);
                    }
                    animAt.SortKeyframes();
                    _brio.ResetAppliedState(animAt);
                    SaveConfig();
                    _chatGui.Print($"[GPoseCam] 已记录 [{animAt.TrackName}] 动态动作 {ak.Note} (ID:{ak.AnimationId}, {ak.AnimationSpeed:0.00}x) @ 第 {ak.Frame} 帧");
                }
                else
                {
                    _chatGui.Print($"[GPoseCam] 记录动态动作失败：请确认已进入 GPose 且 [{animAt.TrackName}] 目标存在");
                }
                break;

            case "play":
                _engine.Play(useCountdown: true, hideUi: Config.CurrentTrack.HideUiDuringPlayback);
                break;

            case "pause":
                _engine.Pause();
                break;

            case "stop":
                _engine.Stop();
                _chatGui.Print("[GPoseCam] 已停止运镜播放");
                break;

            case "frame" when parts.Length >= 2 && float.TryParse(parts[1], out var f):
                _engine.SeekFrame(f, lockPreview: true);
                break;

            default:
                _chatGui.Print("[GPoseCam] 可用指令：/gcam (开关窗口), add, addpose, addanim, play, pause, stop, frame <帧号>");
                break;
        }
    }

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        _pluginInterface.UiBuilder.Draw -= DrawUI;
        _pluginInterface.UiBuilder.OpenConfigUi -= ToggleMainWindow;
        _pluginInterface.UiBuilder.OpenMainUi -= ToggleMainWindow;

        _commandManager.RemoveHandler(MainCommand);
        _commandManager.RemoveHandler(ShortCommand);
        _windowSystem.RemoveAllWindows();
        _engine.Dispose();
    }
}
