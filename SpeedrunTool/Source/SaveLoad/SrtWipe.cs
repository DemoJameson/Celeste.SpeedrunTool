using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace Celeste.Mod.SpeedrunTool.SaveLoad;

/// <summary>
/// Minimal full-screen black fade for SRT's own load transition. Level.Render draws only
/// Level.Wipe (it does not render Scene.RendererList), so this has to derive from ScreenWipe.
/// </summary>
internal sealed class SrtWipe : ScreenWipe {
    private const float VirtualWidth = 1920f;
    private const float VirtualHeight = 1080f;
    private static readonly VertexPositionColor[] Quad = CreateQuad();

    public SrtWipe(Scene scene, Action onComplete, float duration)
        : base(scene, wipeIn: true, onComplete) {
        Duration = duration;
    }

    public override void Render(Scene scene) {
        DrawBlack(1f - Percent);
    }

    internal static void DrawBlack(float alpha) {
        if (alpha <= 0f) {
            return;
        }

        Color color = Color.Black * alpha;
        for (int i = 0; i < Quad.Length; i++) {
            Quad[i].Color = color;
        }

        Viewport viewport = Engine.Graphics.GraphicsDevice.Viewport;
        GFX.DrawVertices(Matrix.CreateScale(viewport.Width / VirtualWidth, viewport.Height / VirtualHeight, 1f), Quad, Quad.Length, null, BlendState.AlphaBlend);
    }

    private static VertexPositionColor[] CreateQuad() {
        Vector3 topLeft = new(0f, 0f, 0f);
        Vector3 topRight = new(VirtualWidth, 0f, 0f);
        Vector3 bottomLeft = new(0f, VirtualHeight, 0f);
        Vector3 bottomRight = new(VirtualWidth, VirtualHeight, 0f);
        return [
            new(topLeft, Color.Black), new(topRight, Color.Black), new(bottomRight, Color.Black),
            new(topLeft, Color.Black), new(bottomRight, Color.Black), new(bottomLeft, Color.Black),
        ];
    }
}
