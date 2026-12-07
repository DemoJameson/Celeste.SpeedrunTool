using System.Linq;

namespace Celeste.Mod.SpeedrunTool.Utils;

/// <summary>
/// Shared detection for mods that render the level through their own render targets instead of the
/// regular <c>GameplayBuffers.Level</c> composition.
/// </summary>
internal static class RenderTargetModUtils {
    private static bool? motionSmoothingLoaded;

    internal static bool MotionSmoothingLoaded =>
        motionSmoothingLoaded ??= Everest.Modules?.Any(module => module.Metadata?.Name == "MotionSmoothing") == true;

    internal static void Reset() {
        motionSmoothingLoaded = null;
    }
}
