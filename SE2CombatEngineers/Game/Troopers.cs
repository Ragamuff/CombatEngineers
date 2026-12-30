using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2CombatEngineers.Game;

/// <summary>Finds the bodies one sees for the people Army knows. Client scene, while the command view is on.</summary>
internal static class Troopers
{
    private const double Near = 4, Lost = 15, SecondsBetweenLooks = 0.5;
    private static readonly Dictionary<int, Entity> Bodies = new();
    private static double _next, _swapAt;

    /// <summary>Without the hostile ones nobody sees.</summary>
    public static Trooper[] Seen { get; private set; } = Array.Empty<Trooper>();

    /// <summary>The bodies of those.</summary>
    public static Entity[] Unseen { get; private set; } = Array.Empty<Entity>();

    public static void Clear()
    {
        Bodies.Clear();
        Seen = Array.Empty<Trooper>();
        Unseen = Array.Empty<Entity>();
    }

    /// <summary>The dead lie around for a while, and the living often stand right beside them.</summary>
    private static bool Lives(Entity body) => body.TryGet<CharacterLifeComponent>() is not { IsAlive: false };

    /// <summary>Two who stood close together when they were matched can have each other's body.</summary>
    private static void Swap(IReadOnlyList<Person> people)
    {
        double Off(Person p, Entity body) => (body.Data.GetWorldTransform().Position - p.At).Length();
        var off = people.Where(p => !p.Aboard && Bodies.TryGetValue(p.Id, out var body) && Off(p, body) > 1.5).ToArray();
        for (int i = 0; i < off.Length; i++)
            for (int j = i + 1; j < off.Length; j++)
            {
                var (a, b) = (Bodies[off[i].Id], Bodies[off[j].Id]);
                if (Off(off[i], b) + Off(off[j], a) + 2 < Off(off[i], a) + Off(off[j], b))
                    (Bodies[off[i].Id], Bodies[off[j].Id]) = (b, a);
            }
    }

    public static void Step(Session client, Entity? commander)
    {
        var people = Army.People;
        foreach (int gone in Bodies.Where(b => !GridScanner.Alive(b.Value) || people.All(p => p.Id != b.Key)).Select(b => b.Key).ToList())
            Bodies.Remove(gone);
        // A body can be somebody else's, taken for theirs while they stood close together: then the two soon part.
        var without = RtsView.Now < _next ? Array.Empty<Person>() : people.Where(p => !Bodies.TryGetValue(p.Id, out var body) || !p.Aboard && (!Lives(body) || (body.Data.GetWorldTransform().Position - p.At).Length() > Lost)).ToArray();
        if (without.Length > 0)
        {
            _next = RtsView.Now + SecondsBetweenLooks;
            foreach (var p in without)
                Bodies.Remove(p.Id);
            var sure = Bodies.Values.ToHashSet();
            var free = client.GetEntitiesOfType<CharacterComponent>().Where(e => GridScanner.Alive(e) && Lives(e) && !ReferenceEquals(e, commander) && !sure.Contains(e)).ToList();
            foreach (var p in without)
            {
                if (free.Count == 0)
                    break;
                var body = free.MinBy(e => (e.Data.GetWorldTransform().Position - p.At).LengthSquared())!;
                if ((body.Data.GetWorldTransform().Position - p.At).Length() > Near)
                    continue;
                Bodies[p.Id] = body;
                free.Remove(body);
            }
        }
        if (RtsView.Now >= _swapAt)
        {
            _swapAt = RtsView.Now + SecondsBetweenLooks;
            Swap(people);
        }
        Unseen = people.Where(p => Bodies.ContainsKey(p.Id) && !Fog.Sees(p)).Select(p => Bodies[p.Id]).ToArray();
        Seen = people.Where(p => Bodies.ContainsKey(p.Id) && Fog.Sees(p)).Select(p => new Trooper(Bodies[p.Id], p.Name, Health.OfCommander(p.Health, p.MaxHealth), p)).ToArray();
    }
}
