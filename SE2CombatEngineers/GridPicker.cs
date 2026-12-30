namespace SE2CombatEngineers;

/// <summary>A grid whose box the mouse ray goes through: where it enters the box and how big the box is.</summary>
public readonly record struct PickCandidate(double EntryDistance, double Volume);

/// <summary>
/// Decides which grid a click means. A big base's box contains everything parked on it, so "nearest box"
/// would always be the base. Instead: the smallest box in front of the thing actually hit.
/// </summary>
public static class GridPicker
{
    /// <param name="hitDistance">Where the ray hits something solid, or infinity.</param>
    /// <param name="hit">Index of the grid that was hit, or -1 (ground, nothing, physics not loaded).</param>
    /// <returns>Index of the chosen grid, or -1.</returns>
    public static int Choose(IReadOnlyList<PickCandidate> candidates, double hitDistance, int hit)
    {
        int best = hit;
        for (int i = 0; i < candidates.Count; i++)
            if (candidates[i].EntryDistance <= hitDistance && (best < 0 || candidates[i].Volume < candidates[best].Volume))
                best = i;
        return best;
    }
}