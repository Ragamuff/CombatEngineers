using Keen.VRage.Library.Mathematics;
using SE2CombatEngineers;

/// <summary>Feeding and growing of population centres, and cables.</summary>
internal static class PopulationTests
{
    public static void Run(RuleSettings rules, Action<string, bool> True)
    {
        double[] none = new double[6], all = { 1, 1, 1, 1, 1, 1 }, power = { 0, 0, 0, 1, 0, 0 }, outpost = { 1, 1, 1, 1, 0, 0 };
        True("centre: six resources, power fourth", PopulationRules.Resources.Count == 6 && PopulationRules.Resources[PopulationRules.Electricity] == "electricity" && PopulationRules.Resources[0] == "water" && PopulationRules.Resources[4] == "steel plates");
        True("centre: prosperity counts the needs only", PopulationRules.Prosperity(0, outpost) == 1 && PopulationRules.Prosperity(0, power) == 0.25 && PopulationRules.Prosperity(2, none) == 0 && Math.Abs(PopulationRules.Prosperity(1, outpost) - 4 / 6.0) < 1e-9 && PopulationRules.Prosperity(1, all) == 1);
        for (int stage = 0; stage < PopulationRules.Last; stage++)
        {
            double alone = PopulationRules.PerMinute(stage, none, rules), fed = PopulationRules.PerMinute(stage, all, rules);
            True($"centre {stage}: grows alone, faster when fed", Math.Abs(1 / alone - rules.CentreMinutesAlone[stage]) < 1e-6 && fed * rules.CentreMinutesFed[stage] >= 0.999 && fed > alone);
            True($"centre {stage}: every single resource helps", Enumerable.Range(0, 6).Where(r => PopulationRules.Needed(stage, r)).All(r => PopulationRules.PerMinute(stage, Enumerable.Range(0, 6).Select(i => i == r ? 1.0 : 0).ToArray(), rules) > alone * 1.2));
        }
        True("centre: an outpost needs 500 kW and more later", rules.CentreRates[PopulationRules.Electricity] == 500);
        int at = 0, minutes = 0;
        double grown = 0;
        while (at < PopulationRules.Last && minutes++ < 100_000)
            (at, grown) = PopulationRules.Grow(at, grown, none, 1, rules);
        True("centre: ends as a mega-city, about as late as the rules say", at == 4 && grown == 1 && Math.Abs(minutes - rules.CentreMinutesAlone.Sum()) <= 4 && PopulationRules.Grow(4, 1, all, 10, rules) == (4, 1));
        True("centre: starts again after growing", PopulationRules.Grow(0, 0.999, all, 1, rules) == (1, 0));

        True("limit: the first outpost", PopulationRules.Locked(0, Array.Empty<int>()) == null);
        True("limit: only outposts", PopulationRules.Locked(1, Array.Empty<int>()) != null && PopulationRules.Locked(4, new[] { 4 }) != null);
        True("limit: the next one after a city", PopulationRules.Locked(0, new[] { 2 }) != null && PopulationRules.Locked(0, new[] { 3 }) == null && PopulationRules.Locked(0, new[] { 4, 0 }) != null && PopulationRules.Locked(0, new[] { 4, 3 }) == null);

        True("panel: lines", PopulationRules.Lines(0, 0.5, 2.7, all, rules, 1).ToArray() is [ "Prosperity 100 %", "Population 2 (+1.5 per minute)", var d ] && d.StartsWith("Development 50 %, village in about") && PopulationRules.Lines(4, 1, 0, none, rules, 1).Last() == "Development complete");
        var off = PopulationRules.Supply(0, all, rules, off: 1 << 1 | 1 << 0, switches: true).ToArray();
        True("switches: what is off says so, all have one", off.All(l => l.Switch != null) && off.Where(l => l.Off).All(l => l.Role.StartsWith("switched off") && l.Switch is 0 or 1) && off.Any(l => l.Off) && !off.Where(l => l.Switch > 1).Any(l => l.Off)
            && PopulationRules.Supply(0, all, rules).All(l => l.Switch == null && !l.Off));
        True("people: one a minute alone, 1.54 when fed", PopulationRules.PeoplePerMinute(0, none, rules) == 1 && PopulationRules.PeoplePerMinute(0, outpost, rules) is > 1.53 and < 1.55);
        True("people: too few", PopulationRules.TooFew(2, 2) == null && PopulationRules.TooFew(2, 1.9) != null);
        True("story: only of an outpost", PopulationRules.Story(0, 2) == "2 space engineers live here and for rest you have to ask your parents." && PopulationRules.Story(1, 4) == null);
        True("panel: never 100 % too early", PopulationRules.Lines(0, 0.9999, 0, none, rules, 1).Last().StartsWith("Development 99 %"));
        var supply = PopulationRules.Supply(0, new[] { 1, 0.5, 0, 0, 1, 0 }, rules).Select(r => r.State).ToArray();
        True("panel: supplies", supply.SequenceEqual(new[] { LineState.Counts, LineState.Info, LineState.Missing, LineState.Missing }));

        Vector3D a = new(1e6, 100, 0), b = new(1e6 + 80, 100, 0), c = new(1e6, 100, 50);
        True("cables: how many end at a building", Cable.At(new[] { new Cable(a, b), new Cable(c, a) }, new[] { a }) == 2 && Cable.At(new[] { new Cable(a, b), new Cable(c, a) }, new[] { b, c }) == 2 && Cable.At(new[] { new Cable(a, b) }, new[] { c }) == 0);
        var (one, joined) = Cable.Switch(Array.Empty<Cable>(), a, b);
        var (two, _) = Cable.Switch(one, a, c);
        var (left, again) = Cable.Switch(two, b, a);
        True("cable: connects, and takes away from either side", joined && one.Length == 1 && two.Length == 2 && !again && left.Length == 1 && left[0].Joins(c, a));
        True("power for centres: what the others leave", PopulationRules.Share(100, 40, 120, 1) == 0.5 && PopulationRules.Share(1000, 40, 120, 1) == 1 && PopulationRules.Share(30, 40, 120, 1) == 0 && PopulationRules.Share(100, 0, 0, 1) == 0);
        True("power for centres: less when the net gives less", PopulationRules.Share(1000, 0, 100, 0.5) == 0.5 && PopulationRules.Cut(1, false) < 1 && PopulationRules.Cut(0.5, true) > 0.5 && PopulationRules.Cut(1, true) == 1 && PopulationRules.Cut(0.05, false) == 0.05);
        double cut = 0.05;
        for (int i = 0; i < 60; i++) cut = PopulationRules.Cut(cut, true);
        True("power for centres: it recovers", cut == 1);
        var hang = new Cable(a, b).Hang(new Vector3(0, 1, 0), 16);
        True("cable: hangs between its ends", hang.Length == 17 && (hang[0] - a).Length() < 1e-6 && (hang[16] - b).Length() < 1e-6 && hang.All(p => p.Y <= 100 + 1e-6) && hang[8].Y < 99.5 && hang[8].Y > 97 && Math.Abs(hang[4].Y - hang[12].Y) < 1e-6);
    }
}
