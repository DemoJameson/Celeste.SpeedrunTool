namespace Celeste.Mod.SpeedrunTool.SaveLoad;

/// <summary>
/// Freeze / wipe / unfreeze flow used by the normal (non-TAS) save and load.
/// </summary>
public sealed partial class StateManager {
    // 关闭冻结(Off)时，wipe 完成回调不能在同一帧把 State 置回 None：那一帧的 Level.Update 已经被
    // 跳过，但 Scene.AfterUpdate 里的计时器（房间计时等）会按 State == None 把这一帧算进去，
    // 结果房间计时比章节时间多一帧。把解冻推迟到下一帧的 Scene.BeforeUpdate，和 On 模式解冻走
    // 同一个位置，State 就只会在帧边界翻转。
    private bool pendingOffUnfreeze;

    private void FreezeGame(FreezeType freeze) {
        freezeType = freeze;
    }

    private void DoScreenWipe(Level level) {
        Action onComplete = OnScreenWipeComplete;

        if (ModSettings.SaveLoadTransition == SaveLoadTransitionType.AreaWipe) {
            level.DoScreenWipe(true, onComplete);
            ApplyScreenWipeSpeed(level);
            return;
        }

        if (ModSettings.SaveLoadTransition == SaveLoadTransitionType.CameraFade
            && freezeType == FreezeType.Load
            && UseCameraFade()) {
            // Post-clone half: dissolve the last sampled frame into the real render at the saved camera.
            FadeAtlas atlas = FadeTransition.TakeAtlas();
            if (atlas != null) {
                try {
                    new FadeHandoverWipe(level, atlas, FadeTransition.CameraAt(FadeTransition.Progress), onComplete);
                    return;
                }
                catch {
                    atlas.Dispose();
                    throw;
                }
            }
        }

        // Black Fade is both the explicit default and the fallback for Camera Fade when it cannot run
        // (save, another room, or the post-load freeze is off).
        _ = new SrtWipe(level, onComplete, SrtWipeDuration);
    }

    private void OnScreenWipeComplete() {
        // A stale wipe can finish after a failed load/clear has already reset the operation; it must
        // not drag the state back to Waiting.
        if (State != State.Loading && State != State.Saving) {
            return;
        }

        // The player can move again as soon as the freeze ends, so nothing may still be cloning by
        // then (AGENTS.md §16: no background work after the operation). The pre-clone was started
        // before the wipe and the wipe is long enough that this join is free; it is also the last
        // point that is still inside the operation, so the cost never lands on the next input.
        WaitForPreClone();
        if (ModSettings.FreezeAfterLoadStateType != FreezeAfterSaveLoadStateType.Off) {
            State = State.Waiting;
        }
        else {
            pendingOffUnfreeze = true;
        }
    }

    /// <summary>
    /// Whether a load should play the "Camera Fade" transition. It needs the post-load freeze: the
    /// camera glide must not fight the game's own camera, and the transition is driven by the freeze
    /// (see <see cref="FadeTransition"/>). With the freeze set to Off, Camera Fade falls back to
    /// Black Fade.
    /// </summary>
    private static bool UseCameraFade() =>
        ModSettings.SaveLoadTransition == SaveLoadTransitionType.CameraFade
        && ModSettings.FreezeAfterLoadStateType != FreezeAfterSaveLoadStateType.Off;

    // Compatibility alias for the pre-split load path; the camera implementation later talks to
    // UseCameraFade directly.
    private static bool UseFadeTransition() => UseCameraFade();

    private static float SrtWipeDuration => ModSettings.ScreenWipeSpeed switch {
        ScreenWipeSpeedType.Normal => 0.5f,
        ScreenWipeSpeedType.Fast => 0.25f,
        ScreenWipeSpeedType.Faster => 0.125f,
        ScreenWipeSpeedType.Instant => 0.01f,
        _ => 0.5f
    };

    /// <summary>
    /// 按 <see cref="SpeedrunToolSettings.ScreenWipeSpeed"/> 缩短原版 AreaData wipe。
    /// Level.DoScreenWipe -> AreaData.DoScreenWipe 会在当前帧同步创建 ScreenWipe，其构造函数里
    /// 就把 level.Wipe 指向它；所以这里改 Duration 一定早于这个 wipe 的第一次 Update。
    /// 只影响 SRT 存/读档使用的 Area Wipe，不影响游戏本身的死亡/切章过场。
    /// </summary>
    private static void ApplyScreenWipeSpeed(Level level) {
        const float vanillaDefaultDuration = 0.5f;
        float multiplier = ModSettings.ScreenWipeSpeed switch {
            ScreenWipeSpeedType.Normal => 0.5f / vanillaDefaultDuration,
            ScreenWipeSpeedType.Fast => 0.25f / vanillaDefaultDuration,
            ScreenWipeSpeedType.Faster => 0.125f / vanillaDefaultDuration,
            ScreenWipeSpeedType.Instant => 0.01f / vanillaDefaultDuration,
            _ => 1f
        };

        if (multiplier < 1f && level.Wipe is { } wipe) {
            wipe.Duration *= multiplier;
        }
    }

    /// <summary>取走并清除"关闭冻结模式下待解冻"标记；由 GameFreezeManager 在 Scene.BeforeUpdate 调用。</summary>
    internal bool TryConsumePendingOffUnfreeze() {
        if (!pendingOffUnfreeze) {
            return false;
        }

        pendingOffUnfreeze = false;
        return true;
    }

    internal void OutOfFreeze(Level level) {
        pendingOffUnfreeze = false;
        if (freezeType == FreezeType.Save || savedLevel == null) {
            if (savedLevel != null) {
                RestoreLevelTime(level);
            }

            State = State.None;
        }
        else {
            LoadStateComplete(level);
        }

        // when freeze by SRT, the CycleGroupCounter still updates, so we restore it when out of freeze
        RestoreCycleGroupCounter();

        freezeType = FreezeType.None;
    }
}
