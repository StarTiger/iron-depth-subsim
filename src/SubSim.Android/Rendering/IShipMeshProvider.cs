using Stride.Engine;
using SubSim.Core.Ships;

namespace SubSim.Android.Rendering;

/// <summary>
/// Abstraction for creating and updating 3D WWII surface ship entities so procedural PBR meshes
/// can be swapped later for authored GLTF/FBX models without changing simulation or scene code.
/// </summary>
public interface IShipMeshProvider
{
    /// <summary>
    /// Instantiates a 3D ship entity for <paramref name="shipClass"/> with its Bepu physics collider
    /// and damage/VFX anchors, and attaches it to <paramref name="rootScene"/>.
    /// </summary>
    Entity CreateShipEntity(Game game, ShipClass shipClass, Scene rootScene);

    /// <summary>
    /// Synchronizes world transform, progressive hull <see cref="ShipEntity.ListingDeg"/>,
    /// <see cref="ShipEntity.SinkingProgress"/>, and burning fire glow from simulation state.
    /// Implementations must perform zero heap allocations.
    /// </summary>
    void UpdateShipVisual(Entity shipVisualEntity, ShipEntity simShip, float elapsedSeconds);

    /// <summary>
    /// Releases tracking references for a despawned or sunk ship entity so its internal visual slot
    /// can be reclaimed cleanly in multi-encounter sessions.
    /// </summary>
    void ReleaseShipEntity(Entity shipVisualEntity);
}
