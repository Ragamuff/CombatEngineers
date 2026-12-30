namespace SE2CombatEngineers;

/// <summary>Short reminders stay for a few seconds and then fade away.</summary>
public static class HintFade
{
    public const double Stay = 5, Fade = 1; // seconds

    /// <summary>1 = fully visible, 0 = gone. In steps of 0.1, so the panel isn't rebuilt every frame.</summary>
    public static double Opacity(double shownFor) =>
        Math.Round(Math.Clamp(1 - (shownFor - Stay) / Fade, 0, 1), 1);
}