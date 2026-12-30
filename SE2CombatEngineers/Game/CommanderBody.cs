using System.Reflection;
using Keen.Game2.Client.GameSystems.CameraSystems.Modes;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.VRage.DCS.Components;

namespace SE2CombatEngineers.Game;

/// <summary>
/// In first person the game draws a special body on top of everything. Seen from the command view that
/// shows through walls, so the normal body is switched on for as long as the view is open.
/// </summary>
internal static class CommanderBody
{
    public static FieldInfo? FirstPerson, Controlled;

    private static FirstPersonModeRenderCharacterAdapterComponent? _body;
    private static CameraViewMode _before;

    /// <summary>Client scene, every frame while the view is on.</summary>
    public static void ShowNormal(Entity character)
    {
        var body = character.TryGet<FirstPersonModeRenderCharacterAdapterComponent>();
        if (!ReferenceEquals(body, _body))
            Restore();
        if (body == null)
            return;
        bool first = (bool)FirstPerson!.GetValue(body)!, controlled = (bool)Controlled!.GetValue(body)!;
        if (_body != null && !first && !controlled)
            return; // still as we set it
        _body = body;
        _before = first ? CameraViewMode.FirstPerson : controlled ? CameraViewMode.ThirdPerson : CameraViewMode.Unknown;
        if (_before != CameraViewMode.Unknown)
            body.CameraViewModeChanged(CameraViewMode.Unknown);
    }

    public static void Restore()
    {
        var body = _body;
        _body = null;
        if (body != null && _before != CameraViewMode.Unknown && body.Entity.Scene is { } scene && scene.IsEntityAlive(body.Entity.DEntity))
            body.CameraViewModeChanged(_before);
    }
}