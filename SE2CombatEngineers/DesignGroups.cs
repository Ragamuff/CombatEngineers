namespace SE2CombatEngineers;

/// <summary>Sorts designs into the tabs of the blueprint bar.</summary>
public static class DesignGroups
{
    /// <summary>Made in spaceports and space docks, beside the spacecraft.</summary>
    public const string IonCraft = "Ion craft";
    /// <summary>What a spaceport and a space dock make: both kinds that fly in space.</summary>
    public const string SpaceCraft = "Spacecraft and ion craft";
    public const string Unfinished = "Unfinished", Population = "Population centre", Logistics = "Logistics", FromCentre = "People", Workers = "Workers", Turrets = "Turrets", Radars = "Radar", Research = "Research";
    /// <summary>Not units: what a research building can find out.</summary>
    public const string Topics = "Topics";

    /// <summary>Tabs of the bar in this order. Units are not here: they come out of a garage, hangar or spaceport.</summary>
    public static readonly IReadOnlyList<string> Order = new[]
    {
        Population, "Mining", "Smelting", "Fabricating", Research, "Power", Logistics, "Barracks", Turrets, Radars, "Garages", "Hangars", "Spaceports", "Space docks", Unfinished,
    };

    /// <summary>Building tab and the units made there, or the people trained there.</summary>
    private static readonly (string Building, string Units)[] Makers = { ("Garages", "Vehicles"), ("Hangars", "Aircraft"), ("Spaceports", SpaceCraft), ("Space docks", SpaceCraft), ("Barracks", "Infantry"), (Population, FromCentre), (Research, Topics) };

    /// <summary>True if a design is shown in a tab.</summary>
    public static bool Shows(string tab, Classification category) => Of(category) is var group
        && (group == tab || tab == SpaceCraft && group is "Spacecraft" or IonCraft || tab == FromCentre && group is "Militia" or Workers);

    /// <summary>The units this building makes, or null.</summary>
    public static string? MadeIn(Classification category)
    {
        string group = Of(category);
        return Makers.FirstOrDefault(m => m.Building == group).Units;
    }

    /// <summary>The building tabs whose buildings make these units ("Hangars or Space docks"), or null for buildings and unfinished ones.</summary>
    public static string? MakersOf(string units) =>
        Makers.Where(m => m.Units == units || m.Units == SpaceCraft && units is "Spacecraft" or IonCraft).Select(m => m.Building).Distinct().ToList() is { Count: > 0 } all
            ? string.Join(" or ", all.Select((b, i) => i == 0 ? b : b.ToLowerInvariant())) : null;

    /// <summary>These always have their tab, so one can see what is still to be designed.</summary>
    public static bool AlwaysShown(string group) => group != Unfinished;

    /// <summary>What to say when there is nothing in a group.</summary>
    public static string EmptyNote(string group, string editorKey)
    {
        const string Home = "a cargo connector and a cargo container joined by cargo conveyors, a power connector, bed, toilet and shower";
        const string Liquid = ", a liquid connector and a liquid container joined the same way";
        string? needs = group switch
        {
            Population => $"a cloning machine joined to the containers and connectors on its yellow and its blue side, 2 beds{Liquid}, plus {Home}",
            "Mining" => $"an ore detector, plus {Home}. People dig there by hand, also for water and oil, and need no power. A manual mining station needs no power connector, but a liquid connector and a liquid container joined by liquid conveyors as well. With a drill it is an automatic mining station, with a pump and liquid containers and connectors instead of the cargo ones an automatic pumping station for water and oil, and every piston lets those dig deeper",
            "Smelting" => $"a smelter, or a high furnace for steel, plus {Home}",
            "Fabricating" => $"a fabricator, an assembler, a refinery, a gearforge for an armory or an O2/H2 generator{Liquid} (one of them, each is a building of its own), plus {Home}",
            "Power" => $"a boiler, a steam generator, a container reactor (5 beds) or a big reactor (10 beds){Liquid}, solar panels for a solar power plant, wind turbines for a wind power plant, or batteries for a battery bank (no other building may have them), plus {Home}. A power pole only needs a power connector",
            Logistics => "a storage manager, joined on its yellow side to a cargo container and a cargo connector and on its blue side to a liquid container and a liquid connector, plus a power connector, bed, toilet and shower, for a storage; or 4 or more cargo connectors, 4 or more liquid ones or both, a power connector, 2 beds, a toilet and a shower for a redirecting station; or tanks for oxygen and for hydrogen joined by liquid conveyors to a liquid connector, plus a power connector, for an O2/H2 storage",
            "Barracks" => $"a locker, a kitchen and a coffee machine, plus {Home}",
            Turrets => $"a turret, a cargo connector and a cargo container joined by cargo conveyors{Liquid}, plus a power connector, bed, toilet and shower: it only shoots with electricity",
            Radars => "a large antenna, a power connector, 4 beds, a toilet and a shower. It finds every enemy around it, also those nobody sees",
            Research => $"a research module, 2 tube racks, 2 laptops and 4 beds, plus {Home}{Liquid}, both joined to the module. It makes research notes, which weapons, armed transports, solar and wind power, radar and the commander's shield take",
            "Garages" => $"a garage module, joined to the containers and connectors on its yellow and its blue side, and a welder, plus {Home}{Liquid}",
            "Hangars" => $"a hangar module, joined to the containers and connectors on its yellow and its blue side, and a welder, plus {Home}{Liquid}",
            "Spaceports" => $"a spaceport module, joined to the containers and connectors on its yellow and its blue side, and a welder, plus {Home}{Liquid}. It makes spacecraft and ion craft",
            "Space docks" => $"a space dock module, joined to the containers and connectors on its yellow and its blue side, a welder and a gravity generator, plus {Home}{Liquid}. It can only be built in space. It makes spacecraft and ion craft",
            _ => null,
        };
        return needs == null ? $"No {group.ToLowerInvariant()} on the hotbar yet. In the editor ({editorKey}) load a design from Saved or Vanilla, or make one, and press \"Add to hotbar\"."
            : $"No {group.ToLowerInvariant()} designed yet. In the editor ({editorKey}) give a building {needs}.";
    }

    public static string Of(Classification category) => category.Complete ? category.Group : Unfinished;
}
