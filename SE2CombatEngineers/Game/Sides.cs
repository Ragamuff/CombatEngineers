using SE2Core;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Whose something is. The game has one faction for all players, and friendly and hostile NPCs.</summary>
internal static class Sides
{
    // The game only knows one hostile owner, whose are the renegades all over its worlds. They are locals, so the main
    // enemy needs an owner of its own, and so does what the locals build. The game does not use these numbers itself;
    // what it asks about owners is answered below.
    private static IdentityId _locals, _enemy;
    private const long Renegades = 2, LocalsNumber = 3, EnemyNumber = 4;
    private static volatile bool _has;

    /// <summary>Worlds from before that have the main enemy where the renegades are.</summary>
    private static bool RenegadesAreLocals => _has && FactoryWorld.LoadingOurs && WorldState.Setup.Renegades && Sessions.Server is { } server && WorldState.Knows(server);

    /// <summary>The game makes such numbers itself only.</summary>
    public static void Bind(System.Reflection.MethodBase? make)
    {
        if (make is not System.Reflection.ConstructorInfo ctor)
            return;
        _locals = (IdentityId)ctor.Invoke(new object[] { LocalsNumber });
        _enemy = (IdentityId)ctor.Invoke(new object[] { EnemyNumber });
        _has = true;
    }

    /// <summary>Any thread. Both count as people of the game: they need no ammunition from a bag and no player behind them.</summary>
    public static bool IsNpc(IdentityId who, bool npc) => npc || _has && (long)who is (LocalsNumber or EnemyNumber) && FactoryWorld.LoadingOurs;

    /// <summary>Any thread. Whether two owners fight each other, or null where the game's own answer is right.</summary>
    public static bool? Fight(IdentityId a, IdentityId b)
    {
        if (!_has || !FactoryWorld.LoadingOurs || (long)a < Renegades && (long)b < Renegades)
            return null;
        bool locals = RenegadesAreLocals;
        // The player and the neutral ones are one party, as in the game.
        int Party(IdentityId who) => (long)who switch { Renegades => locals ? 2 : 1, LocalsNumber => 2, EnemyNumber => 1, _ => 0 };
        return Party(a) != Party(b);
    }

    /// <summary>Server thread. Something made for a side the computer plays, or somebody of any side.</summary>
    public static void Give(Session server, Entity what, Team team)
    {
        var owners = server.Get<OwnershipSessionComponent>();
        if (team == Team.Locals)
            owners.TryTransferOwnership(what, _locals);
        else if (team == Team.Enemy && RenegadesAreLocals)
            owners.TryTransferOwnership(what, _enemy);
        else
            owners.TryTransferToNPC(what, hostile: team);
    }

    public static Side Of(Session session, Entity entity)
    {
        if (entity.TryGetOwner() is not { } owner || session.TryGet<IdentitiesSessionComponent>() is not { } identities)
            return Side.Unknown;
        if (_has && (long)owner is (LocalsNumber or EnemyNumber))
            return (long)owner == LocalsNumber ? Side.Locals : Side.Hostile;
        return identities.IsHostileNPC(owner) ? RenegadesAreLocals ? Side.Locals : Side.Hostile : identities.IsNPC(owner) ? Side.Neutral
            : identities.IsPlayerIdentity(owner) ? Side.Yours : Side.Unknown;
    }

    public static ColorSRGB ColorOf(Side side) => side switch
    {
        Side.Yours => SideText.PlayerRed ? new ColorSRGB(1f, 0.5f, 0.42f, 1f) : new ColorSRGB(0.35f, 0.8f, 1f, 1f),
        Side.Hostile => SideText.PlayerRed ? new ColorSRGB(0.25f, 0.45f, 1f, 1f) : new ColorSRGB(1f, 0.35f, 0.3f, 1f),
        Side.Locals => new ColorSRGB(1f, 0.85f, 0.2f, 1f),
        _ => new ColorSRGB(0.85f, 0.87f, 0.9f, 1f),
    };
}