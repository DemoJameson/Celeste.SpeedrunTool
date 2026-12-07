using Celeste.Mod.SpeedrunTool.Message;
using Celeste.Mod.SpeedrunTool.Other;
using Celeste.Mod.SpeedrunTool.RoomTimer;
using Celeste.Mod.SpeedrunTool.SaveLoad;
using Microsoft.Xna.Framework.Input;
using System.Collections.Generic;
using System.Text;

namespace Celeste.Mod.SpeedrunTool;

#if DEBUG
[SettingName(DialogIds.SpeedrunTool_DEBUG)]
#else
[SettingName(DialogIds.SpeedrunTool)]
#endif
public class SpeedrunToolSettings : EverestModuleSettings {
    public static SpeedrunToolSettings Instance { get; private set; }

    public SpeedrunToolSettings() {
        Instance = this;
    }

    public void OnLoadSettings() {
        ApplyPreCloneMode();
        MigrateLegacySceneSwitchSetting();
        MigrateSaveInLuaCutsceneSetting();

        LogForDiagnostics();
    }

    /// <summary>
    /// Up to v3.27.22 the release build never showed AutoClearStateOnSceneSwitch in the mod menu,
    /// so a stored <c>true</c> can only be the legacy default rather than an explicit choice.
    /// v3.28.0 flips it once to the new default (states survive chapter changes); players who
    /// really want the old behaviour can turn the now-visible Legacy option back on.
    /// </summary>
    private void MigrateLegacySceneSwitchSetting() {
        if (SceneSwitchDefaultMigrated) {
            return;
        }

        SceneSwitchDefaultMigrated = true;
        if (AutoClearStateOnSceneSwitch) {
            AutoClearStateOnSceneSwitch = false;
            try {
                SpeedrunToolModule.Instance?.SaveSettings();
            }
            catch (Exception exception) {
                Logger.Warn("SpeedrunTool/Settings", $"Failed to persist the AutoClearStateOnSceneSwitch migration: {exception.Message}");
            }
        }
    }

    private void MigrateSaveInLuaCutsceneSetting() {
        if (!SaveInLuaCutscene) {
            return;
        }

        AllowUnsafeLuaSavestates = true;
        SaveInLuaCutscene = false;
        try {
            SpeedrunToolModule.Instance?.SaveSettings();
        }
        catch (Exception exception) {
            Logger.Warn("SpeedrunTool/Settings", $"Failed to persist the SaveInLuaCutscene migration: {exception.Message}");
        }
    }

    /// <summary>
    /// Pre-cloning keeps a second copy of the saved entity graph alive so that loading is
    /// faster, at the cost of some extra memory. It is On by default; set it to Off to trade
    /// load speed for maximum memory savings.
    /// </summary>
    public PreCloneMode PreCloneMode { get; set; } = PreCloneMode.On;

    /// <summary>
    /// Run a throwaway save+clear on the loading screen the first time a level starts, so the
    /// first real save does not pay the one-off JIT cost. Hidden option (default on); set false
    /// in the settings YAML if the extra loading time is not wanted.
    /// </summary>
    public bool WarmUpFirstSave { get; set; } = true;

    public void ApplyPreCloneMode() {
        StateManager.PreCloneEnabled = PreCloneMode != PreCloneMode.Off;
    }

    private void LogForDiagnostics() {
        StringBuilder sb = new();
        sb.Append("GC Settings:");
        sb.Append($"\n - {nameof(GcAfterClearState)}: {GcAfterClearState}");
        sb.Append($"\n - {nameof(PreCloneMode)}: {PreCloneMode} (effective: {StateManager.PreCloneEnabled})");
        sb.Append($"\n - {nameof(ShowProgress)}: {ShowProgress}");
        Logger.Info("SpeedrunTool", sb.ToString());
        // log it in LogLevel.Info, so we know more to diagnose when user gives us a log.txt
    }

    public bool Enabled { get; set; } = true;

    #region RoomTimer

    public RoomTimerType RoomTimerType { get; set; } = RoomTimerType.Off;
    public int NumberOfRooms { get; set; } = 1;
    public EndPoint.SpriteStyle EndPointStyle { get; set; } = EndPoint.SpriteStyle.Flag;
    public bool TimeSummitFlag { get; set; } = true;
    public bool TimeHeartCassette { get; set; } = true;
    public bool AutoResetRoomTimer { get; set; } = true;
    public bool DisplayRoomGold { get; set; } = true;
    public RoomTimerExportType RoomTimerExportType { get; set; } = RoomTimerExportType.Clipboard;

    #endregion

    #region State

    public bool AutoLoadStateAfterDeath { get; set; } = false;
    public bool AutoClearStateOnScreenTransition { get; set; } = false;
    /// <summary>
    /// Legacy conservative mode: when leaving a chapter (or entering a Level of another area), clear
    /// the savestates that belong to the old area. Off by default: states survive chapter changes and
    /// loading one automatically re-enters the chapter it was saved in.
    /// </summary>
    public bool AutoClearStateOnSceneSwitch { get; set; } = false;
    /// <summary>Internal marker for the one-time v3.28.0 migration of the legacy scene-switch setting.</summary>
    public bool SceneSwitchDefaultMigrated { get; set; } = false;
    /// <summary>
    /// 存档/读档后的冻结模式。属性名(即 settings.yaml 里的 key)保持不变以兼容已有设置文件；
    /// 枚举类型和 dialog key 已改名为 SaveLoad。
    /// </summary>
    public FreezeAfterSaveLoadStateType FreezeAfterLoadStateType { get; set; } = FreezeAfterSaveLoadStateType.On;
    /// <summary>
    /// SRT 自己触发的存/读档黑屏过场速度。默认 Fast(0.25s，原版是 0.5s)；调快可以缩短读档观感上的
    /// 等待，但过场越短，读档帧本身的停顿和随后的 GC 尖峰越容易露出来。影响 Black Fade 和 Area Wipe，
    /// 不影响固定时长的 Camera Fade。
    /// </summary>
    public ScreenWipeSpeedType ScreenWipeSpeed { get; set; } = ScreenWipeSpeedType.Fast;

    /// <summary>
    /// What plays after a save or load. <see cref="SaveLoadTransitionType.BlackFade"/> is SRT's own black
    /// fade (speed from <see cref="ScreenWipeSpeed"/>); <see cref="SaveLoadTransitionType.CameraFade"/> is
    /// the fixed camera transition that overlaps a same-room load (needs the post-load freeze) and
    /// falls back to Black Fade otherwise; <see cref="SaveLoadTransitionType.AreaWipe"/> keeps the area's
    /// own black screen wipe.
    /// </summary>
    public SaveLoadTransitionType SaveLoadTransition { get; set; } = SaveLoadTransitionType.BlackFade;

    public bool GcAfterClearState { get; set; } = true;
    /// <summary>
    /// Also restore time, deaths and the monotonic dash/jump/wall-jump counters. The serialized
    /// name is kept for existing settings files.
    /// </summary>
    public bool SaveTimeAndDeaths { get; set; } = false;
    public bool SaveExtendedVariants { get; set; } = true;

    public bool AllowUnsafeLuaSavestates { get; set; } = false;

    /// <summary>
    /// Migration-only legacy key. Older settings files used SaveInLuaCutscene for the same master
    /// switch; OnLoadSettings copies it to AllowUnsafeLuaSavestates and clears it once.
    /// </summary>
    public bool SaveInLuaCutscene { get; set; } = false;
    public bool NoMessageAfterSaveLoad { get; set; } = false;
    /// <summary>
    /// Draw the small progress overlay while a save, load or clear runs. Off by default: the overlay
    /// renders on the main thread that is already blocked, and its first frame copies the whole back
    /// buffer into a texture, so it costs frames and memory for feedback most runs do not need.
    /// The operation itself is unaffected; this only controls the overlay.
    /// </summary>
    public bool ShowProgress {
        get => showProgress;
        set {
            showProgress = value;
            if (!value) {
                // The overlay pools a full-screen snapshot (8-15 MB). Turning it off drops that
                // instead of keeping it resident until the mod unloads.
                BusyIndicator.ReleaseFrozenFrame();
            }
        }
    }

    private bool showProgress;
    public bool AllowStateDuringDeath { get; set; } = false;
    public bool ClearStateOnHotReload { get; set; } = true;

    #endregion

    #region DeathStatistics

    public bool DeathStatistics { get; set; } = false;
    public int MaxNumberOfDeathData { get; set; } = 2;

    public bool ShowDeathMark { get; set; } = true;
    public bool ShowDeathPlayback { get; set; } = true;

    #endregion

    #region MoreOptions
    public TeleportRoomCategory TeleportRoomCategory { get; set; } = TeleportRoomCategory.Any;
    public int RespawnSpeed { get; set; } = 1;
    public int RestartChapterSpeed { get; set; } = 1;
    public bool SkipRestartChapterScreenWipe { get; set; } = false;
    public bool AllowPauseDuringDeath { get; set; } = false;
    public bool MuteInBackground { get; set; } = false;
    public bool FixCoreRefillDashAfterTeleport { get; set; } = true;

    public bool EmoteModPULP { get; set; } = true;
    public PopupMessageStyle PopupMessageStyle { get; set; } = PopupMessageStyle.Tooltip;
    public SpeedrunType AreaCompleteEnableTimerType { get; set; } = SpeedrunType.Off;
    public bool Hotkeys { get; set; } = true;
    public bool UnlockCamera { get; set; } = true;

    #endregion

    #region HotkeyConfig

    public List<Keys> KeyboardToggleHotkeys { get; set; } = Hotkey.ToggleHotkeys.GetDefaultKeys();
    public List<Keys> KeyboardSaveState { get; set; } = Hotkey.SaveState.GetDefaultKeys();
    public List<Keys> KeyboardLoadState { get; set; } = Hotkey.LoadState.GetDefaultKeys();
    public List<Keys> KeyboardClearState { get; set; } = Hotkey.ClearState.GetDefaultKeys();
    public List<Keys> KeyboardClearAllState { get; set; } = Hotkey.ClearAllState.GetDefaultKeys();
    public List<Keys> KeyboardOpenDebugMap { get; set; } = Hotkey.OpenDebugMap.GetDefaultKeys();
    public List<Keys> KeyboardResetRoomTimerPb { get; set; } = Hotkey.ResetRoomTimerPb.GetDefaultKeys();
    public List<Keys> KeyboardSwitchRoomTimer { get; set; } = Hotkey.SwitchRoomTimer.GetDefaultKeys();
    public List<Keys> KeyboardIncreaseTimedRooms { get; set; } = Hotkey.IncreaseTimedRooms.GetDefaultKeys();
    public List<Keys> KeyboardDecreaseTimedRooms { get; set; } = Hotkey.DecreaseTimedRooms.GetDefaultKeys();
    public List<Keys> KeyboardSetEndPoint { get; set; } = Hotkey.SetEndPoint.GetDefaultKeys();
    public List<Keys> KeyboardSetAdditionalEndPoint { get; set; } = Hotkey.SetAdditionalEndPoint.GetDefaultKeys();
    public List<Keys> KeyboardCheckDeathStatistics { get; set; } = Hotkey.CheckDeathStatistics.GetDefaultKeys();
    public List<Keys> KeyboardTeleportToPreviousRoom { get; set; } = Hotkey.TeleportToPreviousRoom.GetDefaultKeys();
    public List<Keys> KeyboardTeleportToNextRoom { get; set; } = Hotkey.TeleportToNextRoom.GetDefaultKeys();
    public List<Keys> KeyboardSwitchAutoLoadState { get; set; } = Hotkey.SwitchAutoLoadState.GetDefaultKeys();
    public List<Keys> KeyboardToggleFreezeMode { get; set; } = Hotkey.ToggleFreezeMode.GetDefaultKeys();
    public List<Keys> KeyboardSpawnTowerViewer { get; set; } = Hotkey.SpawnTowerViewer.GetDefaultKeys();
    public List<Keys> KeyboardToggleFullscreen { get; set; } = Hotkey.ToggleFullscreen.GetDefaultKeys();
    public List<Keys> KeyboardExportRoomTimes { get; set; } = Hotkey.ExportRoomTimes.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot1 { get; set; } = Hotkey.SaveSlot1.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot2 { get; set; } = Hotkey.SaveSlot2.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot3 { get; set; } = Hotkey.SaveSlot3.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot4 { get; set; } = Hotkey.SaveSlot4.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot5 { get; set; } = Hotkey.SaveSlot5.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot6 { get; set; } = Hotkey.SaveSlot6.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot7 { get; set; } = Hotkey.SaveSlot7.GetDefaultKeys();
    public List<Keys> KeyboardSaveSlot8 { get; set; } = Hotkey.SaveSlot8.GetDefaultKeys();

    public List<Keys> KeyboardSaveSlot9 { get; set; } = Hotkey.SaveSlot9.GetDefaultKeys();

    public List<Keys> KeyboardSwitchToNextSlot { get; set; } = Hotkey.SwitchToNextSlot.GetDefaultKeys();

    public List<Keys> KeyboardSwitchToPreviousSlot { get; set; } = Hotkey.SwitchToPreviousSlot.GetDefaultKeys();

    public List<Keys> KeyboardSaveToNextSlot { get; set; } = Hotkey.SaveToNextSlot.GetDefaultKeys();

    public List<Keys> KeyboardLoadFromLastSlot { get; set; } = Hotkey.LoadFromLastSlot.GetDefaultKeys();

    public List<Keys> KeyboardToggleSaveLoadUI { get; set; } = Hotkey.ToggleSaveLoadUI.GetDefaultKeys();

    public List<Buttons> ControllerToggleHotkeys { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSaveState { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerLoadState { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerClearState { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerClearAllState { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerOpenDebugMap { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerResetRoomTimerPb { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSwitchRoomTimer { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerIncreaseTimedRooms { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerDecreaseTimedRooms { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSetEndPoint { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSetAdditionalEndPoint { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSetRoomIdEndPoint { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerClearRoomIdEndPoint { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerCheckDeathStatistics { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerTeleportToPreviousRoom { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerTeleportToNextRoom { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSwitchAutoLoadState { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerToggleFreezeMode { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSpawnTowerViewer { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerToggleFullscreen { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerExportRoomTimes { get; set; } = new List<Buttons>();
    public List<Buttons> ControllerSaveSlot1 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot2 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot3 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot4 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot5 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot6 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot7 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot8 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveSlot9 { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSwitchToNextSlot { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSwitchToPreviousSlot { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerSaveToNextSlot { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerLoadFromLastSlot { get; set; } = new List<Buttons>();

    public List<Buttons> ControllerToggleSaveLoadUI { get; set; } = new List<Buttons>();


    #endregion HotkeyConfig
}

public enum FreezeAfterSaveLoadStateType {
    Off,
    On,
    IgnoreHoldingKeys
}

public enum ScreenWipeSpeedType {
    Normal,
    Fast,
    Faster,
    Instant
}

public enum SaveLoadTransitionType {
    BlackFade,
    CameraFade,
    AreaWipe
}

public enum PreCloneMode {
    On,
    Off
}

public enum TeleportRoomCategory {
    Default,
    Any
}
