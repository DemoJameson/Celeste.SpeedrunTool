using Celeste.Mod.SpeedrunTool.SaveLoad;
using FMOD.Studio;
#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
#endif

namespace Celeste.Mod.SpeedrunTool;

public class SpeedrunToolModule : EverestModule {
    public static SpeedrunToolModule Instance { get; private set; }

    public static SpeedrunToolSaveData SaveData {
        get {
            // copy from max480
            // failsafe: if DeathInfos is null, initialize it. THIS SHOULD NEVER HAPPEN, but already happened in a case of a corrupted save.
            if (((SpeedrunToolSaveData)Instance._SaveData)?.DeathInfos == null) {
                Logger.Log("SpeedrunTool/DeathStatisticsManager",
                    "WARNING: SaveData was null. This should not happen. Initializing it to an empty save data.");
                Instance._SaveData = new SpeedrunToolSaveData();
            }

            return (SpeedrunToolSaveData)Instance._SaveData;
        }
    }

    public SpeedrunToolModule() {
        Instance = this;
        AttributeUtils.CollectMethods<LoadAttribute>();
        AttributeUtils.CollectMethods<UnloadAttribute>();
        AttributeUtils.CollectMethods<LoadContentAttribute>();
        AttributeUtils.CollectMethods<InitializeAttribute>();
#if DEBUG
        Logger.Log("SpeedrunTool", "This is a DEBUG build.");
#endif
    }

    public override Type SettingsType => typeof(SpeedrunToolSettings);

    public override Type SaveDataType => typeof(SpeedrunToolSaveData);

    public override void Load() {
        SaveSlotsManager.SwitchSlot(1); // i don't want to do a bunch of nullity checks
        StateManager.Load();
        AttributeUtils.Invoke<LoadAttribute>();
    }

    public override void Unload() {
        TimerTransition.Dispose();
        StateManager.Unload();
        AttributeUtils.Invoke<UnloadAttribute>();
    }

    public override void Initialize() {
        // Camera Fade looks the timer up during hand-over; register the type once so the per-level
        // tracker already contains it and GetEntitiesTrackIfNeeded never needs a refresh there.
        Monocle.Tracker.AddTypeToTracker(typeof(SpeedrunTimerDisplay));
        AttributeUtils.Invoke<InitializeAttribute>();
#if DEBUG
        MoveModOptionsFirst();
#endif
    }

#if DEBUG
    /// <summary>
    /// Debug-only convenience: put this mod's options section immediately after Everest Core in the
    /// mod options menu. Everest moves entries from this internal list to the front, so listing only
    /// ourselves is enough; the user's on-disk modoptionsorder.txt is left untouched.
    /// </summary>
    private static void MoveModOptionsFirst() {
        FieldInfo field = typeof(Everest.Loader).GetField("_ModOptionsOrder",
            BindingFlags.Static | BindingFlags.NonPublic);
        if (field is null || field.GetValue(null) is not List<string> order) {
            return;
        }

        string self = ModuleEntryName(Instance);
        if (self is null) {
            return;
        }

        order.RemoveAll(entry => string.Equals(entry, self, StringComparison.OrdinalIgnoreCase));
        order.Insert(0, self);
        field.SetValue(null, order);
    }

    private static string ModuleEntryName(EverestModule module) {
        string path = module.Metadata?.PathDirectory;
        if (string.IsNullOrEmpty(path)) {
            path = module.Metadata?.PathArchive;
        }

        if (string.IsNullOrEmpty(path)) {
            return null;
        }

        return Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }
#endif

    public override void LoadContent(bool firstLoad) {
        if (firstLoad) {
            AttributeUtils.Invoke<LoadContentAttribute>();
        }
    }

    public override void LoadSettings() {
        base.LoadSettings();
        ModSettings.OnLoadSettings();
    }

    public override void CreateModMenuSection(TextMenu menu, bool inGame, EventInstance snapshot) {
        SpeedrunToolMenu.Create(menu, inGame, snapshot);
    }
}