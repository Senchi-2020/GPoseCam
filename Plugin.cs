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
    private readonly IChatGui _chatGui;

    public Configuration Config { get; }
    private readonly BrioBridge _brio;
    private readonly CameraEngine _engine;
    private readonly PresetStorage _storage;
    private readonly WindowSystem _windowSystem = new("GPoseCam");
    private readonly MainWindow _mainWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IGameInteropProvider interop,
        IClientState clientState,
        ITargetManager targetManager,
        IObjectTable objectTable,
        IChatGui chatGui,
        IPluginLog pluginLog)
    {
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _chatGui = chatGui;

        Config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        _storage = new PresetStorage(_pluginInterface.GetPluginConfigDirectory());
        _brio = new BrioBridge(pluginInterface, pluginLog);
        _engine = new CameraEngine(Config, interop, clientState, targetManager, objectTable, pluginLog, _brio);
        _mainWindow = new MainWindow(this, Config, _engine, _storage, clientState);
        _windowSystem.AddWindow(_mainWindow);

        var cmdInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "打开/关闭 GPoseCam 运镜悬浮窗；支持 add / addpose / play / pause / stop / frame <N>",
        };
        _commandManager.AddHandler(MainCommand, cmdInfo);
        _commandManager.AddHandler(ShortCommand, cmdInfo);

        // 卫月默认在 GPose 中隐藏插件 UI，本插件就是给 GPose 用的，必须关闭该行为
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
        _engine.OnFrameworkUpdate();
    }

    private void DrawUI()
    {
        // 倒计时期间显示一个极简小角标，正式开拍后彻底隐藏所有插件 UI 方便录屏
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

        switch (sub)
        {
            case "add":
                var track = Config.CurrentTrack;
                int nextFrame = track.Keyframes.Count == 0 ? 0 : track.CameraTotalFrames + 60;
                var kf = _engine.CaptureCurrentCamera(nextFrame, $"关键帧 {track.Keyframes.Count + 1}");
                if (kf != null)
                {
                    track.Keyframes.Add(kf);
                    track.SortKeyframes();
                    SaveConfig();
                    _chatGui.Print($"[GPoseCam] 已添加镜头关键帧（第 {kf.Frame} 帧，共 {track.Keyframes.Count} 个）");
                }
                break;

            case "addpose":
                var poseTrack = Config.CurrentTrack;
                int targetFrame = Math.Max(0, (int)MathF.Round(_engine.CurrentFrame));
                var bk = _engine.CaptureBrioKeyframe(targetFrame, $"{poseTrack.BrioKeyframes.Count + 1}");
                if (bk != null)
                {
                    int exist = poseTrack.BrioKeyframes.FindIndex(k => k.Frame == targetFrame);
                    if (exist >= 0)
                    {
                        bk.Note = poseTrack.BrioKeyframes[exist].Note;
                        bk.Easing = poseTrack.BrioKeyframes[exist].Easing;
                        poseTrack.BrioKeyframes[exist] = bk;
                    }
                    else
                    {
                        poseTrack.BrioKeyframes.Add(bk);
                    }
                    poseTrack.SortKeyframes();
                    _brio.ResetAppliedState();
                    SaveConfig();
                    _chatGui.Print($"[GPoseCam] 已记录 Brio 姿势关键帧（第 {bk.Frame} 帧，共 {poseTrack.BrioKeyframes.Count} 个）");
                }
                else
                {
                    _chatGui.Print("[GPoseCam] 记录 Brio 姿势失败：请确认已进入 GPose、已选中目标且 Brio 正在运行");
                }
                break;

            case "play":
                _engine.Play(useCountdown: true);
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
                _chatGui.Print("[GPoseCam] 可用指令：/gcam (开关窗口), add, addpose, play, pause, stop, frame <帧号>");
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
