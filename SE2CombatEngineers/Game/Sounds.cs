using Keen.VRage.Audio.Components;
using Keen.VRage.Core.Game.GameSystems.Audio;
using Keen.VRage.Core.Game.Systems;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// The game allows 32 of every sound at once, but also counts those that ended long ago, as long as the weapon or block
/// that made them exists. After some 30 rifles or damaged blocks further ones stayed silent, also in the commander's hands.
/// A sound that is started again also began where the listener was the last time. So whatever has ended is given back.
/// </summary>
internal static class Sounds
{
    private const double SecondsBetween = 0.25;
    private const int MostPerStep = 400;
    private static readonly HashSet<(SpatialAudioComponent Of, AudioEvent Event)> Started = new(); // also the lock
    private static Session? _session;
    private static double _next;
    private static long _freed;

    /// <summary>Before a sound that plays once.</summary>
    public static void Starts(SpatialAudioComponent of, AudioEvent sound)
    {
        if (of.TryGetInstance(sound, out var last) && !last.IsPlaying)
            of.DisposeInstance(sound);
        lock (Started) Started.Add((of, sound));
    }

    /// <summary>Before a step of the client's world, when nothing else in it runs.</summary>
    public static void Step(Session client)
    {
        double now = RtsView.Now;
        if (!ReferenceEquals(client, _session))
        {
            _session = client;
            _next = 0;
            lock (Started) Started.Clear();
        }
        if (now < _next)
            return;
        _next = now + SecondsBetween;
        lock (Started)
        {
            var over = Started.Where(s => !s.Of.IsPlaying(s.Event)).Take(MostPerStep).ToArray();
            foreach (var one in over)
            {
                Started.Remove(one);
                one.Of.DisposeInstance(one.Event);
            }
            if (over.Length > 0 && _freed == 0)
                Log.Write("Finished sounds are given back.");
            _freed += over.Length;
        }
    }
}
