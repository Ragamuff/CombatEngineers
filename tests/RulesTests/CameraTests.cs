using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

/// <summary>Flies the strategy camera around a made-up hilly planet (60 km radius, 600 m hills).</summary>
static class CameraTests
{
    const double Radius = 60_000;
    static readonly Vector3D Centre = new(1_000_000, -250_000, 40_000);

    static double SurfaceRadius(Vector3D dir) =>
        Radius + 300 * Math.Sin(dir.X * 400) * Math.Cos(dir.Z * 300) + 300 * Math.Sin(dir.Y * 350);

    static Vector3D Surface(Vector3D at) { var d = Vector3D.Normalize(at - Centre); return Centre + d * SurfaceRadius(d); }
    static double Height(Vector3D at) => (at - Centre).Length() - (Surface(at) - Centre).Length();
    static Vector3 Up(Vector3D at) => (Vector3)Vector3D.Normalize(at - Centre);

    /// <summary>Climbs out of the atmosphere with the key held, moves along up there, and comes back down.</summary>
    public static void Space(Action<string, bool> check)
    {
        const float dt = 1 / 60f;
        const double SpaceFrom = Radius * 1.12; // where the game stops counting us as near the planet
        Vector3D commander = Surface(Centre + new Vector3D(0.3, 0.9, 0.2) * Radius);
        var cam = new RtsCamera();
        cam.Start(commander, Up(commander), new Vector3(0, 0, -1));
        double lowest = double.MaxValue;

        void Step(CameraInput input)
        {
            bool space = (cam.Focus - Centre).Length() > SpaceFrom;
            cam.Update(in input, commander, space ? cam.Up : Up(cam.Focus), dt);
            if ((cam.Focus - Centre).Length() > SpaceFrom) cam.InSpace();
            else cam.FollowGround(Surface(cam.Focus), dt);
            lowest = Math.Min(lowest, Height(cam.Pose(at => Surface(at)).Position));
        }

        for (int i = 0; i < 60; i++) Step(default);
        int frames = 0;
        while ((cam.Focus - Centre).Length() < SpaceFrom + 5000 && frames < 60 * 120) { Step(new CameraInput { Climb = 1 }); frames++; }
        Console.WriteLine($"camera, climb: in space after {frames / 60.0:0.0} s of holding the key");
        check("climbs into space", frames < 60 * 15);

        double high = (cam.Focus - Centre).Length();
        for (int i = 0; i < 300; i++) Step(default);
        check("stays in space when the key is let go", Math.Abs((cam.Focus - Centre).Length() - high) < 1);
        for (int i = 0; i < 300; i++) Step(new CameraInput { PanForward = 1, Fast = true });

        for (int i = 0; i < 60 * 30; i++) Step(new CameraInput { Climb = -1 });
        check("comes back down to the ground", Math.Abs(Height(cam.Focus)) < 1);

        // Hovering: let go half way and fly on over the hills.
        for (int i = 0; i < 120; i++) Step(new CameraInput { Climb = 1 });
        double hover = cam.Altitude;
        for (int i = 0; i < 60 * 30; i++) Step(new CameraInput { PanForward = 1 });
        check("keeps its height while moving", hover > 100 && Math.Abs(cam.Altitude - hover) < 1 && Math.Abs(Height(cam.Focus) - hover) < 250);

        // Zooming right out also works, and never dips into the planet.
        for (int i = 0; i < 300; i++) Step(new CameraInput { Zoom = i < 60 ? -1 : 0 });
        check("zoom reaches far out", cam.Distance > 19_000);
        check("climb and zoom: never underground", lowest > RtsCamera.MinClearance - 0.5);
        Step(new CameraInput { Recenter = true });
        Step(default);
        check("recenter from far away", (cam.Focus - commander).Length() < 1);
    }

    /// <summary>Following a craft: the view keeps its place beside it, over hills and at any height, and stays up there afterwards.</summary>
    public static void Follow(Action<string, bool> check)
    {
        const float dt = 1 / 60f;
        Vector3D craft = Surface(Centre + new Vector3D(0.3, 0.9, 0.2) * Radius);
        craft += (Vector3D)Up(craft) * 1500;
        var cam = new RtsCamera();
        cam.Start(craft, Up(craft), new Vector3(0, 0, -1));
        var none = new CameraInput();
        double worst = 0;
        for (int i = 0; i < 600; i++)
        {
            Vector3D step = new Vector3D(0.8, 0, 0);
            craft += step;
            cam.Move(step);
            cam.Update(in none, craft, Up(cam.Focus), dt);
            cam.Ride(Surface(cam.Focus));
            worst = Math.Max(worst, (cam.Focus - craft).Length());
        }
        check("follow: stays with it", worst < 0.01);
        double height = Height(cam.Focus);
        for (int i = 0; i < 120; i++)
        {
            cam.Update(in none, craft, Up(cam.Focus), dt);
            cam.FollowGround(Surface(cam.Focus), dt);
        }
        check("follow: stays up there afterwards", Math.Abs(Height(cam.Focus) - height) < 2);
    }

    /// <summary>Double click: the view goes to a thing and stays at its height, whether it flies or stands.</summary>
    public static void GoTo(Action<string, bool> check)
    {
        const float dt = 1 / 60f;
        Vector3D commander = Surface(Centre + new Vector3D(0.3, 0.9, 0.2) * Radius);
        var cam = new RtsCamera();
        cam.Start(commander, Up(commander), new Vector3(0, 0, -1));

        void Step(CameraInput input, Vector3D target)
        {
            cam.Update(in input, target, Up(input.Recenter ? target : cam.Focus), dt);
            cam.FollowGround(Surface(cam.Focus), dt);
        }

        foreach (double height in new[] { 2.0, 30, 100, 2000 })
        {
            Vector3D craft = Surface(Centre + new Vector3D(-0.5, 0.2, 0.7) * Radius);
            craft += (Vector3D)Up(craft) * height;
            Step(new CameraInput { Recenter = true }, craft);
            check($"go to craft {height} m up: at once", (cam.Focus - craft).Length() < 3);
            for (int i = 0; i < 120; i++) Step(default, commander);
            check($"go to craft {height} m up: stays", (cam.Focus - craft).Length() < (height < RtsCamera.HoldAbove ? 3 : 1));
            check($"go to craft {height} m up: roofs ignored only when flying", cam.TerrainOnly == height >= RtsCamera.HoldAbove);
        }
        for (int i = 0; i < 60 * 20; i++) Step(new CameraInput { Climb = -1 }, commander);
        check("back on the ground after a flying craft", Math.Abs(Height(cam.Focus)) < 1 && !cam.TerrainOnly);
        cam.KeepDistance(500);
        for (int i = 0; i < 120; i++) Step(default, commander);
        check("pulls back from a big base", Math.Abs(cam.Distance - 500) < 1);
        cam.KeepDistance(20);
        for (int i = 0; i < 120; i++) Step(default, commander);
        check("keeps the zoom for a small craft", Math.Abs(cam.Distance - 500) < 1);
        cam.ComeCloser(150);
        for (int i = 0; i < 120; i++) Step(default, commander);
        check("comes closer for a signal", Math.Abs(cam.Distance - 150) < 1);
    }

    public static void Run(Action<string, bool> check)
    {
        const float dt = 1 / 60f;
        Vector3D commander = Surface(Centre + new Vector3D(0.3, 0.9, 0.2) * Radius);

        foreach (bool fast in new[] { false, true })
        {
            var cam = new RtsCamera();
            cam.Start(commander, Up(commander), new Vector3(0, 0, -1));
            double lowest = double.MaxValue, worstTilt = 1;
            for (int i = 0; i < 60 * 180; i++) // three minutes
            {
                var input = new CameraInput { PanForward = 1, Turn = (i % 900) switch { < 30 => 1, < 60 => -1, _ => 0 }, Zoom = i < (fast ? 4 : 12) ? -1 : 0, DragPitch = i < 200 ? -0.01f : 0, Fast = fast };
                cam.Update(in input, commander, Up(cam.Focus), dt);
                cam.FollowGround(Surface(cam.Focus), dt);
                var (pos, _) = cam.Pose(at => Surface(at));
                lowest = Math.Min(lowest, Height(pos));
                worstTilt = Math.Min(worstTilt, Vector3.Dot(cam.Up, Up(cam.Focus)));
            }
            double travelled = (cam.Focus - commander).Length();
            string how = fast ? "fast" : "normal";
            Console.WriteLine($"camera, {how}: {travelled / 1000:0.0} km from the commander, never lower than {lowest:0.0} m above ground");
            check($"{how}: leaves the old 1200 m limit", travelled > 5_000);
            check($"{how}: never underground", lowest > RtsCamera.MinClearance - 0.5);
            check($"{how}: up follows the planet", worstTilt > 0.999);

            var back = new CameraInput { Recenter = true };
            cam.Update(in back, commander, Up(cam.Focus), dt);
            check($"{how}: recenter returns to the commander", (cam.Focus - commander).Length() < 1);
        }

        // Opened from a ship 5 km up: stay with the ship, don't dive to the ground.
        var high = new RtsCamera();
        Vector3D ship = commander + (Vector3D)Up(commander) * 5000;
        high.Start(ship, Up(ship), new Vector3(0, 0, -1));
        for (int i = 0; i < 120; i++)
        {
            high.Update(default, ship, Up(high.Focus), dt);
            high.FollowGround(Surface(high.Focus), dt);
        }
        check("stays with a ship high up", (high.Focus - ship).Length() < 1);
    }
}