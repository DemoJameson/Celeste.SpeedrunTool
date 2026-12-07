using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Celeste.Mod.SpeedrunTool.RoomTimer;

namespace Celeste.Mod.SpeedrunTool.SaveLoad;

/// <summary>
/// Animates the vanilla speedrun timer from the pre-load values to the restored values after a Camera
/// Fade. Only the values fed to the render hook are changed, and only for the duration of that call.
/// </summary>
internal static class TimerTransition {
    private const float Duration = 0.3f;

    private static readonly Stopwatch clock = new();
    private static RenderTarget2D snapshot;
    private static Rectangle snapshotRegion;
    private static bool snapshotLowResolution;
    private static bool active;
    private static bool sessionChanged;
    private static bool fileChanged;
    private static long fromSession;
    private static long toSession;
    private static long fromFile;
    private static long toFile;

    internal static bool Active => active;
    internal static bool SessionChanged => sessionChanged;
    internal static bool FileChanged => fileChanged;
    internal static bool IsFinished => !active || clock.Elapsed.TotalSeconds >= Duration;
    internal static long SessionValue => Evaluate(fromSession, toSession);
    internal static long FileValue => Evaluate(fromFile, toFile);

    private static bool RoomTimerActive =>
        ModSettings.Enabled && ModSettings.RoomTimerType != RoomTimerType.Off;

    internal static void Start(Level level, long fromSessionTime, long fromFileTime) {
        Stop();
        if (StateManager.Instance.LoadByTas || RoomTimerActive) {
            return;
        }

        long toSessionTime = level.Session.Time;
        long toFileTime = SaveData.Instance?.Time ?? default;
        sessionChanged = Math.Abs(toSessionTime - fromSessionTime) >= TimeSpan.TicksPerMillisecond;
        fileChanged = Math.Abs(toFileTime - fromFileTime) >= TimeSpan.TicksPerMillisecond;
        if (!sessionChanged && !fileChanged) {
            return;
        }

        fromSession = fromSessionTime;
        toSession = toSessionTime;
        fromFile = fromFileTime;
        toFile = toFileTime;
        active = true;
        clock.Restart();
        Logger.Info("SpeedrunTool/LoadState",
            $"Timer transition: chapter {TimeSpan.FromTicks(fromSessionTime)} -> {TimeSpan.FromTicks(toSessionTime)} " +
            $"({(toSessionTime - fromSessionTime) / (double)TimeSpan.TicksPerSecond:+0.000;-0.000;0}s), " +
            $"file {(toFileTime - fromFileTime) / (double)TimeSpan.TicksPerSecond:+0.000;-0.000;0}s");
    }

    internal static void Stop() {
        active = false;
        clock.Stop();
    }

    private static int MeasureTimerWidth(Level level, int backgroundWidth) {
        int width = backgroundWidth;
        if (Settings.Instance.SpeedrunClock == SpeedrunType.File) {
            TimeSpan fileTime = TimeSpan.FromTicks(SaveData.Instance?.Time ?? 0);
            int hours = (int)fileTime.TotalHours;
            string fileString = hours + fileTime.ToString("\\:mm\\:ss\\.fff");
            int hourBarWidth = hours < 10 ? 64 : hours < 100 ? 96 : 128;
            width = Math.Max(width, hourBarWidth + backgroundWidth);
            width = Math.Max(width, 32 + (int)Math.Ceiling(SpeedrunTimerDisplay.GetTimeWidth(fileString)));
            width = Math.Max(width, 32 + (int)Math.Ceiling(SpeedrunTimerDisplay.GetTimeWidth(FormatChapterTime(level.Session.Time))));
        }
        else {
            string chapterString = TimeSpan.FromTicks(level.Session.Time).ShortGameplayFormat();
            width = Math.Max(width, 32 + (int)Math.Ceiling(SpeedrunTimerDisplay.GetTimeWidth(chapterString)));
        }

        return width;
    }

    private static int MeasureTimerHeight(int backgroundHeight) =>
        Settings.Instance.SpeedrunClock == SpeedrunType.File
            ? 38 + (int)Math.Ceiling(backgroundHeight * 0.6f) + 120
            : backgroundHeight + 120;

    private static string FormatChapterTime(long ticks) {
        TimeSpan time = TimeSpan.FromTicks(ticks);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.ToString("mm\\:ss")}"
            : time.ToString("mm\\:ss");
    }

    /// <summary>Captures the timer before the level is unloaded, for use over the clone atlas.</summary>
    internal static void CaptureSnapshot(Level level) {
        DiscardSnapshot();
        if (RoomTimerActive || level?.Session is null) {
            return;
        }

        var timers = level.Tracker.GetEntitiesTrackIfNeeded<SpeedrunTimerDisplay>();
        if (timers.Count == 0 || timers[0] is not SpeedrunTimerDisplay timer) {
            return;
        }

        if (timer.DrawLerp <= 0f || Settings.Instance.SpeedrunClock == SpeedrunType.Off || level.TimerHidden) {
            return;
        }

        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        bool lowResolution = HiresRenderer.DrawToBuffer && Celeste.HudTarget != null;
        // The timer is at the top-left; derive the crop from the actual background texture instead
        // of hard-coding a full-screen or arbitrary box.
        MTexture background = GFX.Gui?["strawberryCountBG"];
        int backgroundWidth = background?.Width ?? 320;
        int backgroundHeight = background?.Height ?? 58;
        int padding = 8;
        float x = -300f * Ease.CubeIn(1f - timer.DrawLerp);
        int timerWidth = MeasureTimerWidth(level, backgroundWidth);
        int timerHeight = MeasureTimerHeight(backgroundHeight);
        snapshotRegion = new Rectangle(
            (int)Math.Floor(x) - padding,
            (int)timer.Y - padding,
            timerWidth + padding * 2,
            timerHeight + padding * 2);
        Viewport oldViewport = device.Viewport;
        RenderTargetBinding[] targets = device.GetRenderTargets();
        bool batchOpen = false;
        try {
            snapshot = new RenderTarget2D(device, snapshotRegion.Width, snapshotRegion.Height, false,
                SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            device.SetRenderTarget(snapshot);
            device.Clear(Color.Transparent);
            Matrix translation = Matrix.CreateTranslation(-snapshotRegion.X, -snapshotRegion.Y, 0f);
            Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
                DepthStencilState.Default, RasterizerState.CullNone, null, translation);
            batchOpen = true;
            timer.Render();
            Draw.SpriteBatch.End();
            batchOpen = false;
            snapshotLowResolution = lowResolution;
        }
        catch (Exception exception) {
            Logger.Warn("SpeedrunTool/LoadState",
                $"Timer snapshot failed: {exception.GetType().Name}: {exception.Message}");
            DiscardSnapshot();
        }
        finally {
            if (batchOpen) {
                try {
                    Draw.SpriteBatch.End();
                }
                catch {
                    // Best effort during the capture; the game's render state is restored below.
                }
            }

            device.SetRenderTargets(targets);
            device.Viewport = oldViewport;
        }
    }

    /// <summary>Draws the pre-unload timer snapshot over the clone atlas.</summary>
    internal static void RenderSnapshot() {
        if (snapshot == null) {
            return;
        }

        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        device.Viewport = Engine.Viewport;
        Matrix matrix = Engine.ScreenMatrix;
        Vector2 position = new(snapshotRegion.X, snapshotRegion.Y);
        if (snapshotLowResolution) {
            // HudRenderer draws its 1922x1082 target at (-1,-1).
            matrix = Matrix.CreateTranslation(-1f, -1f, 0f) * matrix;
        }

        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
            DepthStencilState.Default, RasterizerState.CullNone, null, matrix);
        Draw.SpriteBatch.Draw(snapshot, position, Color.White);
        Draw.SpriteBatch.End();
    }

    internal static void DiscardSnapshot() {
        snapshot?.Dispose();
        snapshot = null;
        snapshotRegion = default;
    }

    /// <summary>Draws the vanilla timer above the opaque camera atlas during Following.</summary>
    internal static void RenderOverlay(SpeedrunTimerDisplay timer) {
        if (timer is null || RoomTimerActive) {
            return;
        }

        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        Viewport oldViewport = device.Viewport;
        device.Viewport = Engine.Viewport;
        Matrix matrix = Engine.ScreenMatrix;
        if (HiresRenderer.DrawToBuffer) {
            // Vanilla renders the HUD into a 1922x1082 target and draws that target at (-1,-1).
            matrix = Matrix.CreateTranslation(-1f, -1f, 0f) * matrix;
        }

        // Intentionally no Active check: the overlay must keep the timer visible even when no time
        // changed, because the opaque atlas hides the real HUD underneath.
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
            DepthStencilState.Default, RasterizerState.CullNone, null, matrix);
        timer.Render();
        Draw.SpriteBatch.End();
        device.Viewport = oldViewport;
    }
    internal static void Dispose() {
        DiscardSnapshot();
        Stop();
    }

    private static long Evaluate(long from, long to) {
        if (!active) {
            return to;
        }

        float progress = Math.Min(1f, (float)(clock.Elapsed.TotalSeconds / Duration));
        if (progress >= 1f) {
            return to;
        }

        double eased = Ease.CubeOut(progress);
        long ticks = from + (long)((to - from) * eased);
        return ticks;
    }
}
