using System.Collections;
using System.Reflection;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;

namespace SE2CombatEngineers.Game;

/// <summary>
/// Blocks remember others: what a turret aims at, what gear is locked to, what a button switches. When such a
/// block is no longer in the design the game refuses to save it, so those links are taken out first.
/// </summary>
internal static class LooseEnds
{
    private const int Deepest = 6;

    /// <returns>Where the links were, as "type.field".</returns>
    public static List<string> Cut(EntityBundle bundle)
    {
        var known = new HashSet<Entity>(bundle.Entities.OfType<Entity>());
        var cut = new List<string>();
        foreach (var builder in bundle.Builders)
            foreach (var part in builder.ObjectBuilders)
                if (part != null)
                    Clean(part, known, cut, Deepest);
        return cut;
    }

    /// <summary>For something of the game with fields of its own. A changed struct has to be put back by the caller.</summary>
    /// <returns>Whether something in it was changed.</returns>
    private static bool Clean(object thing, HashSet<Entity> known, List<string> cut, int deep)
    {
        if (deep == 0)
            return false;
        bool changed = false;
        if (thing is IList { IsFixedSize: false, IsReadOnly: false } list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i] is Entity one)
                {
                    if (known.Contains(one))
                        continue;
                    list.RemoveAt(i);
                    cut.Add("a list");
                }
                else if (list[i] is { } item && Inside(item.GetType()) && Clean(item, known, cut, deep - 1) && item.GetType().IsValueType)
                    list[i] = item;
            return false;
        }
        for (var type = thing.GetType(); type != null && type != typeof(object); type = type.BaseType)
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                bool link = field.FieldType == typeof(Entity);
                if (!link && !Inside(field.FieldType) || field.GetValue(thing) is not { } value)
                    continue;
                if (link)
                {
                    if (known.Contains((Entity)value))
                        continue;
                    field.SetValue(thing, null);
                    cut.Add($"{thing.GetType().Name}.{field.Name.Trim('<').Split('>')[0]}");
                    changed = true;
                }
                else if (Clean(value, known, cut, deep - 1) && field.FieldType.IsValueType)
                {
                    field.SetValue(thing, value);
                    changed = true;
                }
            }
        return changed;
    }

    /// <summary>Lists, and the game's own plain data. Not its definitions and other builders, which are the same objects for everybody.</summary>
    private static bool Inside(Type type) => !type.IsPrimitive && !type.IsEnum && !type.IsArray
        && (typeof(IList).IsAssignableFrom(type) && type.IsGenericType && (type.GetGenericArguments()[0] == typeof(Entity) || Inside(type.GetGenericArguments()[0]))
            || type.Namespace is { } name && name.StartsWith("Keen.", StringComparison.Ordinal) && !name.StartsWith("Keen.VRage.Library", StringComparison.Ordinal)
                && !typeof(Keen.VRage.Library.Definitions.Definition).IsAssignableFrom(type) && !typeof(EntityObjectBuilder).IsAssignableFrom(type));
}
