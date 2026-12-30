using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;

namespace SE2CombatEngineers.Game;

/// <summary>A lamp at the camera of the editor, as bright as the one on a helmet. Only drawn, nothing of it is in the world. Client scene.</summary>
internal static class Lamp
{
    private const float Brightness = 130, Around = 0.3f, Cone = 1.786f, Reach = 50; // those of the game's helmet lamp

    private static Session? _session;
    private static (RootEntity Root, SpotLightEntity Beam, PointLightEntity Glow)? _lit;

    /// <summary>Every frame while the editor is open, with where the camera is.</summary>
    public static void Update(Session session, bool on, WorldTransform eye)
    {
        if (!on || !ReferenceEquals(session, _session))
            Off();
        if (!on)
            return;
        _session = session;
        if (_lit is not { } lit)
        {
            var draw = Keen.VRage.Render.EngineComponents.RenderEngineComponent.Instance.RenderContracts;
            var root = draw.CreateRootEntity("Editor lamp", in eye);
            var white = new ColorLinear(1f, 0.96f, 0.9f) * Brightness;
            try
            {
                lit = (root, draw.CreateSpotLightEntity("Editor lamp beam", white, Cone, RelativeTransform.Identity, root, falloffMultiplier: Reach),
                    draw.CreatePointLightEntity("Editor lamp glow", white * Around, RelativeTransform.Identity, root, glossinessMultiplier: 0f, castShadows: false));
            }
            catch
            {
                root.Dispose();
                throw;
            }
            _lit = lit;
        }
        lit.Root.UpdateTransform(in eye);
    }

    public static void Off()
    {
        if (_lit is not { } lit)
            return;
        _lit = null;
        lit.Beam.Dispose();
        lit.Glow.Dispose();
        lit.Root.Dispose();
    }
}
