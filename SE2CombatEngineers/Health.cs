namespace SE2CombatEngineers;

/// <summary>What the health bar shows: how full it is and the words next to it.</summary>
public sealed record Health(float Fraction, string Text)
{
    /// <summary>Health of a grid, measured against the most it ever had. Null if it has no blocks that can be damaged.</summary>
    /// <param name="max">Strength it had when it was whole, also of the blocks that are gone.</param>
    public static Health? OfGrid(float left, float max, int damagedBlocks, int missingBlocks = 0)
    {
        if (max <= 0)
            return null;
        float fraction = Math.Clamp(left / max, 0f, 1f);
        // Never "100%" with damage, or "0%" while it still stands.
        int percent = damagedBlocks + missingBlocks == 0 ? 100 : Math.Clamp((int)MathF.Round(fraction * 100), 1, 99);
        string damage = damagedBlocks == 0 ? "" : damagedBlocks == 1 ? ", 1 damaged block" : $", {damagedBlocks} damaged blocks";
        string missing = missingBlocks == 0 ? "" : $", {missingBlocks} missing";
        return new Health(fraction, $"{percent}%{damage}{missing}");
    }

    /// <param name="tougher">So many times as much as their body has by itself: every hit counts for less.</param>
    public static Health? OfCommander(float now, float max, float tougher = 1) => max * tougher is var most && now * tougher is var left ? Shown(left, most) : null;

    private static Health? Shown(float now, float max) =>
        max <= 0 ? null : new Health(Math.Clamp(now / max, 0f, 1f), $"{MathF.Ceiling(Math.Max(now, 0)):0} / {max:0}");
}