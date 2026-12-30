using Keen.VRage.Game.Components.Animations;
using Keen.Game2.Simulation.WorldObjects.Characters.AnimationsBlackboard;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.VRage.AI;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using SE2Core;
using System.Collections.Immutable;

namespace SE2CombatEngineers.Game;

/// <summary>What people do beside fighting: dig, carry, weld and grind, and hang in the air. Server thread.</summary>
internal static partial class Army
{
    private const double SecondsPerStroke = 0.5, HaulReach = 600, SiteReach = 200, Arm = 4; // metres

    /// <summary>Those with a tool. True when that is what they do now, so there is nothing else to think about.</summary>
    private static bool Work(Session server, Fighter f, double now)
    {
        Vector3D at = f.Body.Data.GetWorldTransform().Position, up = (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetUp();
        string trade = f.Kind?.Name ?? "";
        bool commander = f.Id == CommanderId, welds = commander || trade == Welder, grinds = commander || trade == Grinder, bags = welds || grinds || trade == Miner; // the commander can do it all
        // A welder who has nothing to do helps at the next building site or repairs what is damaged, unless the player doesn't want that.
        if (welds && (f.Builds || f.Repairs) && f.Order.Kind == OrderKind.Stop && f.Target == null && WorkNear(f, at) is { } go)
        {
            if (commander)
                Volatile.Write(ref _commanderAsk, go); // their orders come from where they walk
            else
            {
                f.Route.Set(go);
                Begin(f);
            }
        }
        // Somebody wounded comes before shooting back.
        if (trade == Medic && f.Heals && f.Order.Kind == OrderKind.Stop && WoundedNear(f, at) is { } calls)
        {
            f.Route.Set(calls);
            Begin(f);
        }
        var order = f.Order;
        switch (order.Kind)
        {
            case OrderKind.Heal when trade == Medic:
                if (BodyOf(order.Person) is not { } patient || !Wounded(patient, HealedEnough) || patient.Data.GetWorldTransform().Position is var lies && order.Auto && (lies - at).Length() > HealReach * 1.5)
                    break;
                Use(f, null);
                if ((lies - at).Length() > (now < f.BusyUntil ? HealArm + 1 : HealArm))
                {
                    // Up to them, not into them.
                    Vector3D from = Steering.Along(lies, at, up);
                    Walk(server, f, from.Length() > 1.5 ? lies + Vector3D.Normalize(from) * 1.3 : lies, 1, now);
                    f.WorkedAt = now;
                    f.Doing = $"On the way to heal {NameOf(patient)}";
                    return true;
                }
                Walk(server, f, null, 1, now);
                Face(server, f, lies);
                if (Stroke(f, now) is > 0 and var treated)
                    patient.TryGet<CharacterLifeComponent>()?.Heal((float)(treated * RtsView.Rules.MedicHeals / Math.Max(RtsView.Rules.MedicHealSeconds, 0.1)) / (order.Person == CommanderId ? Toughness : 1));
                f.Doing = $"Healing {NameOf(patient)}";
                return true;
            case OrderKind.Harvest when trade == Miner:
                Harvest(server, f, at, now);
                return true;
            case OrderKind.Harvest when commander && f.Hauls:
                if (Haul(server, f, at, now))
                    return true;
                Use(f, order.DigsWith);
                return false;
            case OrderKind.Build when welds:
                if (Construction.Find(order.Person) is not { } site)
                    break;
                // Beside it: the building can't appear while somebody stands in there.
                double away = Construction.Away(site, at, up);
                if (away is >= SiteNearest and <= SiteFarthest)
                {
                    Walk(server, f, null, 1, now);
                    Face(server, f, site.At);
                    Use(f, HandWelder);
                    if (Stroke(f, now) is > 0 and var seconds)
                        Construction.Help(site.Id, seconds);
                    f.Doing = $"Building \"{site.Name}\"";
                }
                else
                {
                    Vector3D beside = Construction.Beside(site, at, up, SiteKeep);
                    Walk(server, f, GroundAt(server, beside) ?? beside, 1, now);
                    f.Doing = away < SiteNearest ? "Stepping out of the building site" : "On the way to the building site";
                }
                return true;
            case OrderKind.Repair when welds:
                if ((f.Mends ??= GridAt(Own(f.Hostile), order.At) is { } meant ? Rebuilding.WholeOf(meant) : null) is not { } hurt || !GridScanner.Alive(hurt) || hurt.TryGet<CubeGridComponent>() is not { } ours)
                    break;
                // They stand where a block belongs: a few steps away from it.
                if (f.Outside && GridScanner.Bounds(hurt) is { } walls && walls.Distance(at) < 2.5)
                {
                    Vector3D out_ = Steering.Along(walls.Center, at, up);
                    out_ = out_.Length() > 0.1 ? Vector3D.Normalize(out_) : (Vector3D)Vector3.CalculatePerpendicularVector((Vector3)up);
                    Vector3D free = walls.Center + out_ * (walls.HalfExtent.Length() + 4);
                    Walk(server, f, GroundAt(server, free) ?? free, 1, now);
                    f.Doing = $"Stepping out of the way at {NameOf(hurt)}";
                    return true;
                }
                f.Outside = false;
                if (ComeTo(server, f, hurt, now))
                {
                    Face(server, f, GridScanner.Bounds(hurt)?.Center ?? at);
                    Use(f, HandWelder);
                    if (Stroke(f, now) is > 0 and var seconds)
                    {
                        if (!Mend(ours, at, seconds, f.Hostile, out string? lacks))
                            break;
                        f.Outside = lacks == Rebuilding.InTheWay;
                        // Who came by themselves looks for other work until there is enough again.
                        bool leaves = order.Auto && lacks != null && !f.Outside;
                        if (lacks != null && f.Lacks == null && !f.Hostile && (!leaves || Rebuilding.Rest(hurt)))
                            BuildTool.Say($"Can't repair {NameOf(hurt)}, {lacks}.", 6);
                        f.Lacks = lacks;
                        if (leaves)
                            break;
                    }
                    f.Doing = f.Lacks != null ? $"Can't repair {NameOf(hurt)}, {f.Lacks}" : $"Repairing {NameOf(hurt)}";
                }
                else
                    f.Doing = $"On the way to {NameOf(hurt)}";
                return true;
            case OrderKind.Store when bags:
            {
                Use(f, null);
                if ((f.Mends ??= AnyGrid(order.At)) is not { } building || building.TryGet<CubeGridComponent>() is not { } storage)
                {
                    if (order.Repeats) // the building is gone: no more of this
                        f.Route.Set(null);
                    break;
                }
                if (!ComeTo(server, f, building, now))
                {
                    f.Doing = $"Brings their goods to {NameOf(building)}";
                    return true;
                }
                if (Stroke(f, now) <= 0)
                    return true;
                int brought = f.Loot.UnloadAll(Bags(f), storage, IsTool);
                if (brought == 0 && Waits(f, order, now))
                {
                    f.Doing = $"Waits until something fits into {NameOf(building)}";
                    return true;
                }
                if (!order.Repeats) Say(f, brought > 0 ? $"Put {brought} pieces into {NameOf(building)}" : $"Nothing more fits into {NameOf(building)}, or they have nothing to put away");
                break;
            }
            case OrderKind.Fetch when bags && order.Person == 1:
            {
                Use(f, null);
                if ((f.Mends ??= AnyGrid(order.At)) is not { } building || building.TryGet<CubeGridComponent>() is not { } storage)
                {
                    if (order.Repeats) // the building is gone: no more of this
                        f.Route.Set(null);
                    break;
                }
                if (!ComeTo(server, f, building, now))
                {
                    f.Doing = $"On the way to {NameOf(building)} to take goods";
                    return true;
                }
                if (Stroke(f, now) <= 0)
                    return true;
                int taken = Loot.Take(Fleet.Containers(storage), Bags(f), order.Ore);
                if (taken == 0 && Waits(f, order, now))
                {
                    f.Doing = $"Waits for goods at {NameOf(building)}";
                    return true;
                }
                if (!order.Repeats) Say(f, taken > 0 ? $"Took {taken} pieces from {NameOf(building)}" : $"{(order.Ore is { } only ? $"No {BlockCatalog.Text(only.DisplayName)}" : "Nothing")} to take from {NameOf(building)}, or their bag is full");
                break;
            }
            case OrderKind.Fetch when bags:
                // Full: away with it, and back for the rest.
                if (f.Hauls && Haul(server, f, at, now))
                    return true;
                Use(f, null);
                if (PickUp(server, f, at, order.At, now) || BringsRest(f, at))
                    return true;
                break;
            case OrderKind.Attack when trade == Grinder && f.Target is { } enemy && enemy.TryGet<CubeGridComponent>() != null:
            case OrderKind.Grind when grinds:
                if (f.Hauls && Haul(server, f, at, now))
                    return true;
                var target = order.Kind == OrderKind.Attack ? f.Target! : f.Mends ??= AnyGrid(order.At);
                if (target == null)
                    if (BringsRest(f, at)) return true; else break;
                // What falls off belongs to the job: it goes on until there is nothing left of it.
                if (!ReferenceEquals(f.Wrecks, target))
                {
                    Wrecks.Begin(target);
                    f.Wrecks = target;
                }
                if (!Wrecks.Stands(target))
                {
                    if (Wrecks.Next(target, at) is not { } rest)
                        if (BringsRest(f, at)) return true; else break;
                    target = f.Wrecks = rest;
                    if (order.Kind == OrderKind.Attack)
                        f.Target = rest;
                    else
                        f.Mends = rest;
                }
                if (target.TryGet<CubeGridComponent>() is not { } theirs)
                    break;
                if (ComeTo(server, f, target, now, now < f.BusyUntil ? Arm * 2 : Arm))
                {
                    Face(server, f, GridScanner.Bounds(target)?.Center ?? at);
                    Use(f, HandGrinder);
                    if (Stroke(f, now) is > 0 and var seconds)
                    {
                        TakeApart(target, theirs, at, seconds, f.Loot, f.Hostile);
                        if (!f.Loot.Stow(Bags(f), at + up * 1.2) && !f.Loot.Lost)
                            (f.Hauls, f.Loot.Lost) = (f.Unloads, !f.Unloads);
                    }
                    f.Doing = $"Grinding {NameOf(target)} down" + (!f.Loot.Lost ? "" : f.Unloads ? $". The bag is full and no storage with room is within {HaulReach:0} m" : ". The bag is full: the rest falls to the ground, Unload is off");
                }
                else
                    f.Doing = $"On the way to {NameOf(target)}";
                return true;
            default:
                Use(f, commander && order.Kind == OrderKind.Harvest ? order.DigsWith : null);
                return false;
        }
        // Nothing left to do there.
        Use(f, null);
        End(f);
        return false;
    }

    /// <summary>On a haul patrol: there is nothing to load, or no room to unload. They stay a while before they go on.</summary>
    private static bool Waits(Fighter f, Order order, double now)
    {
        if (!order.Repeats)
            return false;
        if (f.HaulWait == 0)
            f.HaulWait = now + Fleet.SecondsToWait;
        return now < f.HaulWait;
    }

    private const double HealReach = 100, HealArm = 3; // metres
    private const float HealedEnough = 0.999f, HurtEnough = 0.97f; // of their health

    /// <summary>On foot, alive, and with less than this much of their health.</summary>
    private static bool Wounded(Entity body, float below) => Living(body) && body.TryGet<Keen.Game2.Simulation.WorldObjects.Shared.SeatableComponent>()?.CurrentSeat == null
        && body.TryGet<CharacterLifeComponent>() is { } life && life.Health < life.MaxHealth * below;

    /// <summary>The nearest wounded person of their side whom no other medic looks after.</summary>
    private static Order? WoundedNear(Fighter f, Vector3D at)
    {
        (Entity Body, double Away)? best = null;
        foreach (var (body, grid) in Own(f.Hostile))
            if (!grid && !ReferenceEquals(body, f.Body) && Number(body) != 0 && Wounded(body, HurtEnough) && (body.Data.GetWorldTransform().Position - at).Length() is var away && away < (best?.Away ?? HealReach)
                && !Ours.Values.Any(o => !ReferenceEquals(o, f) && o.Order.Kind == OrderKind.Heal && ReferenceEquals(BodyOf(o.Order.Person), body)))
                best = (body, away);
        if (best is not { } found)
            return null;
        return new Order(OrderKind.Heal, found.Body.Data.GetWorldTransform().Position, Number(found.Body), Auto: true);

        // 0: people the game itself has put there.
        int Number(Entity body) => Ours.TryGetValue(body, out var one) ? one.Id : body.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCComponent>() == null && !f.Hostile ? CommanderId : 0;
    }

    /// <summary>What a welder can do without being told: first what is to be built, then what is damaged.</summary>
    private static Order? WorkNear(Fighter f, Vector3D at) =>
        f.Builds && Construction.Near(at, SiteReach, f.Hostile) is { } site ? new Order(OrderKind.Build, site.At, site.Id, Auto: true)
        : f.Repairs && Rebuilding.Near(at, SiteReach, f.Hostile) is { } hurt ? new Order(OrderKind.Repair, hurt, Auto: true) : null;

    private const double PickReach = 6, PickArm = 1.8; // metres around the place clicked, and from the item

    /// <summary>How a job of theirs ended, for the player. Any thread can say something.</summary>
    private static void Say(Fighter f, string text)
    {
        if (!f.Hostile)
            BuildTool.Say(text + ".", 4);
    }

    /// <summary>Walks to the floating items around a place and puts them into the bag, one after the other.</summary>
    /// <returns>False when there are none left there, or the bag is full.</returns>
    private static bool PickUp(Session server, Fighter f, Vector3D at, Vector3D around, double now)
    {
        if (Lying(server, around, at, PickReach) is not { } lying)
        {
            if (!f.Unloads || f.Loot.Carried == 0) // else they say so when that is put away
                Say(f, "Nothing more lies there to pick up");
            return false;
        }
        Vector3D there = lying.Data.GetWorldTransform().Position;
        if ((there - at).Length() > PickArm + 1)
        {
            Walk(server, f, there, 1, now);
            f.Doing = "On the way to pick something up";
            return true;
        }
        Walk(server, f, null, 1, now);
        if (Stroke(f, now) <= 0)
            return true;
        if (Lift(server, lying, Bags(f), f.Loot) is { } got)
        {
            f.Doing = $"Picked up {got}";
            return true;
        }
        if (f.Unloads && !f.Loot.Lost)
        {
            f.Loot.Own(Bags(f), IsTool);
            if (f.Loot.Carried > 0)
                return f.Hauls = true;
        }
        Say(f, f.Unloads ? $"Their bag is full, and no storage with room is within {HaulReach:0} m" : "Their bag is full, and Unload is not automatic");
        return false;
    }

    /// <summary>The floating item closest to somebody, of those around a place.</summary>
    public static Entity? Lying(Session server, Vector3D around, Vector3D at, double reach) => server.GetEntitiesOfType<FloatingObjectComponent>()
        .Where(e => GridScanner.Alive(e) && e.TryGet<FloatingObjectComponent>() is { ItemType: not null, PickupBlocked: false } && (e.Data.GetWorldTransform().Position - around).Length() < reach)
        .MinBy(e => (e.Data.GetWorldTransform().Position - at).LengthSquared());

    /// <summary>Puts a floating item into bags or containers, as much as fits.</summary>
    /// <returns>What and how much, or null when nothing fits in.</returns>
    public static string? Lift(Session server, Entity lying, IReadOnlyList<InventoryComponent> into, Loot loot)
    {
        if (lying.TryGet<FloatingObjectComponent>() is not { ItemType: { } item } floating)
            return null;
        double has = (double)floating.Amount, added = 0;
        foreach (var bag in into)
            if (has - added > 0.0001)
                added += (double)bag.AddItemByDef(item, null, (FixedPoint)(has - added), allowPartial: true);
        if (added <= 0)
            return null;
        if (Loot.Goods(item))
            loot.Dug(item, into.Sum(b => (int)(double)b.CountItem(item)), (int)Math.Ceiling(added));
        if (has - added <= 0.0001)
            server.MarkEntityForClose(lying);
        else
            floating.Amount = (FixedPoint)(has - added);
        return $"{added:0.#} {BlockCatalog.Text(item.DisplayName)}";
    }

    /// <summary>Weapons and tools stay with whoever carries them.</summary>
    public static bool IsTool(ItemDefinition item) => Kit.Contains(item.Guid)
        || Singleton<DefinitionManager>.Instance.TryGetDefinition<Keen.Game2.Simulation.WorldObjects.Characters.ToolsConfiguration>(ToolCopies.Tools, out var tools) && tools.ItemPrefabs.Values.Contains(item);

    private static InventoryComponent[] Bags(Fighter f) => f.Body.TryGet<InventoryComponent>(Backpack) is { } bag ? new[] { bag } : Array.Empty<InventoryComponent>();

    /// <summary>The job is done: what is still in the bag goes to a storage first, if there is one.</summary>
    private static bool BringsRest(Fighter f, Vector3D at)
    {
        if (!f.Unloads || f.Loot.Lost || f.Loot.Carried == 0)
            return false;
        if (NextDepot(f, at))
            return f.Hauls = true;
        Say(f, $"{f.Loot.Carried} parts stay in the bag: no storage with room is within {HaulReach:0} m");
        return false;
    }

    /// <summary>The nearest storage with room that has not refused them yet. They have so long to get there and be done.</summary>
    private static bool NextDepot(Fighter f, Vector3D at)
    {
        f.Depot = Fleet.Depot(at, HaulReach, f.Hostile, withRoom: true, f.Refused);
        // Water and oil go into liquid containers, and conveyors can lead on to where there is room.
        if (f.Order.Kind == OrderKind.Harvest && (f.Depot == null || f.Order.DigsWith == Pump))
            f.Depot = Fleet.Depot(at, HaulReach, f.Hostile, withRoom: false, f.Refused);
        if (f.Depot is not { } depot)
            return false;
        f.HaulUntil = RtsView.Now + 60 + (depot.Entity.Data.GetWorldTransform().Position - at).Length() / 2;
        return true;
    }

    /// <summary>Brings what was ground off or dug up to the nearest storage with room, and what does not fit in there to the next one.</summary>
    /// <returns>False when it is all there, or there is nowhere to bring it.</returns>
    private static bool Haul(Session server, Fighter f, Vector3D at, double now)
    {
        Use(f, null);
        if (f.Loot.Carried > 0 && (f.Depot is not { } known || !GridScanner.Alive(known.Entity)))
            NextDepot(f, at);
        if (f.Loot.Carried == 0 || f.Depot is not { } depot)
        {
            f.Refused.Clear();
            f.Loot.Lost = f.Loot.Carried > 0;
            (f.Hauls, f.Depot, f.WorkedAt) = (false, null, now);
            return false;
        }
        if (!ComeTo(server, f, depot.Entity, now))
            f.Doing = $"Brings {f.Loot.Carried} pieces to {NameOf(depot.Entity)}";
        else if (Stroke(f, now) > 0)
        {
            f.Doing = $"Unloading at {NameOf(depot.Entity)}";
            if (f.Loot.Unload(Bags(f), depot.Grid) is > 0 and var brought)
            {
                Log.Write($"{f.Name} {f.Id}: unloaded {brought} pieces at {NameOf(depot.Entity)}, {f.Loot.Carried} left.");
                f.HaulUntil = now + 30; // it goes on
            }
            else if (f.Loot.Carried > 0)
                Refuse("is full");
        }
        if (f.Depot != null && now > f.HaulUntil)
            Refuse("can't be reached");
        return true;

        void Refuse(string why)
        {
            Log.Write($"{f.Name} {f.Id}: {NameOf(depot.Entity)} {why}, looks for another storage for {f.Loot.Carried} pieces.");
            f.Refused.Add(depot.Entity);
            f.Depot = null;
        }
    }

    private const double SiteNearest = 7, SiteKeep = 10, SiteFarthest = 14; // metres from the hologram

    /// <summary>Somebody with nothing to do leaves the place where a building is to appear.</summary>
    private static void MakeRoom(Fighter f)
    {
        var stands = f.Body.Data.GetWorldTransform();
        Vector3D up = (Vector3D)stands.Orientation.GetUp();
        if (Construction.Around(stands.Position, up, 1.5) is not { } site)
            return;
        f.Route.Set(new Order(OrderKind.Move, Construction.Beside(site, stands.Position, up, SiteKeep)));
        Begin(f);
    }

    /// <summary>Turns to what they work on.</summary>
    private static void Face(Session server, Fighter f, Vector3D to)
    {
        if (f.Id == CommanderId)
        {
            _way = _way is { } way ? way with { Face = to } : new Errand(null, to, Jets(f));
            return;
        }
        if (!f.Walking && !f.Hovers)
            MovementOf(server, f.Body)?.SetFacingOverride(to);
    }

    /// <summary>A grid of either side.</summary>
    public static Entity? AnyGrid(Vector3D at) => GridAt(Foes(true).Concat(Foes(false)).ToList(), at);

    /// <summary>From here on nobody repairs a block.</summary>
    public const float WholeEnough = 0.999f;

    /// <summary>So many seconds of welding: parts that fell off first, then the damaged blocks next to a place, then those that were destroyed. The side of the welder pays for the parts.</summary>
    /// <param name="lacks">Why it could not repair anything, or null.</param>
    /// <returns>False when nothing is broken or missing.</returns>
    public static bool Mend(CubeGridComponent grid, Vector3D at, double seconds, Team hostile, out string? lacks)
    {
        lacks = null;
        if (!hostile && Rebuilding.Reattach(grid, at))
            return true;
        double blocks = seconds / Math.Max(RtsView.Rules.WelderSecondsPerBlock, 0.1);
        var tooDear = new HashSet<CubeBlockComponent>();
        string? why = lacks = null;
        bool mended = false;
        for (int i = 0; i < MostBlocks && blocks > 0; i++)
        {
            if (Next(grid, at, b => !b.IsDestroyed && b.EffectiveBuildProgress < WholeEnough && !tooDear.Contains(b)) is not { } broken)
                break;
            float from = broken.EffectiveBuildProgress, more = (float)Math.Min(blocks, 1);
            if (Treasury.PayRepair(PartsOf(broken.Definition, from, Math.Min(1, from + more)), hostile) is { } not)
            {
                why ??= not;
                tooDear.Add(broken); // maybe there is enough for another one
                if (tooDear.Count >= 3)
                    break; // looking for the next one takes time
                continue;
            }
            broken.ChangeBuildProgress(more);
            mended = true;
            blocks--;
        }
        lacks = mended ? null : why;
        if (tooDear.Count > 0 || blocks <= 0)
            return true;
        bool more_ = Rebuilding.PutBack(grid, at, blocks, hostile, out string? not_);
        lacks = mended ? null : not_;
        if (!mended && !more_)
            Rebuilding.Finished(grid.Entity);
        return mended || more_;
    }

    /// <summary>What it takes to bring a block from one state to a better one.</summary>
    public static List<(Guid Id, double Amount)> PartsOf(CubeBlockDefinition made, float from, float to)
    {
        var all = new List<(Guid, double)>();
        if (made.Items.IsDefaultOrEmpty)
            return all;
        using Buffer<ItemAmount> buffer = default;
        BufferReference<ItemAmount> parts = buffer;
        made.GetItemsForProgress(parts, Math.Clamp(from, 0, 1), to);
        foreach (var part in buffer)
            if (part.Item is { } item && part.Amount > 0)
                all.Add((item.Guid, (double)part.Amount));
        return all;
    }

    /// <summary>So many seconds of grinding.</summary>
    /// <param name="loot">Gets what the blocks were built from.</param>
    /// <param name="hostile">Whose grinder it is.</param>
    public static void TakeApart(Entity body, CubeGridComponent grid, Vector3D at, double seconds, Loot loot, Team hostile)
    {
        if (!hostile)
            Rebuilding.TakenDown(body);
        double blocks = seconds / Math.Max(RtsView.Rules.GrinderSecondsPerBlock, 0.1);
        for (int i = 0; i < MostBlocks && blocks > 0; i++, blocks--)
            if (Next(grid, at, b => !b.IsDestroyed) is { } block)
            {
                var (made, progress) = (block.Definition, block.BuildProgress);
                body.TryGet<GridDamageReceiverComponent>()?.DealDamage(block, (float)(made.MaxHealth * Math.Min(blocks, 1)));
                if (!block.IsDestroyed)
                    continue;
                using Buffer<ItemAmount> buffer = default;
                BufferReference<ItemAmount> parts = buffer;
                made.GetItemsForProgress(parts, 0, progress);
                foreach (var part in buffer)
                    loot.Add(part.Item, (int)(double)part.Amount);
            }
    }

    private const int MostBlocks = 12; // in one stroke

    /// <summary>Seconds since the last stroke when it is time for the next one, else 0.</summary>
    private static double Stroke(Fighter f, double now)
    {
        f.BusyUntil = now + 1.5;
        double passed = now - f.WorkedAt;
        if (passed < SecondsPerStroke)
            return 0;
        f.WorkedAt = now;
        return Math.Min(passed, 2 * SecondsPerStroke); // not for the time they were on their way
    }

    /// <summary>The block closest to somebody that is worth it.</summary>
    private static CubeBlockComponent? Next(CubeGridComponent grid, Vector3D at, Func<CubeBlockComponent, bool> good)
    {
        CubeBlockComponent? best = null;
        double nearest = double.PositiveInfinity;
        grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            if (!good(b))
                return;
            double away = (b.Entity.Data.GetWorldTransform().Position - at).LengthSquared();
            if (away < nearest)
                (nearest, best) = (away, b);
        }, includeSubgrids: false);
        return best;
    }

    /// <summary>Takes a tool out instead of the weapon, or the weapon again. Hands does it.</summary>
    private static void Use(Fighter f, Guid? tool) => f.Holds = tool;

    private static readonly System.Reflection.FieldInfo? Requested = Bind.Field(typeof(ToolsComponent), "_requestedTools", out _);

    /// <summary>
    /// Puts what they should hold into their hands, over two or three calls. Not with HoldTemporaryTool: the game
    /// only gives them a tool that way if it is in their inventory, and else leaves their hands empty.
    /// </summary>
    private static void Hands(Fighter f)
    {
        bool commander = f.Id == CommanderId;
        // What the player holds stays in the commander's hands until there is something to do.
        if (commander && !f.Equipped && f.Holds == null && f.Order.Kind is not (OrderKind.Attack or OrderKind.AttackMove or OrderKind.Patrol))
            return;
        if (!commander && (f.Kind == null || f.Kind.Tool == null && f.Kind.Weapon != Pistol) || f.Body.TryGet<ToolsComponent>() is not { } hands
            || !Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(f.Holds ?? f.Kind?.Weapon ?? Rifle, out var wanted) || hands.IsToolEquipped(wanted))
            return;
        if (commander)
        {
            // The game may be changing it itself just now. Two at once would leave a second tool behind.
            double now = RtsView.Now;
            if (hands.IsToolSettled && !hands.IsEquipInProgress)
                f.UnsettledAt = 0;
            else if (f.UnsettledAt == 0)
                f.UnsettledAt = now;
            if (f.UnsettledAt > 0 && now - f.UnsettledAt < 3)
                return;
            // It takes out what the player chose last whenever something in their bag changes. So this is what they chose.
            Requested?.SetValue(hands, ImmutableArray.Create(wanted));
        }
        if (hands.CurrentTool != null)
            hands.DequipToolDirect();
        else if (hands.LocalTool == null) // the last one is gone
        {
            if (commander)
                Equip(f.Body); // one they threw away is there again
            else if (!f.Equipped)
                Carry(f.Body, f.Kind!); // from an older save they may have only a rifle
            if (commander)
            {
                // Something else puts it away each time: better the wrong tool than a new one every second.
                double now = RtsView.Now;
                f.Lost = f.Drawn == wanted.Guid && now - f.DrawnAt < 3 ? f.Lost + 1 : 0;
                (f.Drawn, f.DrawnAt) = (wanted.Guid, now);
                if (f.Lost == 5)
                    Log.Write($"The commander can't keep {wanted.DebugNameShort} in their hands.");
                if (f.Lost >= 5)
                    return;
            }
            hands.EquipToolDirect(wanted);
            if (!f.Equipped || commander)
                Log.Write($"{f.Name} {f.Id}: took out {wanted.DebugNameShort}.");
            f.Equipped = true;
        }
    }

    /// <summary>
    /// Moves them as if their tool was running while they work. The tool itself stays off: ours decide on their own
    /// what gets built, ground or dug, and the game's would do it a second time.
    /// </summary>
    private static void Show(Fighter f, double now)
    {
        bool works = f.Holds != null && now < f.BusyUntil;
        if (works == f.Shows || f.Body.TryGet<AnimationBlackboardComponent>() is not { } board)
            return;
        f.Shows = works;
        board.ChangeBool(ImmutableSingleton<BlackboardConstants.BoolKeys>.Instance.EquippedHandToolActive, works);
        board.ChangeString(ImmutableSingleton<BlackboardConstants.StringKeys>.Instance.EquippedHandToolState,
            works ? ImmutableSingleton<BlackboardConstants.ToolStates>.Instance.Working : ImmutableSingleton<BlackboardConstants.ToolStates>.Instance.Idle);
    }

    // ------------------------------------------------------------------ getting there

    /// <summary>Goes to a place. True when they are there.</summary>
    private static bool Come(Session server, Fighter f, Vector3D to, double stop, double now)
    {
        var stands = f.Body.Data.GetWorldTransform();
        bool there = Steering.Along(stands.Position, to, (Vector3D)stands.Orientation.GetUp()).Length() < stop;
        Walk(server, f, there ? null : to, stop, now);
        return there;
    }

    /// <summary>Goes right up to a grid, also one in the air.</summary>
    /// <param name="arm">How close. More for those who are at it already, or they would go after it with every block that comes off.</param>
    private static bool ComeTo(Session server, Fighter f, Entity grid, double now, double arm = Arm)
    {
        var stands = f.Body.Data.GetWorldTransform();
        Vector3D at = stands.Position, up = (Vector3D)stands.Orientation.GetUp();
        if (GridScanner.Bounds(grid) is not { } box)
            return false;
        bool high = Above(server, grid, box.Center, up) > Steering.High;
        double wide = Wide(grid);
        if (high && f.Flies && Steering.Along(at, box.Center, up).Length() < wide + 60)
        {
            // Towards it until they touch it nearly.
            Vector3D to = box.Distance(at) < Arm * 0.7 ? at : box.Center + Vector3D.Normalize(at - box.Center) * Math.Max((at - box.Center).Length() - box.Distance(at) + 1.5, 1);
            Hover(server, f, to, box.Center);
            return box.Distance(at) < arm;
        }
        if (box.Distance(at) < arm)
        {
            Walk(server, f, null, 1, now);
            return true;
        }
        Walk(server, f, high ? GroundAt(server, box.Center) ?? box.Center : box.Center, 3, now, wide + 15);
        return false;
    }

    /// <summary>How far the underside of something is above the ground. 0 in space.</summary>
    private static double Above(Session server, Entity what, Vector3D middle, Vector3D up)
    {
        if (GroundAt(server, middle) is not { } ground)
            return 0;
        double half = GridScanner.Bounds(what) is { } box && what.TryGet<CubeGridComponent>() != null ? box.HalfExtent.Y : 0;
        return Vector3D.Dot(middle - ground, up) - half;
    }

    /// <summary>Hangs in the air at a place.</summary>
    private static bool Hover(Session server, Fighter f, Vector3D to, Vector3D face)
    {
        var walk = MovementOf(server, f.Body);
        if (walk == null && f.Id != CommanderId)
            return false;
        if (ControllerOf(server, f.Body) is { } brain)
            Wake(brain);
        if (!Hold(f, walk, to, face))
            return false;
        if (!f.Hovers)
            Log.Write($"{f.Name} {f.Id}: flies up.");
        (f.Hovers, f.Walking) = (true, false);
        f.Cruises = f.Lands = false;
        (f.Sank, f.SankAt, f.Rests) = (default, 0, false);
        return true;
    }

    /// <summary>Straight down to the ground, and the jetpack off.</summary>
    private static void ComeDown(Session server, Fighter f, AIMovementComponent? walk, double now)
    {
        var stands = f.Body.Data.GetWorldTransform();
        Vector3D at = stands.Position, up = (Vector3D)stands.Orientation.GetUp();
        // What is right below them: a roof, a rock, or the ground itself. The planet doesn't know of rocks that lie on it,
        // and going on down with the jetpack on makes them slide off.
        var ground = GroundAt(server, at);
        if (ground != null && Below(server, f.Body, at, up) is { } firm)
            ground = firm;
        if (now - f.SankAt > 1)
        {
            // It may also be a roof they stand on.
            f.Rests = f.SankAt > 0 && (at - f.Sank).Length() < 0.4;
            (f.Sank, f.SankAt) = (at, now);
        }
        if (ground is { } below && Vector3D.Dot(at - below, up) > 1 && !f.Rests && Hold(f, walk, below + up * 0.3, f.Fires && f.Target is { } foe ? AimAt(foe) : at + (Vector3D)stands.Orientation.GetForward() * 20))
            return;
        if (walk == null)
        {
            // Told until it is off.
            f.Hovers = ground != null && Jets(f);
            _way = f.Hovers ? new Errand(null, null, false) : null;
            return;
        }
        walk.Stop();
        walk.ClearFacingOverride();
        if (ground != null)
            f.Body.TryGet<CharacterMovementComponent>()?.TurnOffJetpack();
        f.Hovers = false;
    }

    // ------------------------------------------------------------------ ore

    /// <summary>Seconds until they look for a storage with room again, after none took it.</summary>
    public const double HaulAgain = 30;

    /// <summary>A miner digs until the bag is full, brings it to a storage, unless Unload is off, and comes back.</summary>
    private static void Harvest(Session server, Fighter f, Vector3D at, double now)
    {
        if (f.Order.Ore is not { } ore || f.Body.TryGet<InventoryComponent>(Backpack) is not { } bag)
        {
            End(f);
            return;
        }
        if (f.Hauls)
        {
            if (Haul(server, f, at, now))
                return;
            f.LookAt = now + HaulAgain;
        }
        bool empty = f.Dig is { Rest: null } done && done.Bank < 1;
        if (empty && (f.Loot.Carried == 0 || f.Loot.Lost || !f.Unloads))
        {
            if (f.Loot.Carried > 0)
                Say(f, $"Everything is dug up. {f.Loot.Carried} pieces stay in the bag" + (f.Unloads ? $": no storage with room is within {HaulReach:0} m" : ", Unload is off"));
            End(f);
            return;
        }
        if (!Come(server, f, f.Order.At, Arm, now))
        {
            f.Doing = "On the way to the ore";
            return;
        }
        int has = (int)(double)bag.CountItem(ore);
        if (f.FullWith > 0 && has >= f.FullWith)
        {
            // They wait until there is room again, somewhere or in the bag.
            Use(f, null);
            Walk(server, f, null, 1, now);
            f.WorkedAt = now;
            if (f.Route.Next.Count > 0 && (!f.Unloads || f.Loot.Lost))
                End(f); // on to what else they were told
            else if (f.Unloads && now >= f.LookAt)
                f.Hauls = true;
            else
                f.Doing = f.Unloads ? $"Their bag is full, and no storage with room is within {HaulReach:0} m" : "Their bag is full, Unload is off";
            return;
        }
        f.FullWith = 0;
        Use(f, f.Order.DigsWith);
        if (Dig(server, f, now, RtsView.Rules.MinerPerMinute))
            return;
        has = (int)(double)bag.CountItem(ore);
        if (f.Dig is { Rest: null } none && none.Bank < 1)
            f.Hauls = f.Unloads && f.Loot.Carried > 0;
        else
        {
            f.FullWith = Math.Max(1, has);
            f.Hauls = f.Unloads && f.Loot.Carried > 0;
            if (has == 0)
                f.Doing = "Their bag is full of other things";
        }
    }

    /// <summary>Somebody digs ore up by hand and puts it into their bag.</summary>
    /// <returns>False when there is nothing more to dig, or no room for it.</returns>
    private static bool Dig(Session server, Fighter f, double now, double perMinuteAtTop)
    {
        double passed = Math.Min(now - f.WorkedAt, 5);
        if (f.Dig is { Rest: not null })
            f.BusyUntil = now + 1.5;
        if (passed < SecondsPerStroke)
            return true;
        f.WorkedAt = now;
        if (f.Order.Ore is not { } ore || f.Body.TryGet<InventoryComponent>(Backpack) is not { } bag)
        {
            f.Doing = "Their bag was not found";
            return true;
        }
        Vector3D up = (Vector3D)f.Body.Data.GetWorldTransform().Orientation.GetUp(), foot = f.Order.At;
        if (f.Dig == null)
        {
            if (Ores.At(foot, up) is not { } found || !ReferenceEquals(found.Item, ore))
            {
                f.Doing = "Looking for the ore";
                return true;
            }
            f.Dig = SE2CombatEngineers.Dig.Of(found.Body);
            f.DugFrom = null;
        }
        // Every search of the ground is compared once, if it was one of this place.
        if (!ReferenceEquals(f.DugFrom, Ores.LastSearch) && Ores.Knows(foot))
        {
            f.DugFrom = Ores.LastSearch;
            f.Dig.Rest = Mining.Rest(f.Dig, Ores.Bodies, foot, up, double.PositiveInfinity);
        }
        if (f.Dig is { Rest: null } empty && empty.Bank < 1)
        {
            f.Doing = "Everything here is dug up";
            return false;
        }
        double perMinute = perMinuteAtTop * OreMap.SpeedAt(f.Dig.Rest?.Depth ?? 0, RtsView.Rules.HalfSpeedDepth);
        f.Dig.Wait(perMinute, passed);
        Mines.Work(server, f.Dig, ore, foot, up, wide: 2.5, shaft: false);
        int due = Mines.Due(f.Dig);
        if (due > 0)
        {
            int kept = (int)(double)bag.AddItemByDef(ore, null, (FixedPoint)due, allowPartial: true);
            f.Dig.Bank += due - kept;
            if (kept > 0)
                f.Loot.Dug(ore, (int)(double)bag.CountItem(ore), kept);
            if (kept < due)
            {
                int all = (int)(double)bag.CountItem(ore);
                f.Loot.Dug(ore, all, all); // also what they had before the world was loaded
                f.Doing = "Their bag is full";
                return false;
            }
        }
        f.Doing = FormattableString.Invariant($"Digging, {perMinute:0} per minute. They carry {(double)bag.CountItem(ore):0}");
        return true;
    }
}
