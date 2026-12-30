using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Writes the names of the cloning machine, the storage manager and the research module on their main screens. The big one has none that is large enough.</summary>
internal static class CloningScreens
{
    /// <summary>A screen in the world: its middle, the way it faces, and what stands on it.</summary>
    public sealed record Screen(Vector3D At, Vector3D Out, Vector3D Up, string Text);

    private const double Width = 0.9, Height = 0.65, Shown = 60;
    private static readonly ColorSRGB Back = new(0.01f, 0.02f, 0.03f, 1f), Ink = new(0.55f, 0.95f, 1f, 1f);

    // Where the game's models have their terminals, seen from the block.
    private static readonly (string Block, string Text, Vector3D At, Vector3D Out)[] Places =
    {
        (GridRules.CloningMachine, "CLONING\nMACHINE", new(0.125, 0.4227, -0.4595), new(0, 0, -1)),
        (GridRules.ResearchModule, "RESEARCH\nMODULE", new(0.125, 0.4227, -0.4595), new(0, 0, -1)),
        (GridRules.StorageManager, "STORAGE\nMANAGER", new(0.125, 0.4227, -0.4595), new(0, 0, -1)),
    };

    private static Screen[] _screens = Array.Empty<Screen>(); // replaced as a whole

    /// <summary>Any thread.</summary>
    public static void Set(List<Screen> screens) => Volatile.Write(ref _screens, screens.ToArray());

    /// <summary>The screens of a block, if it has any. <paramref name="stands"/>: its grid.</summary>
    public static void Find(CubeBlockComponent block, string name, Place stands, List<Screen> screens)
    {
        foreach (var place in Places)
        {
            if (place.Block != name)
                continue;
            var at = block.Data.Get<RelativeTransform>();
            var own = new Place((Vector3D)at.Position, at.Orientation);
            screens.Add(new Screen(stands.Point(own.Point(place.At)), stands.Direction(own.Direction(place.Out)), stands.Direction(own.Direction(new Vector3D(0, 1, 0))), place.Text));
        }
    }

    /// <summary>World step, also outside the command view.</summary>
    public static void Draw(UI3DSessionComponent ui)
    {
        Vector3D eye = ui.CameraTransform;
        foreach (var screen in Volatile.Read(ref _screens))
        {
            Vector3D middle = screen.At - eye;
            if (middle.Length() > Shown || Vector3D.Dot(middle, screen.Out) > 0)
                continue;
            Vector3D right = Vector3D.Cross(-screen.Out, screen.Up), behind = middle + screen.Out * 0.015, front = middle + screen.Out * 0.02;
            ui.DrawLine((Vector3)(behind - right * (Width / 2)), Back, (Vector3)(behind + right * (Width / 2)), Back, (Vector3)(screen.Up * (Height / 2)));
            foreach (var (x1, y1, x2, y2) in StrokeText.Lines(screen.Text, Width * 0.85, Height * 0.75))
            {
                Vector3D a = front + right * x1 + screen.Up * y1, b = front + right * x2 + screen.Up * y2, along = Vector3D.Normalize(b - a) * 0.006;
                ui.DrawLine((Vector3)(a - along), Ink, (Vector3)(b + along), Ink, (Vector3)(Vector3D.Cross(along, screen.Out)));
            }
        }
    }
}
