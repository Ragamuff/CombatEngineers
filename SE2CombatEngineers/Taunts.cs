namespace SE2CombatEngineers;

/// <summary>What the commanders of the computer sides write to the player when they attack. Pure logic.</summary>
public static class Taunts
{
    /// <summary>The first ones come in this order, once each; after the last one those from the third on again.</summary>
    private static readonly string[] Locals =
    {
        "We know where they are now, we are coming for you",
        "My guys haven't come back with loot? I'm sending more!",
        "What falls on our land is ours. We are coming to get the rest of that ship!",
        "You are still here? This was a quiet valley before you fell on it.",
        "My grandson wants a cloning machine for his birthday. Yours looks nice.",
        "Who is going to pay for all the pistols we lost? You are!",
        "I told everybody that you have coffee. Now nobody can hold them back.",
        "We voted on it. It was close, but we are coming again.",
    };

    private static readonly string[] Enemy =
    {
        "Finally got enough steel plates, so I'm coming for you!",
        "You should have braked!",
        "My insurance does not pay for the ship. So you will!",
        "I looked at the flight plan again. It was your fault!",
        "I hope you have made coffee. My soldiers had a long flight.",
        "No onboard computer can tell me to turn around this time!",
        "I still can't find my favourite song. I blame you for that too.",
        "Do you hear that? That is the sound of somebody who does not brake either.",
    };

    /// <param name="number">How many this side has sent before.</param>
    public static string Of(Team team, int number)
    {
        var all = team == Team.Locals ? Locals : Enemy;
        number = Math.Max(0, number);
        return all[number < all.Length ? number : 2 + (number - 2) % (all.Length - 2)];
    }
}
