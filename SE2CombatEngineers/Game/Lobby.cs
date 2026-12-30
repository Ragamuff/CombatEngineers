using Keen.Game2.Client.UI.Library;
using Keen.Game2.Client.UI.Library.Dialogs.TwoOptionsDialog;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.VRage.Library.Localization;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Comes between the scenario list and a new world of ours: who plays which side, and how hard it is.</summary>
internal static class Lobby
{
    private static volatile Setup _chosen = Setup.First;
    private static bool _passes; // UI thread

    /// <summary>Any thread. What the world that was started last was started with.</summary>
    public static Setup Chosen => _chosen;

    /// <summary>UI thread: something in the list of worlds is to be started.</summary>
    /// <param name="start">Does the same again, once everything is chosen.</param>
    /// <returns>False: not yet.</returns>
    public static bool Passes(Keen.Game2.Client.UI.Shared.UGC.IUGCItemViewModel item, Action start)
    {
        if (!FactoryWorld.IsEntry(item) || _passes)
        {
            FactoryWorld.OnStart(item);
            return true;
        }
        bool shown = LobbyScreen.Show(_chosen, n => Overlay.Picture is { } read && ShippedDesigns.Picture($"Pictures/{n}.png", n) is { } picture ? read(picture) : null, Tutorial.Read(RtsView.KeyOf), setup =>
        {
            _chosen = setup;
            Log.Write($"Lobby: {(setup.Red ? "red" : "blue")} side, {setup.Now.Name.ToLowerInvariant()}, {setup.Allies} allies, {setup.Enemies} enemies, {(setup.Locals ? "with" : "without")} locals.");
            _passes = true;
            try { start(); }
            finally { _passes = false; }
        });
        if (!shown)
            FactoryWorld.OnStart(item); // no window to show it in: start with what was chosen last
        return !shown;
    }
}

/// <summary>The game is over: a commander died, or the main enemy lost its base. Told once in every world that is loaded.</summary>
internal static class Ending
{
    public static volatile SharedUIComponent? Ui;
    public static volatile IGameApp? App;
    private static Keen.VRage.Core.Game.Systems.Session? _told;

    /// <summary>Any thread.</summary>
    public static void Lost() => Tell("Game over", $"{SideText.Commander(Team.Yours)} is dead, and without a commander the war is lost.");

    /// <summary>Any thread.</summary>
    public static void Won(string why) => Tell("Victory", why);

    private static void Tell(string title, string text)
    {
        if (Sessions.Client is not { } session || ReferenceEquals(Interlocked.Exchange(ref _told, session), session))
            return;
        Log.Write($"{title}: {text}");
        BuildTool.Say($"{title}. {text}", 30);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (Ui is not { } ui || App is not { } app)
                    return;
                var dialog = new TwoOptionsDialogDefinition();
                dialog.Init(new TwoOptionsDialogDefinitionObjectBuilder
                {
                    Title = LocKey.FromString(title), Content = LocKey.FromString(text), ConfirmOption = LocKey.FromString("Main menu"), CancelOption = LocKey.FromString("Keep playing"),
                });
                ui.ShowDialog(new TwoOptionsDialogViewModel(dialog) { ConfirmAction = app.Disconnect });
            }
            catch (Exception ex) { Log.Write($"The end can't be shown: {ex}"); }
        });
    }
}
