using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers;

/// <summary>
/// Decides where the game should load ships and bases for the command view. Every move makes the game
/// create and remove things, so it doesn't chase a view that is racing past.
/// </summary>
public sealed class LoadPlanner
{
    public const double MinMove = 300, TooFast = 1500, SecondsBetweenMoves = 1; // metres, m/s

    public Vector3D? Place { get; private set; }

    private Vector3D _last;
    private double _lastAt = double.NegativeInfinity, _movedAt = double.NegativeInfinity;

    public void Clear()
    {
        Place = null;
        _lastAt = _movedAt = double.NegativeInfinity;
    }

    /// <summary>Call every frame with the point being looked at. True when Place has changed.</summary>
    public bool Update(Vector3D target, double now)
    {
        double dt = now - _lastAt;
        bool racing = double.IsFinite(dt) && dt > 0 && (target - _last).Length() / dt > TooFast;
        _last = target;
        _lastAt = now;
        if (racing || now - _movedAt < SecondsBetweenMoves || Place is { } place && (target - place).Length() < MinMove)
            return false;
        Place = target;
        _movedAt = now;
        return true;
    }
}