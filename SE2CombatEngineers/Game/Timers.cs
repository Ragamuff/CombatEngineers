using System.Diagnostics;
using Keen.VRage.DCS.Scenes;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Measures how long a step of the server's world takes and how much of the time is ours. Army writes it to the log while there are people.</summary>
internal static class Timers
{
    public static readonly Timing All = new();
    private static long _start; // server thread
    private static double _rest; // and this: ms of the small parts in one step together

    private static bool OfServer(Scene scene) => Sessions.Server is { } server && ReferenceEquals(scene, server.Scene);

    public static void Before(Scene scene)
    {
        if (OfServer(scene))
            _start = Stopwatch.GetTimestamp();
    }

    /// <summary>Runs before all our other work after a step, so this is the game's own part.</summary>
    public static void After(Scene scene)
    {
        if (_start == 0 || !OfServer(scene))
            return;
        All.Add("game step", Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
        All.Add("rest of ours", _rest); // of the step before
        _rest = 0;
    }

    /// <summary>Does our work after a step, and measures it on the server's side.</summary>
    public static void Run(string part, Scene scene, Action<Scene> work)
    {
        long start = Stopwatch.GetTimestamp();
        work(scene);
        if (OfServer(scene))
            All.Add(part, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>The same for one of the many small parts, which are counted together.</summary>
    public static void RunSmall(Scene scene, Action<Scene> work)
    {
        long start = Stopwatch.GetTimestamp();
        work(scene);
        if (OfServer(scene))
            _rest += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public static void Since(string part, long start) => All.Add(part, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
}
