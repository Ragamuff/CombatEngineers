using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>
/// A design drawn in the world without being there: as a hologram, or solid for the editor. Set it from
/// the world step; Apply does the spawning and moving after the client scene's tick.
/// </summary>
internal sealed class Ghost
{
    /// <summary>True while a solid one is being set up: the hologram effect is left out then (see Hooks).</summary>
    [ThreadStatic] public static bool Solid;

    private readonly bool _solid, _loadGround;
    private readonly object _gate = new();
    private (EntityBundle Bundle, WorldTransform At)? _wanted; // under _gate

    // After the client tick only.
    private PreviewHostComponent? _host;
    private EntityBundle? _shown;
    private Session? _session;

    /// <param name="loadGround">Also far from the player the ground gets its physics, to measure it and to stand on it.</param>
    public Ghost(bool solid, bool loadGround) => (_solid, _loadGround) = (solid, loadGround);

    /// <summary>Any thread. The bundle must not be changed afterwards; hand over a new one instead.</summary>
    public void Show(EntityBundle bundle, WorldTransform at)
    {
        lock (_gate) _wanted = (bundle, at);
    }

    public void Hide()
    {
        lock (_gate) _wanted = null;
    }

    public void Apply(Session client)
    {
        if (!ReferenceEquals(client, _session))
        {
            _host = null; // went with its world
            _shown = null;
            _session = client;
        }
        (EntityBundle Bundle, WorldTransform At)? wanted;
        lock (_gate) wanted = _wanted;
        if (wanted is not { } show)
        {
            Remove(client);
            return;
        }
        if (_host == null)
        {
            var tool = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<BlockPlacerEntityComponentDefinition>().First();
            var prefab = tool.PreviewerPrefab.Get();
            prefab.OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform = show.At;
            _host = client.Get<IEntitySpawner>().SpawnEntity(prefab).Get<PreviewHostComponent>();
            _host.ForcePhysicsMaterializationAround = _loadGround;
        }
        if (!ReferenceEquals(_shown, show.Bundle))
        {
            Solid = _solid;
            try { _host.Entity.Get<ProjectionSourceComponent>().ProjectionData = show.Bundle.CloneBundle(); }
            finally { Solid = false; }
            _shown = show.Bundle;
        }
        _host.Entity.Data.SetWorldTransform(show.At);
    }

    public void Remove(Session client)
    {
        if (_host != null)
            client.Get<IEntitySpawner>().DeleteEntity(_host.Entity);
        _host = null;
        _shown = null;
    }
}