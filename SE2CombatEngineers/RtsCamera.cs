using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>What the player is asking the camera to do this frame. Pan, climb and turn are -1..1.</summary>
public struct CameraInput
{
    public float PanRight, PanForward, Climb, Turn, Zoom;
    public float DragYaw, DragPitch;
    public bool Fast, Recenter;
}

/// <summary>
/// Strategy camera: orbits a focus point that keeps its height above the ground, from the surface up
/// into space. "Up" is away from the planet, so it works anywhere on a round one. Pure maths, no game types.
/// </summary>
public sealed class RtsCamera
{
    public const float MinDistance = 1.5f, MaxDistance = 20_000f;
    /// <summary>The camera itself never gets closer to the terrain than this (metres).</summary>
    public const float MinClearance = 1f;
    /// <summary>Put on something higher above the terrain than this (a flying craft), the view stays at its height.</summary>
    public const float HoldAbove = 15f;

    /// <summary>Closer than this, in metres, the view goes down to the height of people and looks at them, not at their feet.</summary>
    public const float CloseUp = 15f, EyeLevel = 1.2f;

    // Radians the view looks down. High up it may also look level or upwards, and close to people almost level.
    private const float MinPitch = 0.35f, MinPitchClose = 0.02f, MinPitchHigh = -1.2f, MaxPitch = 1.5f;
    private const float ClimbDoubling = 0.6f, TopClimb = 3000f; // seconds held per doubling; m/s
    private const float TurnSpeed = 1.6f, ZoomStep = 0.85f, Smooth = 12f;

    public Vector3D Focus { get; private set; }
    public Vector3 Up { get; private set; } = new(0, 1, 0);
    public float Distance { get; private set; } = 60f;
    /// <summary>How high the focus is kept above the ground, in metres. Not meaningful in space.</summary>
    public double Altitude { get; private set; }

    private Vector3 _heading = new(0, 0, -1);
    private float _pitch = 0.95f, _targetDistance = 60f;
    private bool _grounded; // Altitude is known and held
    private bool _space;
    private bool _placed, _terrainOnly; // put on a target by Start or Recenter; its height counts from the terrain
    private float _climbHeld, _freedom; // 0 near the ground, 1 high up

    /// <summary>Measure from the natural terrain, not from roofs: a craft the view was put on would count as one.</summary>
    public bool TerrainOnly => !_grounded || _terrainOnly || Altitude >= 50;

    public void Start(Vector3D commander, Vector3 up, Vector3 lookForward)
    {
        Focus = commander;
        Altitude = 0;
        _grounded = _space = _terrainOnly = false;
        _placed = true;
        _climbHeld = _freedom = 0;
        Up = Vector3.Normalize(up);
        _heading = Flatten(lookForward);
        Distance = 20f; // starts close and pulls back
    }

    /// <summary>Pulls back if needed, so the view isn't inside the thing it is put on.</summary>
    public void KeepDistance(double least) =>
        _targetDistance = Math.Clamp(Math.Max(_targetDistance, (float)least), MinDistance, MaxDistance);

    /// <summary>Zooms in if needed, to see something that is tiny from here.</summary>
    public void ComeCloser(double most) =>
        _targetDistance = Math.Clamp(Math.Min(_targetDistance, (float)most), MinDistance, MaxDistance);

    /// <param name="target">Where Recenter goes: the commander or a double-clicked grid.</param>
    /// <param name="up">Away from the ground at the current focus (or the target), not at the commander: far away they differ.</param>
    public void Update(in CameraInput input, Vector3D target, Vector3 up, float dt)
    {
        Vector3 wanted = Vector3.Normalize(up);
        // Following a planet changes "up" a little each frame. A big jump means arriving at another one: turn gently.
        if (!input.Recenter && Vector3.Dot(Up, wanted) is > -0.99f and < 0.999f)
            wanted = Vector3.Normalize(Up + (wanted - Up) * (1f - MathF.Exp(-3f * dt)));
        Up = wanted;
        _heading = Flatten(_heading);

        float yaw = -input.Turn * TurnSpeed * dt - input.DragYaw;
        if (yaw != 0)
            _heading = Flatten(Vector3.Transform(_heading, Quaternion.CreateFromAxisAngle(Up, yaw)));
        float freedom = _space ? 1f : (float)Math.Clamp((Altitude - 200) / 800, 0, 1);
        _freedom += (freedom - _freedom) * Blend(dt);
        float least = MinPitchClose + (MinPitch - MinPitchClose) * Math.Clamp((Distance - CloseUp) / 45f, 0f, 1f);
        _pitch = Math.Clamp(_pitch + input.DragPitch, least + (MinPitchHigh - least) * _freedom, MaxPitch);

        if (input.Zoom != 0)
            _targetDistance = Math.Clamp(_targetDistance * MathF.Pow(ZoomStep, input.Zoom * (input.Fast ? 3f : 1f)), MinDistance, MaxDistance);
        Distance += (_targetDistance - Distance) * Blend(dt);

        if (input.Recenter)
        {
            Focus = target;
            _grounded = false;
            _placed = true;
        }

        Vector3 right = Vector3.Cross(_heading, Up);
        Vector3 pan = right * input.PanRight + _heading * input.PanForward;
        if (pan.LengthSquared() > 1f)
            pan = Vector3.Normalize(pan);
        // Faster when zoomed out, so crossing the screen always takes about as long.
        float speed = 10f + Distance * 0.9f, boost = input.Fast ? 3f : 1f;
        Focus += (Vector3D)(pan * (speed * boost * dt));

        // Space is far away, so climbing speeds up the longer the key is held.
        _climbHeld = input.Climb == 0 ? 0 : _climbHeld + dt;
        double climb = input.Climb * Math.Min(speed * MathF.Pow(2, _climbHeld / ClimbDoubling), Math.Max(speed, TopClimb)) * boost * dt;
        if (_grounded)
        {
            climb = Math.Max(climb, -Altitude);
            Altitude += climb;
            if (Altitude < 1)
                _terrainOnly = false;
        }
        Focus += (Vector3D)Up * climb;
    }

    /// <summary>No planet around: nothing to keep a height above.</summary>
    public void InSpace()
    {
        _space = true;
        _grounded = _placed = _terrainOnly = false;
    }

    /// <summary>Glides the focus to its height above the ground found below it.</summary>
    public void FollowGround(Vector3D ground, float dt)
    {
        double height = Along(Focus - ground);
        if (!_grounded)
        {
            Altitude = height > HoldAbove ? height : 0;
            _terrainOnly = _placed && Altitude > 0;
            _placed = false;
        }
        _grounded = true; // from here on cliffs of any height are followed
        _space = false;
        // The higher, the lazier, so hills far below don't shake the view.
        Focus += (Vector3D)Up * ((Altitude - height) * Blend(dt / (1f + (float)Altitude / 50f)));
    }

    /// <summary>What the view follows has moved this far.</summary>
    public void Move(Vector3D by) => Focus += by;

    /// <summary>Instead of FollowGround while the view follows something, which has its own height.</summary>
    public void Ride(Vector3D ground)
    {
        Altitude = Math.Max(0, Along(Focus - ground));
        _grounded = _space = false;
        _placed = true; // afterwards the view stays at this height
    }

    /// <summary>Where the camera goes. <paramref name="terrainAt"/> gives the terrain below or above a point, if known.</summary>
    public (Vector3D Position, Quaternion Orientation) Pose(Func<Vector3D, Vector3D?> terrainAt)
    {
        Vector3 look = Vector3.Normalize(_heading * MathF.Cos(_pitch) - Up * MathF.Sin(_pitch));
        Vector3 up = Vector3.Normalize(_heading * MathF.Sin(_pitch) + Up * MathF.Cos(_pitch));
        Vector3D position = Focus - (Vector3D)(look * Distance) + (Vector3D)Up * (EyeLevel * Math.Clamp(1 - Distance / CloseUp, 0, 1));
        // A hill where the camera wants to be: sit on top of it instead.
        if (terrainAt(position) is { } terrain && Along(position - terrain) < MinClearance)
            position = terrain + (Vector3D)Up * MinClearance;
        return (position, Quaternion.CreateFromForwardUp(look, up));
    }

    private double Along(Vector3D v) => v.X * Up.X + v.Y * Up.Y + v.Z * Up.Z;

    private static float Blend(float dt) => 1f - MathF.Exp(-Smooth * dt);

    /// <summary>The direction with its up/down part removed.</summary>
    private Vector3 Flatten(Vector3 v)
    {
        Vector3 flat = v - Up * Vector3.Dot(v, Up);
        if (flat.LengthSquared() < 1e-4f) // looking straight up or down: any level direction will do
            flat = Vector3.Cross(Up, MathF.Abs(Up.X) < 0.9f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0));
        return Vector3.Normalize(flat);
    }
}
