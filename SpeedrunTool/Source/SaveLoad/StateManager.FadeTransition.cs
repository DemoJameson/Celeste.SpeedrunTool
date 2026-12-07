using Force.DeepCloner.Helpers;
using Microsoft.Xna.Framework.Graphics;
using System.Diagnostics;
using Celeste.Mod.SpeedrunTool.Utils;
using SaveLoadState = Celeste.Mod.SpeedrunTool.SaveLoad.State;

namespace Celeste.Mod.SpeedrunTool.SaveLoad;

/// <summary>
/// "Camera Fade" transition (Settings → State → Save/Load Transition = Camera Fade): the camera move and the
/// clone overlap instead of running one after the other.
/// <list type="number">
/// <item>the load freezes the world and, before cloning, renders the area the camera path covers
/// (death camera → saved camera, same room) into a wide atlas — a handful of 320×180 tiles;</item>
/// <item>the clock starts when the load is requested. The clone then runs, and the vendored cloner calls
/// back every few hundred objects (<see cref="DeepCloneState.Tick"/>): each callback presents the atlas
/// cropped to the camera position the clock says the camera should be at. That is the only way to show
/// anything while the clone blocks the game thread — the clone cannot render, and a worker thread cannot
/// own the GPU context;</item>
/// <item>when the clone is done the real level takes over at that same camera and the last crop is
/// dissolved into it (the crop is world-anchored, so it slides with the camera) while Madeline fades in
/// at the savestate.</item>
/// </list>
/// Loads that change room or chapter, saves, and loads with the freeze off cannot be covered by an
/// atlas and fall back to Black Fade.
/// </summary>
internal static class FadeTransition {
    // Total camera move, measured from the moment the load key is pressed (the clone runs inside it).
    internal const float CameraMoveDuration = 0.3f;
    // After the clone: how long the last crop takes to dissolve into the real render. The dissolve
    // overlaps the end of the camera move so the whole transition still tops out at CameraMoveDuration.
    internal const float HandoverDuration = 0.12f;
    internal const float DissolveStartProgress = 1f - HandoverDuration / CameraMoveDuration;
    // Fixed atlas budget: sample the camera path at this many 320×180 frames.
    internal const int AtlasFrames = 8;
    internal const float PresentInterval = 1f / 60f;
    internal const string LogTag = "SpeedrunTool/LoadState";

    private static bool RenderTargetModLoaded => RenderTargetModUtils.MotionSmoothingLoaded;

    private static readonly Stopwatch clock = new();
    private static readonly Stopwatch throttle = Stopwatch.StartNew();

    private static bool active;
    private static FadeAtlas atlas;
    private static Vector2 fromCamera;
    private static Vector2 toCamera;
    private static double lastPresentation;
    private static int presentedFrames;

    internal static Vector2 CameraAt(float progress) =>
        Vector2.Lerp(fromCamera, toCamera, Ease.CubeInOut(progress));
    internal static bool Supported(Level level, out string reason) {
        reason = null;
        if (level?.Session is null || StateManager.Instance.SavedLevel?.Session is null) {
            reason = "no level";
            return false;
        }

        Level saved = StateManager.Instance.SavedLevel;
        if (RenderTargetModLoaded) {
            // MotionSmoothing overrides the camera state outside the normal render loop; a manually
            // rendered atlas would use a stale/live camera rather than the sample camera.
            reason = "a render-target mod is loaded";
            return false;
        }

        if (level.Session.Level != saved.Session.Level) {
            reason = "another room";
            return false;
        }

        if (level.Zoom != 1f || level.ZoomTarget != 1f || level.ScreenPadding != 0f
            || level.Wipe != null || level.HiresSnow != null
            || saved.Zoom != 1f || saved.ZoomTarget != 1f || saved.ScreenPadding != 0f
            || saved.Wipe != null || saved.HiresSnow != null
            || SaveData.Instance?.Assists.MirrorMode == true
            || StateManager.Instance.SavedSaveData?.Assists.MirrorMode == true) {
            reason = "non-default camera composition, mirror mode, or active screen overlay";
            return false;
        }

        return true;
    }

    /// <summary>Builds the atlas and arms the per-frame presentation. Must be called right before the clone.</summary>
    internal static bool Begin(Level level, out string reason) {
        reason = null;
        if (!Supported(level, out reason)) {
            return false;
        }

        fromCamera = level.Camera.Position;
        toCamera = StateManager.Instance.SavedLevel.Camera.Position;
        Stopwatch buildWatch = Stopwatch.StartNew();
        atlas = FadeAtlas.Build(level, fromCamera, toCamera);
        if (atlas == null) {
            reason = "atlas render failed";
            return false;
        }

        // Do not consume the atlas-build time (or the pre-clone wait) before the first presented
        // frame: start the camera clock when the first frame is actually shown, or when the hand-over
        // takes over if the clone produced no frame at all.
        clock.Reset();
        active = true;
        presentedFrames = 0;
        lastPresentation = -1;
        DeepCloneState.TickInterval = 64;
        DeepCloneState.Tick = Tick;
        Logger.Info(LogTag,
            $"Fade transition: atlas {(atlas.Continuous ? $"{atlas.TileCount} tiles" : $"{atlas.FrameCount} frames")} ({atlas.PixelWidth}×{atlas.PixelHeight}) ready in {buildWatch.ElapsedMilliseconds} ms, " +
            $"presenting {fromCamera} -> {toCamera} at {1f / PresentInterval:0} Hz during the clone");
        return true;
    }

    /// <summary>Disarms the cloner hook. The atlas may already have been handed to the wipe.</summary>
    internal static void End() {
        bool wasActive = active;
        DeepCloneState.Tick = null;
        DeepCloneState.TickInterval = 256;
        active = false;
        atlas?.Dispose();
        atlas = null;
        if (wasActive) {
            Logger.Info(LogTag, $"Fade transition: presented {presentedFrames} frames while the clone ran");
        }
    }

    private static void Tick() {
        try {
            TryPresent();
        }
        catch (Exception exception) {
            // A failed present must not abort the load; drop the transition and let the load finish.
            active = false;
            DeepCloneState.Tick = null;
            Logger.Warn(LogTag, $"Fade transition: present failed, dropping the transition: {exception.GetType().Name}: {exception.Message}");
        }
    }


    internal static float Progress => (float)Math.Min(1.0, clock.Elapsed.TotalSeconds / CameraMoveDuration);

    internal static void EnsureClockStarted() {
        if (!clock.IsRunning) {
            clock.Start();
        }
    }


    internal static bool IsActive => active;

    /// <summary>
    /// Presents one crop if the transition is armed and the throttle allows it. Called from the cloner
    /// progress hook *and* from the busy indicator, so the motion keeps going through every stage of the
    /// load (unload, clone, restore) instead of only during the clone itself.
    /// </summary>
    internal static bool TryPresent() {
        if (!active || atlas == null || !MainThreadHelper.IsMainThread || Progress >= 1f) {
            // Nothing left to move: extra presents would only add a vsync of latency to the load.
            return false;
        }

        if (lastPresentation >= 0 && throttle.Elapsed.TotalSeconds - lastPresentation < PresentInterval) {
            return false;
        }

        if (Engine.Instance.GraphicsDevice.GetRenderTargets().Length != 0) {
            return false;
        }

        lastPresentation = throttle.Elapsed.TotalSeconds;
        presentedFrames++;
        EnsureClockStarted();
        atlas.Present(Progress);
#if DEBUG
        Logger.Verbose(LogTag, $"Fade transition: presented #{presentedFrames} at {Progress * 100f:0}%");
#endif
        return true;
    }

    /// <summary>Takes ownership of the atlas for the hand-over wipe (or returns null when not armed).</summary>
    internal static FadeAtlas TakeAtlas() {
        FadeAtlas current = atlas;
        atlas = null;
        return current;
    }

    /// <summary>Cancels an active hand-over and disarms the transition when a load is abandoned.</summary>
    internal static void CancelHandover(Level level) {
        if (level?.Wipe is FadeHandoverWipe handover) {
            handover.Cancel();
        }

        End();
    }


    internal static Vector2 ToCamera => toCamera;
}

/// <summary>
/// A 320×180 camera atlas built from the raw gameplay buffer, with the color grade applied when the
/// sample is drawn. Screen-space HUDs are intentionally omitted so they cannot be baked into every
/// stitched tile. Short paths use a continuous 2D tile grid so the hand-over can slide smoothly; long
/// paths fall back to a bounded number of keyframes so memory and render passes stay capped.
///
/// Known limitation: the continuous grid is a stitched panorama of screens rendered at different
/// camera positions, so parallax layers do not align exactly at tile boundaries and a brief seam can
/// appear when a crop crosses one. Keyframe-only was tried and looked worse overall; this is accepted
/// for now.
/// </summary>
internal sealed class FadeAtlas : IDisposable {
    internal const int TileWidth = 320;
    internal const int TileHeight = 180;
    private const int ContinuousMaxTiles = 8;
    private const int TailMaxTiles = 4;
    private const float KeyframeSpacing = 160f;

    private readonly bool continuous;
    private readonly int tilesX;
    private readonly int tilesY;
    private readonly int frameCount;
    private readonly float minWorldX;
    private readonly float minWorldY;
    private readonly RenderTarget2D tailTexture;
    private readonly float tailStartProgress;
    private readonly float tailMinWorldX;
    private readonly float tailMinWorldY;
    private readonly int tailTilesX;
    private readonly int tailTilesY;

    internal RenderTarget2D Texture { get; }

    internal bool Continuous => continuous;

    internal bool HasTail => tailTexture != null;

    internal float TailStartProgress => tailStartProgress;

    internal int FrameCount => frameCount;

    internal int TileCount => tilesX * tilesY;

    internal int PixelWidth => Texture.Width;

    internal int PixelHeight => Texture.Height;

    private FadeAtlas(RenderTarget2D texture, bool continuous, int tilesX, int tilesY,
        int frameCount, float minWorldX, float minWorldY, RenderTarget2D tailTexture,
        float tailStartProgress, float tailMinWorldX, float tailMinWorldY, int tailTilesX, int tailTilesY) {
        Texture = texture;
        this.continuous = continuous;
        this.tilesX = tilesX;
        this.tilesY = tilesY;
        this.frameCount = frameCount;
        this.minWorldX = minWorldX;
        this.minWorldY = minWorldY;
        this.tailTexture = tailTexture;
        this.tailStartProgress = tailStartProgress;
        this.tailMinWorldX = tailMinWorldX;
        this.tailMinWorldY = tailMinWorldY;
        this.tailTilesX = tailTilesX;
        this.tailTilesY = tailTilesY;
    }

    internal static FadeAtlas Build(Level level, Vector2 fromCamera, Vector2 toCamera) {
        Stopwatch watch = Stopwatch.StartNew();
        RenderTarget2D texture = null;
        Vector2 originalCamera = level.Camera.Position;
        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        Viewport viewport = device.Viewport;

        float distanceX = Math.Abs(toCamera.X - fromCamera.X);
        float distanceY = Math.Abs(toCamera.Y - fromCamera.Y);
        int tilesX = Math.Max(1, (int)Math.Ceiling((distanceX + TileWidth) / TileWidth));
        int tilesY = Math.Max(1, (int)Math.Ceiling((distanceY + TileHeight) / TileHeight));
        bool continuous = tilesX * tilesY <= ContinuousMaxTiles;
        int frames = continuous
            ? 0
            : Math.Clamp((int)Math.Ceiling(Math.Max(distanceX, distanceY) / KeyframeSpacing) + 1, 2, FadeTransition.AtlasFrames);
        float minWorldX = Math.Min(fromCamera.X, toCamera.X) - TileWidth * 0.5f;
        float minWorldY = Math.Min(fromCamera.Y, toCamera.Y) - TileHeight * 0.5f;
        RenderTarget2D tailTexture = null;
        float tailStartProgress = 0f;
        float tailMinWorldX = 0f;
        float tailMinWorldY = 0f;
        int tailTilesX = 0;
        int tailTilesY = 0;
        bool textureFailed = false;
        bool batchOpen = false;
        int renderCount = 0;
        Viewport captureViewport = Engine.Viewport;
        Texture2D staging = null;
        Color[] tilePixels = null;
        try {
            staging = new Texture2D(device, TileWidth, TileHeight, false, SurfaceFormat.Color);
            tilePixels = new Color[TileWidth * TileHeight];
            texture = new RenderTarget2D(device,
                continuous ? tilesX * TileWidth : frames * TileWidth,
                continuous ? tilesY * TileHeight : TileHeight,
                false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);

            if (continuous) {
                for (int y = 0; y < tilesY; y++) {
                    for (int x = 0; x < tilesX; x++) {
                        level.Camera.Position = new Vector2(
                            minWorldX + TileWidth * 0.5f + x * TileWidth,
                            minWorldY + TileHeight * 0.5f + y * TileHeight);
                        CaptureRawTile(level, device, captureViewport, staging, tilePixels);
                        renderCount++;
                        Logger.Verbose(FadeTransition.LogTag,
                            $"atlas continuous tile {x + 1}/{tilesX},{y + 1}/{tilesY} camera=({level.Camera.Position.X:0},{level.Camera.Position.Y:0}) renders={renderCount}");
                        device.SetRenderTarget(texture);
                        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp,
                            DepthStencilState.None, RasterizerState.CullNone);
                        batchOpen = true;
                        Draw.SpriteBatch.Draw(staging,
                            new Rectangle(x * TileWidth, y * TileHeight, TileWidth, TileHeight), Color.White);
                        Draw.SpriteBatch.End();
                        batchOpen = false;
                    }
                }
            }
            else {
                for (int i = 0; i < frames; i++) {
                    float progress = i / (float)(frames - 1);
                    level.Camera.Position = Vector2.Lerp(fromCamera, toCamera, Ease.CubeInOut(progress));
                    CaptureRawTile(level, device, captureViewport, staging, tilePixels);
                    renderCount++;
                    Logger.Verbose(FadeTransition.LogTag,
                        $"atlas keyframe {i + 1}/{frames} progress={progress:0.00} camera=({level.Camera.Position.X:0},{level.Camera.Position.Y:0}) renders={renderCount}");
                    device.SetRenderTarget(texture);
                    Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp,
                        DepthStencilState.None, RasterizerState.CullNone);
                    batchOpen = true;
                    Draw.SpriteBatch.Draw(staging,
                        new Rectangle(i * TileWidth, 0, TileWidth, TileHeight), Color.White);
                    Draw.SpriteBatch.End();
                    batchOpen = false;
                }

                // Keep the last keyframe interval continuous, so the final approach does not rely on
                // the coarse keyframes. The tail is a small 2D grid with its own tile budget.
                tailStartProgress = Math.Max(0f, (frames - 2f) / (frames - 1f));
                Vector2 tailFrom = Vector2.Lerp(fromCamera, toCamera, Ease.CubeInOut(tailStartProgress));
                float tailDistanceX = Math.Abs(toCamera.X - tailFrom.X);
                float tailDistanceY = Math.Abs(toCamera.Y - tailFrom.Y);
                tailTilesX = Math.Max(1, (int)Math.Ceiling((tailDistanceX + TileWidth) / TileWidth));
                tailTilesY = Math.Max(1, (int)Math.Ceiling((tailDistanceY + TileHeight) / TileHeight));
                if (tailTilesX * tailTilesY <= TailMaxTiles) {
                    tailMinWorldX = Math.Min(tailFrom.X, toCamera.X) - TileWidth * 0.5f;
                    tailMinWorldY = Math.Min(tailFrom.Y, toCamera.Y) - TileHeight * 0.5f;
                    tailTexture = new RenderTarget2D(device, tailTilesX * TileWidth, tailTilesY * TileHeight,
                        false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
                    for (int y = 0; y < tailTilesY; y++) {
                        for (int x = 0; x < tailTilesX; x++) {
                            level.Camera.Position = new Vector2(
                                tailMinWorldX + TileWidth * 0.5f + x * TileWidth,
                                tailMinWorldY + TileHeight * 0.5f + y * TileHeight);
                            CaptureRawTile(level, device, captureViewport, staging, tilePixels);
                            renderCount++;
                            Logger.Verbose(FadeTransition.LogTag,
                                $"atlas tail tile {x + 1}/{tailTilesX},{y + 1}/{tailTilesY} camera=({level.Camera.Position.X:0},{level.Camera.Position.Y:0}) renders={renderCount}");
                            device.SetRenderTarget(tailTexture);
                            Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp,
                                DepthStencilState.None, RasterizerState.CullNone);
                            batchOpen = true;
                            Draw.SpriteBatch.Draw(staging,
                                new Rectangle(x * TileWidth, y * TileHeight, TileWidth, TileHeight), Color.White);
                            Draw.SpriteBatch.End();
                            batchOpen = false;
                        }
                    }
                }
            }

            device.SetRenderTarget(null);
            device.Viewport = viewport;
            Logger.Info(FadeTransition.LogTag,
                continuous
                    ? $"Fade transition: continuous atlas built in {watch.ElapsedMilliseconds} ms over {tilesX}×{tilesY} tiles ({texture.Width}×{texture.Height}), renders={renderCount}"
                    : $"Fade transition: keyframe atlas built in {watch.ElapsedMilliseconds} ms over {frames} frames, " +
                      $"{(tailTexture != null ? $"tail={tailTilesX}×{tailTilesY}, " : "")}({texture.Width}×{texture.Height}), renders={renderCount}");
        }
        catch (Exception exception) {
            textureFailed = true;
            Logger.Warn(FadeTransition.LogTag, $"Fade transition: atlas build failed: {exception.GetType().Name}: {exception.Message}");
        }
        finally {
            if (batchOpen) {
                try {
                    Draw.SpriteBatch.End();
                }
                catch (Exception exception) {
                    Logger.Warn(FadeTransition.LogTag, $"Fade transition: atlas SpriteBatch cleanup failed: {exception.GetType().Name}: {exception.Message}");
                }
            }

            device.SetRenderTarget(null);
            device.Viewport = viewport;
            level.Camera.Position = originalCamera;
            staging?.Dispose();
            if (textureFailed) {
                texture?.Dispose();
                tailTexture?.Dispose();
                texture = null;
                tailTexture = null;
            }
        }

        return texture == null
            ? null
            : new FadeAtlas(texture, continuous, tilesX, tilesY, frames, minWorldX, minWorldY,
                tailTexture, tailStartProgress, tailMinWorldX, tailMinWorldY, tailTilesX, tailTilesY);
    }

    private static void RenderAtCamera(Level level, GraphicsDevice device, Viewport viewport) {
        // The previous tile left the atlas target bound; BeforeRender hooks must not draw into it.
        device.SetRenderTarget(null);
        device.Viewport = viewport;
        level.BeforeRender();
        device.SetRenderTarget(null);
        device.Viewport = viewport;
        level.Render();
        level.AfterRender();
    }

    private static void CaptureRawTile(Level level, GraphicsDevice device, Viewport viewport,
        Texture2D staging, Color[] tilePixels) {
        RenderAtCamera(level, device, viewport);
        GameplayBuffers.Level.Target.GetData(tilePixels);
        for (int i = 0; i < tilePixels.Length; i++) {
            Color color = tilePixels[i];
            tilePixels[i] = new Color(color.R, color.G, color.B, (byte)255);
        }

        staging.SetData(tilePixels);
    }

    internal int FrameFor(float progress) =>
        Math.Clamp((int)Math.Round(progress * (FrameCount - 1)), 0, Math.Max(0, FrameCount - 1));

    internal Rectangle CropFor(float progress) {
        if (!continuous) {
            return new Rectangle(FrameFor(progress) * TileWidth, 0, TileWidth, TileHeight);
        }

        Vector2 camera = FadeTransition.CameraAt(progress);
        int x = (int)Math.Round(camera.X - TileWidth * 0.5f - minWorldX);
        int y = (int)Math.Round(camera.Y - TileHeight * 0.5f - minWorldY);
        x = Math.Clamp(x, 0, Math.Max(0, Texture.Width - TileWidth));
        y = Math.Clamp(y, 0, Math.Max(0, Texture.Height - TileHeight));
        return new Rectangle(x, y, TileWidth, TileHeight);
    }

    /// <summary>Draws the atlas sample for this progress, full-screen.</summary>
    internal void DrawSample(float progress, Rectangle destination, float alpha) {
        Rectangle source;
        RenderTarget2D texture;
        if (HasTail && progress >= tailStartProgress) {
            source = TailCropForCamera(FadeTransition.CameraAt(progress));
            texture = tailTexture;
        }
        else {
            source = CropFor(progress);
            texture = Texture;
        }

        Effect effect = ColorGrade.Enabled ? ColorGrade.Effect : null;
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.Default, RasterizerState.CullNone, effect);
        Draw.SpriteBatch.Draw(texture, destination, source, Color.White * alpha);
        Draw.SpriteBatch.End();
    }

    /// <summary>Draws the current sample straight to the viewport and presents it.</summary>
    internal void Present(float progress) {
        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        if (device.GetRenderTargets().Length != 0) {
            return;
        }

        device.Viewport = Engine.Viewport;
        DrawSample(progress, new Rectangle(0, 0, Engine.Viewport.Width, Engine.Viewport.Height), 1f);
        device.Present();
    }

    private Rectangle TailCropForCamera(Vector2 camera) {
        int x = (int)Math.Round(camera.X - TileWidth * 0.5f - tailMinWorldX);
        int y = (int)Math.Round(camera.Y - TileHeight * 0.5f - tailMinWorldY);
        x = Math.Clamp(x, 0, Math.Max(0, tailTexture.Width - TileWidth));
        y = Math.Clamp(y, 0, Math.Max(0, tailTexture.Height - TileHeight));
        return new Rectangle(x, y, TileWidth, TileHeight);
    }

    public void Dispose() {
        Texture?.Dispose();
        tailTexture?.Dispose();
    }
}

/// <summary>
/// Continues the camera timeline after the clone, then dissolves the final atlas sample into the real
/// render. The atlas itself decides whether that sample comes from the continuous grid, the endpoint
/// tail, or a keyframe.
/// </summary>
internal sealed class FadeHandoverWipe : ScreenWipe {
    private enum Phase {
        Following,
        Dissolving
    }

    private readonly Level level;
    private readonly FadeAtlas atlas;
    private readonly Player player;
    private readonly Color playerColor;
    private readonly float playerHairAlpha;
    private bool cleaned;
    private Phase phase = Phase.Following;
    private float percent;
    private int renderedFrames;

    public FadeHandoverWipe(Level level, FadeAtlas atlas, Action onComplete)
        : base(level, wipeIn: true, onComplete) {
        this.level = level;
        this.atlas = atlas;
        Duration = FadeTransition.HandoverDuration;
        player = level.Tracker.GetEntity<Player>();
        if (player != null) {
            playerColor = player.Sprite.Color;
            playerHairAlpha = player.Hair.Alpha;
            player.Sprite.Color = playerColor * 0f;
            player.Hair.Alpha = 0f;
        }

        percent = FadeTransition.Progress;
        Percent = percent;
        FadeTransition.EnsureClockStarted();
        level.Camera.Position = FadeTransition.CameraAt(percent);
    }

    public override void Update(Scene scene) {
        if (cleaned) {
            return;
        }

        if (phase == Phase.Following) {
            percent = FadeTransition.Progress;
            Percent = percent;
            level.Camera.Position = FadeTransition.CameraAt(percent);
            if (percent < FadeTransition.DissolveStartProgress) {
                return;
            }

            phase = Phase.Dissolving;
        }

        if (!Completed) {
            percent = FadeTransition.Progress;
            Percent = percent;
            level.Camera.Position = FadeTransition.CameraAt(percent);
            float remaining = Math.Max(0f,
                (1f - percent) * FadeTransition.CameraMoveDuration / FadeTransition.HandoverDuration);
            float reveal = 1f - remaining;
            if (player != null) {
                player.Sprite.Color = playerColor * reveal;
                player.Hair.Alpha = playerHairAlpha * reveal;
            }

            if (percent < 1f) {
                return;
            }

            Completed = true;
        }

        base.Update(scene);
        if (Completed) {
            Cleanup();
        }
    }

    public override void Cancel() {
        if (cleaned) {
            return;
        }

        level.Camera.Position = FadeTransition.ToCamera;
        Percent = 1f;
        Cleanup();
        Action complete = OnComplete;
        OnComplete = null;
        base.Cancel();
        if (complete != null && StateManager.Instance.State == SaveLoadState.Loading) {
            complete();
        }
    }

    private void Cleanup() {
        if (cleaned) {
            return;
        }

        cleaned = true;
        Logger.Info(FadeTransition.LogTag, $"Fade transition: post-clone rendered {renderedFrames} frames");
        if (player != null) {
            player.Sprite.Color = playerColor;
            player.Hair.Alpha = playerHairAlpha;
        }

        atlas.Dispose();
    }

    public override void Render(Scene scene) {
        Rectangle destination = new(0, 0, Engine.Viewport.Width, Engine.Viewport.Height);
        renderedFrames++;
        if (phase == Phase.Following) {
            atlas.DrawSample(percent, destination, 1f);
            return;
        }

        float remaining = Math.Max(0f,
            (1f - percent) * FadeTransition.CameraMoveDuration / FadeTransition.HandoverDuration);
        if (remaining <= 0f) {
            return;
        }

        atlas.DrawSample(percent, destination, remaining);
    }
}
