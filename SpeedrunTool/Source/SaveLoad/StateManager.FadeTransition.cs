using Force.DeepCloner.Helpers;
using Microsoft.Xna.Framework.Graphics;
using System.Diagnostics;
using System.IO;

namespace Celeste.Mod.SpeedrunTool.SaveLoad;

/// <summary>
/// "Direct fade" load transition (Settings → State → Load Transition = Fade): the camera move and the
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
/// Loads that change room or chapter cannot be covered by an atlas; they keep the area's wipe.
/// </summary>
internal static class FadeTransition {
    // Total camera move, measured from the moment the load key is pressed (the clone runs inside it).
    internal const float CameraMoveDuration = 0.3f;
    // After the clone: how long the last crop takes to dissolve into the real render.
    internal const float HandoverDuration = 0.12f;
    // Atlas budget: at most this many 320×180 tiles (≈ 3 screens) are rendered before falling back.
    internal const int MaxTiles = 3;
    internal const float PresentInterval = 1f / 240f;
    private static readonly string DumpDir = Environment.GetEnvironmentVariable("SRT_FADE_DUMP");
    internal const string LogTag = "SpeedrunTool/LoadState";

    private static readonly Stopwatch clock = new();
    private static readonly Stopwatch throttle = Stopwatch.StartNew();

    private static bool active;
    private static FadeAtlas atlas;
    private static Vector2 fromCamera;
    private static Vector2 toCamera;
    private static double lastPresentation;
    private static int presentedFrames;

    internal static bool Supported(Level level, out string reason) {
        reason = null;
        if (level?.Session is null || StateManager.Instance.SavedLevel?.Session is null) {
            reason = "no level";
            return false;
        }

        if (level.Session.Level != StateManager.Instance.SavedLevel.Session.Level) {
            reason = "another room";
            return false;
        }

        float distance = Math.Abs(level.Camera.Position.X - StateManager.Instance.SavedLevel.Camera.Position.X);
        if ((distance + 320f) / 320f > MaxTiles + 0.01f) {
            reason = $"{distance:0} px is more than {MaxTiles} screens";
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
        clock.Restart();
        atlas = FadeAtlas.Build(level, fromCamera, toCamera);
        if (atlas == null) {
            reason = "atlas render failed";
            return false;
        }

        active = true;
        presentedFrames = 0;
        lastPresentation = -1;
        DeepCloneState.TickInterval = 32;
        DeepCloneState.Tick = Tick;
        Logger.Info(LogTag,
            $"Fade transition: atlas {atlas.Tiles} tiles ({atlas.PixelWidth}×180) ready in {clock.ElapsedMilliseconds} ms, " +
            $"presenting {fromCamera} -> {toCamera} at {1f / PresentInterval:0} Hz during the clone");
        return true;
    }

    /// <summary>Disarms the cloner hook. The atlas may already have been handed to the wipe.</summary>
    internal static void End() {
        DeepCloneState.Tick = null;
        active = false;
        atlas?.Dispose();
        atlas = null;
        Logger.Info(LogTag, $"Fade transition: presented {presentedFrames} frames while the clone ran");
    }

    private static void Tick() {
        TryPresent();
    }


    internal static float Progress => (float)Math.Min(1.0, clock.Elapsed.TotalSeconds / CameraMoveDuration);

    internal static float ElapsedSeconds => (float)clock.Elapsed.TotalSeconds;

    internal static Vector2 CameraAt(float progress) => Vector2.Lerp(fromCamera, toCamera, Ease.CubeInOut(progress));

    internal static bool IsActive => active;

    /// <summary>
    /// Presents one crop if the transition is armed and the throttle allows it. Called from the cloner
    /// progress hook *and* from the busy indicator, so the motion keeps going through every stage of the
    /// load (unload, clone, restore) instead of only during the clone itself.
    /// </summary>
    internal static bool TryPresent() {
        if (!active || !MainThreadHelper.IsMainThread || Progress >= 1f) {
            // Nothing left to move: extra presents would only add a vsync of latency to the load.
            return false;
        }

        if (lastPresentation >= 0 && throttle.Elapsed.TotalSeconds - lastPresentation < PresentInterval) {
            return false;
        }

        lastPresentation = throttle.Elapsed.TotalSeconds;
        presentedFrames++;
        Vector2 camera = CameraAt(Progress);
        atlas.Present(camera);
        Logger.Info(LogTag, $"Fade transition: presented #{presentedFrames} at {Progress * 100f:0}% camera {camera.X:0}");
        atlas.DumpPresented(camera, presentedFrames);
        return true;
    }

    /// <summary>Takes ownership of the atlas for the hand-over wipe (or returns null when not armed).</summary>
    internal static FadeAtlas TakeAtlas() {
        FadeAtlas current = atlas;
        atlas = null;
        return current;
    }

    internal static Vector2 FromCamera => fromCamera;

    internal static Vector2 ToCamera => toCamera;
}

/// <summary>
/// A wide render of the camera path: a horizontal strip of 320×180 tiles covering every camera position
/// between the death and the savestate, built with a few extra <c>Level.Render</c> passes.
/// </summary>
internal sealed class FadeAtlas : IDisposable {
    private const int TileWidth = 320;

    private readonly float minWorldX;

    internal RenderTarget2D Texture { get; }

    internal int Tiles => Texture.Width / TileWidth;

    internal int PixelWidth => Texture.Width;

    private FadeAtlas(RenderTarget2D texture, float minWorldX) {
        Texture = texture;
        this.minWorldX = minWorldX;
    }

    internal static FadeAtlas Build(Level level, Vector2 fromCamera, Vector2 toCamera) {
        Stopwatch watch = Stopwatch.StartNew();
        RenderTarget2D texture = null;
        Vector2 originalCamera = level.Camera.Position;
        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        Viewport viewport = device.Viewport;
        float distance = Math.Abs(toCamera.X - fromCamera.X);
        int tiles = Math.Max(1, (int)Math.Ceiling((distance + TileWidth) / TileWidth));
        float minWorldX = Math.Min(fromCamera.X, toCamera.X) - 160f;
        try {
            texture = new RenderTarget2D(device, tiles * TileWidth, 180, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            // Warm-up pass: the first Level.Render of the pair goes into a target that was just restored,
            // and its world buffer is not readable yet -- the game always renders once before reading it.
            for (int i = 0; i < tiles; i++) {
                // Render the level from the middle of this tile, then copy its world render into the strip.
                // Twice: the first pass of a freshly bound target only primes the pipeline (same as the
                // engine's first frame after a scene change), the second one is the picture we want.
                level.Camera.Position = new Vector2(minWorldX + 160f + i * TileWidth, fromCamera.Y);
                level.Render();
                level.Render();
                device.SetRenderTarget(texture);
                Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp,
                    DepthStencilState.None, RasterizerState.CullNone);
                Draw.SpriteBatch.Draw(GameplayBuffers.Level.Target, new Rectangle(i * TileWidth, 0, TileWidth, 180), Color.White);
                Draw.SpriteBatch.End();
            }

            device.SetRenderTarget(null);
            device.Viewport = viewport;
            Logger.Info(FadeTransition.LogTag,
                $"Fade transition: atlas built in {watch.ElapsedMilliseconds} ms over {tiles} tiles ({tiles * TileWidth}×180)");
            string dump = Environment.GetEnvironmentVariable("SRT_FADE_DUMP");
            if (!string.IsNullOrEmpty(dump)) {
                try {
                    Color[] pixels = new Color[texture.Width * 180];
                    texture.GetData(pixels);
                    byte[] rgb = new byte[pixels.Length * 3];
                    for (int p = 0; p < pixels.Length; p++) { rgb[p * 3] = pixels[p].R; rgb[p * 3 + 1] = pixels[p].G; rgb[p * 3 + 2] = pixels[p].B; }
                    Directory.CreateDirectory(dump);
                    File.WriteAllBytes(Path.Combine(dump, "atlas.rgb"), rgb);
                } catch (Exception e) { Logger.Warn(FadeTransition.LogTag, "atlas dump failed: " + e.Message); }
            }
        }
        catch (Exception exception) {
            Logger.Warn(FadeTransition.LogTag, $"Fade transition: atlas build failed: {exception.GetType().Name}: {exception.Message}");
            texture?.Dispose();
            texture = null;
        }
        finally {
            level.Camera.Position = originalCamera;
        }

        return texture == null ? null : new FadeAtlas(texture, minWorldX);
    }

    internal Rectangle CropFor(Vector2 camera) {
        int x = (int)Math.Round(camera.X - 160f - minWorldX);
        x = Math.Clamp(x, 0, Math.Max(0, Texture.Width - TileWidth));
        return new Rectangle(x, 0, TileWidth, 180);
    }

    /// <summary>Draws one crop straight to the back buffer and presents it (used while the clone blocks).</summary>
    internal void Present(Vector2 camera) {
        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        Rectangle source = CropFor(camera);
        Rectangle destination = new(0, 0, device.PresentationParameters.BackBufferWidth, device.PresentationParameters.BackBufferHeight);
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone);
        Draw.SpriteBatch.Draw(Texture, destination, source, Color.White);
        Draw.SpriteBatch.End();
        device.Present();
    }

    /// <summary>Debug helper for the PR video: writes the presented crop as raw RGB24 (320×180).</summary>
    internal void DumpPresented(Vector2 camera, int index) {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SRT_FADE_DUMP"))) {
            return;
        }

        try {
            string dir = Path.Combine(Environment.GetEnvironmentVariable("SRT_FADE_DUMP"), "presented");
            Directory.CreateDirectory(dir);
            Color[] pixels = new Color[TileWidth * 180];
            Texture.GetData(0, CropFor(camera), pixels, 0, pixels.Length);
            byte[] rgb = new byte[pixels.Length * 3];
            for (int i = 0; i < pixels.Length; i++) {
                rgb[i * 3] = pixels[i].R;
                rgb[i * 3 + 1] = pixels[i].G;
                rgb[i * 3 + 2] = pixels[i].B;
            }

            File.WriteAllBytes(Path.Combine(dir, $"p{index:000}.rgb"), rgb);
        }
        catch (Exception exception) {
            Logger.Warn(FadeTransition.LogTag, $"Fade transition: dump failed: {exception.Message}");
        }
    }

    /// <summary>Draws one crop, offset so it stays anchored in the world while the camera moves on.</summary>
    internal void DrawCrop(Vector2 cropCamera, Vector2 currentCamera, Rectangle destination, float alpha) {
        Rectangle source = CropFor(cropCamera);
        Vector2 delta = (cropCamera - currentCamera) * (destination.Width / (float)TileWidth);
        Rectangle target = new(destination.X + (int)delta.X, destination.Y + (int)delta.Y, destination.Width, destination.Height);
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.Default, RasterizerState.CullNone);
        Draw.SpriteBatch.Draw(Texture, target, source, Color.White * alpha);
        Draw.SpriteBatch.End();
    }

    public void Dispose() {
        Texture?.Dispose();
    }
}

/// <summary>
/// The hand-over: the clone is done, so the real level can render again. The camera keeps moving from
/// where the clock put it, the last presented crop dissolves into the real render (it is drawn
/// world-anchored so it slides correctly while the camera finishes its move), and Madeline fades in at
/// the savestate.
/// </summary>
internal sealed class FadeHandoverWipe : ScreenWipe {
    private readonly Level level;
    private readonly FadeAtlas atlas;
    private readonly Vector2 cropCamera;
    private readonly Stopwatch clock = new();
    private readonly VertexPositionColor[] unused = new VertexPositionColor[6];
    private readonly Player player;
    private readonly Color playerColor;
    private readonly float playerHairAlpha;
    private float percent;

    public FadeHandoverWipe(Level level, FadeAtlas atlas, Vector2 cropCamera, Action onComplete)
        : base(level, wipeIn: true, onComplete) {
        this.level = level;
        this.atlas = atlas;
        cropCamera = cropCamera;
        this.cropCamera = cropCamera;
        Duration = FadeTransition.CameraMoveDuration;
        player = level.Tracker.GetEntity<Player>();
        if (player != null) {
            playerColor = player.Sprite.Color;
            playerHairAlpha = player.Hair.Alpha;
            player.Sprite.Color = playerColor * 0f;
            player.Hair.Alpha = 0f;
        }

        percent = FadeTransition.Progress;
        Percent = percent;
        clock.Start();
        level.Camera.Position = FadeTransition.CameraAt(percent);
    }

    public override void Update(Scene scene) {
        if (!Completed) {
            percent = FadeTransition.Progress;
            Percent = percent;
            level.Camera.Position = FadeTransition.CameraAt(percent);
            if (player != null) {
                float alpha = Math.Min(1f, (float)clock.Elapsed.TotalSeconds / FadeTransition.HandoverDuration);
                player.Sprite.Color = playerColor * alpha;
                player.Hair.Alpha = playerHairAlpha * alpha;
            }

            if (percent < 1f) {
                return;
            }

            Completed = true;
        }

        base.Update(scene);
        if (Completed) {
            if (player != null) {
                player.Sprite.Color = playerColor;
                player.Hair.Alpha = playerHairAlpha;
            }

            atlas.Dispose();
        }
    }

    public override void Render(Scene scene) {
        if (percent >= 1f) {
            return;
        }

        float alpha = 1f - Math.Min(1f, (float)clock.Elapsed.TotalSeconds / FadeTransition.HandoverDuration);
        if (alpha <= 0f) {
            return;
        }

        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        Rectangle destination = new(0, 0, device.PresentationParameters.BackBufferWidth, device.PresentationParameters.BackBufferHeight);
        atlas.DrawCrop(cropCamera, level.Camera.Position, destination, alpha);
    }
}
