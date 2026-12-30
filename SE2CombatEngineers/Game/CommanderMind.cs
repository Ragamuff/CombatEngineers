using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The commander's orders, and their body. Where to go is decided where the soldiers' ways are (Army), here that is
/// only carried out, by pressing the same buttons the player would.
/// Client scene, every frame while the command view is on; with the view they are the player's again.
/// </summary>
internal static class CommanderMind
{
    private static readonly Route<Order> Route = new(Order.ComesBack);
    private static Order? _order => Route.Now;
    private static Entity? _body, _moved;
    private static Vector3D _last, _speed;
    private static double _toggledAt;
    private static bool _walks;
    private static Order? _sent; // what the other side was told last

    public static Order? Order => _order;
    /// <summary>What they do after that.</summary>
    public static IReadOnlyList<Order> Next => Route.Next;

    public static void Give(Commander who, Order order)
    {
        if (order.Kind == OrderKind.Unload)
        {
            Army.Give(Army.CommanderId, order); // out of the seat, whatever else they are to do
            return;
        }
        if (who.Entity.TryGet<CharacterMovementComponent>()?.CurrentMovementState == CharacterMovementState.Sitting)
        {
            if (order.Kind != OrderKind.Stop)
                BuildTool.Say("Your commander sits in a craft. Press Disembark first.", 4);
            return;
        }
        if (Route.Take(order.Kind == OrderKind.Stop ? null : order, order.Queued, last => order.Home(last, who.Entity.Data.GetWorldTransform().Position)))
            Begin(who, order);
    }

    /// <summary>The order is done, on to the next one.</summary>
    private static void Done(Commander who)
    {
        if (Route.Done() is { } next)
            Begin(who, next);
    }

    private static void Begin(Commander who, Order order)
    {
        // Queued here, not there: the other side only knows the one they are at.
        _sent = order with { Queued = false };
        Army.Give(Army.CommanderId, _sent); // it also puts the tool for it into their hands
    }

    /// <summary>The player's toolbar puts away every tool that was not chosen there, and takes out its own again. Not while they take orders.</summary>
    private static void KeepsTools(Entity body, bool on)
    {
        if (body.TryGet<ToolsComponent>() is { } hands && hands.EquipExternalTools != on)
            hands.EquipExternalTools = on;
    }

    /// <summary>The view was closed, or there is no commander.</summary>
    public static void Leave()
    {
        if (_moved is { } body && GridScanner.Alive(body))
            Press(body, default);
        if (_body is { } ours && GridScanner.Alive(ours))
            KeepsTools(ours, false);
        Route.Set(null);
        _moved = _body = null;
        Army.Commander(null);
    }

    public static void Step(Commander? who, Vector3D up, double dt)
    {
        if (who == null)
        {
            Leave();
            return;
        }
        var body = who.Entity;
        var stands = body.Data.GetWorldTransform();
        Vector3D at = stands.Position;
        KeepsTools(body, true);
        if (!ReferenceEquals(body, _body))
        {
            (_body, _last, _speed) = (body, at, Vector3D.Zero);
            Route.Set(null);
        }
        if (dt > 1e-4)
            _speed = Vector3D.Lerp(_speed, (at - _last) / dt, Math.Min(1, dt * 10));
        _last = at;
        Army.Commander(at);

        // Work they went to by themselves: not any more once that is switched off. And the next one, when they have nothing to do.
        static bool Alone(Order work) => work.Kind == OrderKind.Repair ? Army.CommanderRepairs : Army.CommanderBuilds;
        if (_order is { Auto: true } now && !Alone(now))
            Give(who, new Order(OrderKind.Stop, at));
        else if (Army.TakeCommanderAsk() is { } site && _order == null && Alone(site))
            Give(who, site);
        // Only the other side knows when they are there, the target is gone or the bag is full. With a full bag they stay, unless there is more to do.
        if (_order is { } order && Army.CommanderEnded is { } ended && ReferenceEquals(ended, _sent) && (order.Kind != OrderKind.Harvest || Route.Next.Count > 0))
            Done(who);

        var state = body.TryGet<CharacterMovementComponent>()?.CurrentMovementState;
        if (Army.CommanderErrand is not { } errand || state is null or CharacterMovementState.Sitting)
        {
            if (_moved != null)
                Press(body, default);
            _moved = null;
            _walks = false;
            return;
        }
        bool flies = state == CharacterMovementState.Jetpack;
        if (errand.Flies != flies && RtsView.Now - _toggledAt > 1)
        {
            _toggledAt = RtsView.Now;
            body.TryGet<CharacterMovementControlComponent>()?.RequestStateToggle();
        }
        Vector3D forward = (Vector3D)stands.Orientation.GetForward(), way = errand.Go is { } to ? to - at : Vector3D.Zero;
        Vector3D face = Steering.Along(at, errand.Face ?? errand.Go ?? at, up);
        var steps = flies
            // The game's own way to fly an NPC to a point.
            ? Steering.Fly(errand.Go is { } goal ? (Vector3D)AIMovementComponent.ComputeFlightApproachVelocity(at, goal, Vector3.Zero, (Vector3)_speed, 20) : Vector3D.Zero, face, up, forward, (Vector3D)stands.Orientation.GetRight(), (Vector3D)stands.Orientation.GetUp())
            : errand is { Go: not null, Flies: false } ? Steering.Walk(Steering.Along(Vector3D.Zero, way, up), up, forward, _walks)
            : Steering.Walk(face, up, forward, false) with { Forward = 0 };
        _walks = !flies && steps.Forward > 0;
        Press(body, steps);
    }

    private static void Press(Entity body, Steps steps)
    {
        _moved = body;
        body.TryGet<CharacterMovementControlComponent>()?.RequestMovementChange(new MovementInputs
        {
            Forward = Math.Max(0, steps.Forward), Backward = Math.Max(0, -steps.Forward), Right = Math.Max(0, steps.Right), Left = Math.Max(0, -steps.Right),
            Up = Math.Max(0, steps.Up), Down = Math.Max(0, -steps.Up), Yaw = steps.Turn,
        });
    }
}
