using Avalonia.Threading;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Shared.SystemNotification;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Messages of the game at the top right.</summary>
internal static class Messages
{
    private const double Seconds = 14;

    /// <summary>Client scene. Players can switch these messages off in the game's options, and the game's menu hides them: then it is a line above the bar.</summary>
    public static void Show(string title, string text)
    {
        Log.Write($"Message: {title}: {text}");
        var ui = Sessions.Client?.TryGet<InGameUI>();
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (ui?.DisplayNotification(new NotificationViewModel(title, text, TimeSpan.FromSeconds(Seconds))) == null)
                    BuildTool.Say($"{title}: {text}", Seconds);
            }
            catch (Exception ex)
            {
                Log.Write($"Message not shown: {ex.Message}");
                BuildTool.Say($"{title}: {text}", Seconds);
            }
        });
    }
}
