using Stride.BepuPhysics;
using Stride.BepuPhysics.Definitions.Colliders;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;
using SubSim.Core.Ships;

namespace SubSim.Android.Rendering;

/// <summary>
/// Procedural PBR implementation of <see cref="IShipMeshProvider"/> generating 5 recognizable WWII
/// naval silhouettes (<see cref="ShipClass.MerchantFreighter"/>, <see cref="ShipClass.OilTanker"/>,
/// <see cref="ShipClass.TroopTransport"/>, <see cref="ShipClass.Corvette"/>, <see cref="ShipClass.NavalDestroyer"/>)
/// with Bepu <see cref="StaticComponent"/> colliders and strictly zero-allocation per-frame visual updates.
/// </summary>
public sealed class ProceduralShipMeshProvider : IShipMeshProvider
{
    private const int MaxTrackedShips = 64;
    private const float DegToRad = MathF.PI / 180f;

    private struct ShipVisualSlot
    {
        public Entity? RootEntity;
        public TransformComponent? RootTransform;
        public TransformComponent? HullPivot;
        public TransformComponent? FireAnchor;
        public TransformComponent? SmokeAnchor;
        public TransformComponent? PlumeAnchor;
        public LightComponent? FireLight;
        public StaticComponent? StaticCollider;
        public float MaxSinkDropMeters;
        public float BaseFireIntensity;
    }

    private readonly ShipVisualSlot[] _slots = new ShipVisualSlot[MaxTrackedShips];
    private int _slotHighWater;
    private int _nextEntitySerial;

    // Shared procedural unit models cached per GraphicsDevice to avoid duplicate GPU allocations.
    private GraphicsDevice? _cachedDevice;
    private Model? _hullGrayBox;
    private Model? _hullMerchantBox;
    private Model? _hullRustBox;
    private Model? _deckBox;
    private Model? _superstructureBox;
    private Model? _funnelCyl;
    private Model? _pipeCyl;
    private Model? _mastCyl;
    private Model? _turretBox;
    private Model? _lifeboatBox;

    public Entity CreateShipEntity(Game game, ShipClass shipClass, Scene rootScene)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(rootScene);

        EnsureSharedModels(game.Services, game.GraphicsDevice);

        var root = new Entity($"Ship_{shipClass}_{_nextEntitySerial++}");
        var hullPivot = new Entity("HullPivot");
        root.AddChild(hullPivot);

        Vector3 colliderSize;
        float maxSinkDropMeters;
        Vector3 firePos;
        Vector3 smokePos;
        Vector3 plumePos;
        float fireIntensity;

        switch (shipClass)
        {
            case ShipClass.MerchantFreighter:
                BuildMerchantFreighter(hullPivot);
                colliderSize = new Vector3(16f, 12f, 110f);
                maxSinkDropMeters = 18f;
                firePos = new Vector3(0f, 6.8f, -10f);
                smokePos = new Vector3(0f, 15.5f, 4f);
                plumePos = new Vector3(0f, 0.5f, -18f);
                fireIntensity = 18f;
                break;

            case ShipClass.OilTanker:
                BuildOilTanker(hullPivot);
                colliderSize = new Vector3(19f, 11f, 136f);
                maxSinkDropMeters = 20f;
                firePos = new Vector3(0f, 6.0f, -6f);
                smokePos = new Vector3(0f, 14.5f, 46f);
                plumePos = new Vector3(0f, 0.5f, 0f);
                fireIntensity = 30f; // Volatile oil tanker burns intensely
                break;

            case ShipClass.TroopTransport:
                BuildTroopTransport(hullPivot);
                colliderSize = new Vector3(21f, 18f, 154f);
                maxSinkDropMeters = 24f;
                firePos = new Vector3(0f, 11.5f, -12f);
                smokePos = new Vector3(0f, 22.0f, -4f);
                plumePos = new Vector3(0f, 0.5f, -24f);
                fireIntensity = 22f;
                break;

            case ShipClass.Corvette:
                BuildCorvette(hullPivot);
                colliderSize = new Vector3(10f, 9f, 62f);
                maxSinkDropMeters = 13f;
                firePos = new Vector3(0f, 5.2f, -4f);
                smokePos = new Vector3(0f, 11.5f, 4f);
                plumePos = new Vector3(0f, 0.5f, 22f);
                fireIntensity = 14f;
                break;

            case ShipClass.NavalDestroyer:
            default:
                BuildNavalDestroyer(hullPivot);
                colliderSize = new Vector3(11.5f, 11f, 112f);
                maxSinkDropMeters = 16f;
                firePos = new Vector3(0f, 6.2f, -14f);
                smokePos = new Vector3(0f, 15.0f, -8f);
                plumePos = new Vector3(0f, 0.5f, 36f);
                fireIntensity = 18f;
                break;
        }

        // Attach Bepu StaticComponent collider (no legacy Bullet Stride.Physics).
        var compoundCollider = new CompoundCollider();
        compoundCollider.Colliders.Add(new BoxCollider { Size = colliderSize });
        var staticCollider = new StaticComponent
        {
            Collider = compoundCollider,
        };
        root.Add(staticCollider);

        // Fire, smoke, and water-plume anchors attached to HullPivot so they list and sink with the hull.
        TransformComponent fireAnchor = CreateAnchor(hullPivot, "FireAnchor", firePos);
        TransformComponent smokeAnchor = CreateAnchor(hullPivot, "SmokeAnchor", smokePos);
        TransformComponent plumeAnchor = CreateAnchor(hullPivot, "PlumeAnchor", plumePos);

        // Embedded burning fire glow point light (intensity 0 until ship catches fire).
        var fireLightEntity = new Entity("FireGlowLight");
        fireLightEntity.Transform.Position = firePos + new Vector3(0f, 3.0f, 0f);
        var fireLight = new LightComponent
        {
            Type = new LightPoint
            {
                Radius = 42f,
                Color = new ColorRgbProvider(new Color3(1.0f, 0.36f, 0.07f)),
            },
            Intensity = 0f,
        };
        fireLightEntity.Add(fireLight);
        hullPivot.AddChild(fireLightEntity);

        root.Scene = rootScene;

        RegisterSlot(
            root,
            hullPivot.Transform,
            fireAnchor,
            smokeAnchor,
            plumeAnchor,
            fireLight,
            staticCollider,
            maxSinkDropMeters,
            fireIntensity);

        return root;
    }

    /// <summary>
    /// Applies ship world position, compass heading, progressive hull listing, sinking drop/pitch,
    /// and burning fire glow. Strictly zero heap allocations and zero <c>Entity.Get&lt;T&gt;()</c> calls.
    /// </summary>
    public void UpdateShipVisual(Entity shipVisualEntity, ShipEntity simShip, float elapsedSeconds)
    {
        int slotIndex = FindSlotIndex(shipVisualEntity);
        if (slotIndex < 0)
        {
            return;
        }

        ref ShipVisualSlot slot = ref _slots[slotIndex];
        float safeTime = float.IsFinite(elapsedSeconds) ? elapsedSeconds : 0f;
        float sinkProgress = Math.Clamp(simShip.SinkingProgress, 0f, 1f);
        float listRad = Math.Clamp(simShip.ListingDeg, -75f, 75f) * DegToRad;
        float headingYawRad = -simShip.HeadingDeg * DegToRad;

        // Sinking vessels settle deeper with an accelerating bow/stern trim pitch.
        float sinkDrop = sinkProgress * sinkProgress * slot.MaxSinkDropMeters;
        float sinkPitchRad = sinkProgress * 22f * DegToRad;

        Vector3 worldPos = new(simShip.Position.X, -sinkDrop, -simShip.Position.Y);
        Quaternion headingRot = Quaternion.RotationY(headingYawRad);

        if (slot.RootTransform is not null)
        {
            slot.RootTransform.Position = worldPos;
            slot.RootTransform.Rotation = headingRot;
        }

        if (slot.StaticCollider is not null)
        {
            slot.StaticCollider.Position = worldPos;
            slot.StaticCollider.Orientation = headingRot;
        }

        if (slot.HullPivot is not null)
        {
            slot.HullPivot.Rotation = Quaternion.RotationYawPitchRoll(0f, sinkPitchRad, listRad);
        }

        if (slot.FireLight is not null)
        {
            if (simShip.IsBurning && !simShip.IsSunk)
            {
                float submergeFade = 1f - Math.Clamp((sinkProgress - 0.55f) / 0.45f, 0f, 1f);
                float flicker = 0.72f + 0.28f * MathF.Sin(safeTime * 11.4f + simShip.Id * 1.7f) * MathF.Cos(safeTime * 17.9f);
                slot.FireLight.Intensity = slot.BaseFireIntensity * flicker * submergeFade;
            }
            else
            {
                slot.FireLight.Intensity = 0f;
            }
        }
    }

    /// <summary>
    /// Retrieves cached VFX anchor transforms for a tracked ship entity with zero allocations.
    /// </summary>
    public bool TryGetAnchors(
        Entity shipVisualEntity,
        out TransformComponent? fireAnchor,
        out TransformComponent? smokeAnchor,
        out TransformComponent? plumeAnchor)
    {
        int idx = FindSlotIndex(shipVisualEntity);
        if (idx < 0)
        {
            fireAnchor = null;
            smokeAnchor = null;
            plumeAnchor = null;
            return false;
        }

        ref ShipVisualSlot slot = ref _slots[idx];
        fireAnchor = slot.FireAnchor;
        smokeAnchor = slot.SmokeAnchor;
        plumeAnchor = slot.PlumeAnchor;
        return true;
    }

    private void BuildMerchantFreighter(Entity hullPivot)
    {
        // Broad cargo hull, rust waterline, forecastle, poop deck, central bridge, funnel, holds & 4 cargo cranes.
        AddPart(hullPivot, "HullLower", _hullRustBox!, new Vector3(0f, 0.2f, 0f), Quaternion.Identity, new Vector3(15.6f, 3.6f, 106f));
        AddPart(hullPivot, "HullMain", _hullMerchantBox!, new Vector3(0f, 3.6f, 0f), Quaternion.Identity, new Vector3(16.0f, 4.2f, 108f));
        AddPart(hullPivot, "BowStem", _hullMerchantBox!, new Vector3(0f, 4.6f, -52f), Quaternion.RotationX(-0.18f), new Vector3(10.5f, 5.2f, 12f));
        AddPart(hullPivot, "Forecastle", _deckBox!, new Vector3(0f, 6.2f, -43f), Quaternion.Identity, new Vector3(14.0f, 2.2f, 18f));
        AddPart(hullPivot, "PoopDeck", _deckBox!, new Vector3(0f, 6.0f, 44f), Quaternion.Identity, new Vector3(14.2f, 2.0f, 16f));

        // Central bridge house + single funnel.
        AddPart(hullPivot, "BridgeLower", _superstructureBox!, new Vector3(0f, 8.2f, 2f), Quaternion.Identity, new Vector3(13.0f, 4.6f, 18f));
        AddPart(hullPivot, "BridgeWheelhouse", _superstructureBox!, new Vector3(0f, 11.4f, -2f), Quaternion.Identity, new Vector3(11.0f, 2.6f, 8.5f));
        AddPart(hullPivot, "Funnel", _funnelCyl!, new Vector3(0f, 13.8f, 5.5f), Quaternion.Identity, new Vector3(3.4f, 6.8f, 4.2f));

        // 4 Cargo hold hatches (2 fore, 2 aft).
        float[] holdZ = [-30f, -15f, 20f, 33f];
        for (int i = 0; i < holdZ.Length; i++)
        {
            AddPart(hullPivot, $"CargoHold_{i}", _deckBox!, new Vector3(0f, 6.1f, holdZ[i]), Quaternion.Identity, new Vector3(9.4f, 1.4f, 9.2f));
        }

        // 4 Kingpost cargo cranes with angled derrick booms.
        float[] craneZ = [-22.5f, -22.5f, 26.5f, 26.5f];
        float[] craneX = [-4.5f, 4.5f, -4.5f, 4.5f];
        for (int i = 0; i < 4; i++)
        {
            AddPart(hullPivot, $"CargoKingpost_{i}", _mastCyl!, new Vector3(craneX[i], 12.0f, craneZ[i]), Quaternion.Identity, new Vector3(0.65f, 12.5f, 0.65f));
            float boomPitch = i < 2 ? 0.55f : -0.55f;
            float boomZ = craneZ[i] + (i < 2 ? -3.5f : 3.5f);
            AddPart(hullPivot, $"CargoBoom_{i}", _pipeCyl!, new Vector3(craneX[i], 13.5f, boomZ), Quaternion.RotationX(boomPitch), new Vector3(0.32f, 11.5f, 0.32f));
        }
    }

    private void BuildOilTanker(Entity hullPivot)
    {
        // Long low-freeboard tanker hull, aft machinery block, forward bridge island, catwalk & twin deck pipelines.
        AddPart(hullPivot, "HullLower", _hullRustBox!, new Vector3(0f, 0.0f, 0f), Quaternion.Identity, new Vector3(18.4f, 3.6f, 132f));
        AddPart(hullPivot, "HullMain", _hullMerchantBox!, new Vector3(0f, 3.0f, 0f), Quaternion.Identity, new Vector3(19.0f, 3.2f, 134f));
        AddPart(hullPivot, "BowForecastle", _hullMerchantBox!, new Vector3(0f, 5.2f, -58f), Quaternion.Identity, new Vector3(15.0f, 2.6f, 18f));

        // Forward bridge island (classic WWII tanker split silhouette).
        AddPart(hullPivot, "ForwardBridge", _superstructureBox!, new Vector3(0f, 8.2f, -24f), Quaternion.Identity, new Vector3(13.5f, 6.2f, 11f));
        AddPart(hullPivot, "ForwardMast", _mastCyl!, new Vector3(0f, 15.0f, -26f), Quaternion.Identity, new Vector3(0.55f, 10f, 0.55f));

        // Aft engine superstructure + aft funnel.
        AddPart(hullPivot, "AftSuperstructure", _superstructureBox!, new Vector3(0f, 7.8f, 48f), Quaternion.Identity, new Vector3(15.5f, 5.8f, 24f));
        AddPart(hullPivot, "AftFunnel", _funnelCyl!, new Vector3(0f, 13.2f, 50f), Quaternion.Identity, new Vector3(3.6f, 6.5f, 4.4f));

        // Long elevated central catwalk and twin longitudinal oil pipelines along the tank deck.
        AddPart(hullPivot, "CentralCatwalk", _deckBox!, new Vector3(0f, 5.6f, 8f), Quaternion.Identity, new Vector3(2.2f, 0.35f, 92f));
        AddPart(hullPivot, "DeckPipelinePort", _pipeCyl!, new Vector3(-3.8f, 5.1f, 8f), Quaternion.RotationX(MathUtil.PiOverTwo), new Vector3(0.85f, 88f, 0.85f));
        AddPart(hullPivot, "DeckPipelineStbd", _pipeCyl!, new Vector3(3.8f, 5.1f, 8f), Quaternion.RotationX(MathUtil.PiOverTwo), new Vector3(0.85f, 88f, 0.85f));
        AddPart(hullPivot, "DeckManifold", _turretBox!, new Vector3(0f, 5.3f, 8f), Quaternion.Identity, new Vector3(11.5f, 1.4f, 4.2f));
    }

    private void BuildTroopTransport(Entity hullPivot)
    {
        // Large converted liner hull, tall multi-tier superstructure, twin raked funnels & rows of lifeboats.
        AddPart(hullPivot, "HullLower", _hullRustBox!, new Vector3(0f, 0.4f, 0f), Quaternion.Identity, new Vector3(20.4f, 4.0f, 150f));
        AddPart(hullPivot, "HullMain", _hullGrayBox!, new Vector3(0f, 4.8f, 0f), Quaternion.Identity, new Vector3(21.0f, 5.6f, 152f));
        AddPart(hullPivot, "BowClipper", _hullGrayBox!, new Vector3(0f, 5.8f, -73f), Quaternion.RotationX(-0.22f), new Vector3(13.0f, 6.4f, 14f));

        // Tall 3-tier passenger-liner superstructure.
        AddPart(hullPivot, "SuperTier1", _superstructureBox!, new Vector3(0f, 9.4f, 0f), Quaternion.Identity, new Vector3(18.2f, 3.8f, 86f));
        AddPart(hullPivot, "SuperTier2", _superstructureBox!, new Vector3(0f, 12.8f, -2f), Quaternion.Identity, new Vector3(16.0f, 3.4f, 68f));
        AddPart(hullPivot, "BridgeDeck", _superstructureBox!, new Vector3(0f, 15.8f, -26f), Quaternion.Identity, new Vector3(14.5f, 2.8f, 14f));

        // Twin raked liner funnels.
        AddPart(hullPivot, "FunnelFore", _funnelCyl!, new Vector3(0f, 18.2f, -10f), Quaternion.RotationX(0.12f), new Vector3(4.2f, 8.2f, 5.4f));
        AddPart(hullPivot, "FunnelAft", _funnelCyl!, new Vector3(0f, 18.2f, 14f), Quaternion.RotationX(0.12f), new Vector3(4.2f, 8.2f, 5.4f));

        // Fore and aft radio masts.
        AddPart(hullPivot, "ForeMast", _mastCyl!, new Vector3(0f, 18.5f, -52f), Quaternion.Identity, new Vector3(0.6f, 22f, 0.6f));
        AddPart(hullPivot, "AftMast", _mastCyl!, new Vector3(0f, 17.5f, 52f), Quaternion.Identity, new Vector3(0.6f, 20f, 0.6f));

        // Rows of port and starboard lifeboats along the boat deck (6 per side).
        for (int i = 0; i < 6; i++)
        {
            float z = -22f + i * 9.5f;
            AddPart(hullPivot, $"LifeboatPort_{i}", _lifeboatBox!, new Vector3(-9.2f, 14.2f, z), Quaternion.Identity, new Vector3(1.8f, 1.3f, 6.2f));
            AddPart(hullPivot, $"LifeboatStbd_{i}", _lifeboatBox!, new Vector3(9.2f, 14.2f, z), Quaternion.Identity, new Vector3(1.8f, 1.3f, 6.2f));
        }
    }

    private void BuildCorvette(Entity hullPivot)
    {
        // Compact Flower-class escort hull with high flared bow, midships bridge, single funnel & stern depth-charge racks.
        AddPart(hullPivot, "HullLower", _hullRustBox!, new Vector3(0f, 0.0f, 0f), Quaternion.Identity, new Vector3(9.6f, 2.6f, 60f));
        AddPart(hullPivot, "HullMain", _hullGrayBox!, new Vector3(0f, 2.6f, 0f), Quaternion.Identity, new Vector3(10.0f, 3.2f, 61f));
        AddPart(hullPivot, "HighBow", _hullGrayBox!, new Vector3(0f, 4.4f, -20f), Quaternion.Identity, new Vector3(9.2f, 2.2f, 22f));

        // Compact midships bridge + stubby single funnel + radar mast.
        AddPart(hullPivot, "Bridge", _hullGrayBox!, new Vector3(0f, 6.6f, -6f), Quaternion.Identity, new Vector3(7.2f, 3.6f, 11f));
        AddPart(hullPivot, "Funnel", _funnelCyl!, new Vector3(0f, 8.6f, 5f), Quaternion.Identity, new Vector3(2.4f, 5.2f, 2.8f));
        AddPart(hullPivot, "RadarMast", _mastCyl!, new Vector3(0f, 12.2f, -8f), Quaternion.Identity, new Vector3(0.45f, 9.5f, 0.45f));

        // Forward 4-inch naval gun + barrel.
        AddPart(hullPivot, "BowGunShield", _turretBox!, new Vector3(0f, 6.2f, -21f), Quaternion.Identity, new Vector3(2.6f, 1.8f, 2.8f));
        AddPart(hullPivot, "BowGunBarrel", _pipeCyl!, new Vector3(0f, 6.4f, -24.5f), Quaternion.RotationX(MathUtil.PiOverTwo), new Vector3(0.28f, 5.0f, 0.28f));

        // Twin stern depth-charge racks.
        AddPart(hullPivot, "DepthChargeRackPort", _turretBox!, new Vector3(-2.4f, 4.6f, 25.5f), Quaternion.Identity, new Vector3(1.5f, 1.2f, 6.8f));
        AddPart(hullPivot, "DepthChargeRackStbd", _turretBox!, new Vector3(2.4f, 4.6f, 25.5f), Quaternion.Identity, new Vector3(1.5f, 1.2f, 6.8f));
    }

    private void BuildNavalDestroyer(Entity hullPivot)
    {
        // Sleek narrow destroyer hull with raked clipper bow, stepped bridge, twin raked funnels, and fore/aft gun turrets.
        AddPart(hullPivot, "HullLower", _hullRustBox!, new Vector3(0f, 0.0f, 0f), Quaternion.Identity, new Vector3(10.8f, 2.8f, 108f));
        AddPart(hullPivot, "HullMain", _hullGrayBox!, new Vector3(0f, 2.8f, 2f), Quaternion.Identity, new Vector3(11.4f, 3.4f, 104f));
        AddPart(hullPivot, "RakedBow", _hullGrayBox!, new Vector3(0f, 4.2f, -51f), Quaternion.RotationX(-0.28f), new Vector3(7.4f, 4.6f, 16f));

        // Stepped destroyer bridge tower + director + tall radar mast.
        AddPart(hullPivot, "BridgeBase", _hullGrayBox!, new Vector3(0f, 6.4f, -20f), Quaternion.Identity, new Vector3(8.6f, 4.2f, 14f));
        AddPart(hullPivot, "BridgeUpper", _hullGrayBox!, new Vector3(0f, 9.6f, -22f), Quaternion.Identity, new Vector3(6.8f, 2.8f, 8.5f));
        AddPart(hullPivot, "RadarMast", _mastCyl!, new Vector3(0f, 15.2f, -18f), Quaternion.Identity, new Vector3(0.55f, 14.5f, 0.55f));
        AddPart(hullPivot, "RadarCrossbar", _pipeCyl!, new Vector3(0f, 19.2f, -18f), Quaternion.RotationZ(MathUtil.PiOverTwo), new Vector3(0.32f, 6.2f, 0.32f));

        // Twin raked funnels.
        AddPart(hullPivot, "FunnelFore", _funnelCyl!, new Vector3(0f, 9.6f, -6f), Quaternion.RotationX(0.14f), new Vector3(2.8f, 7.2f, 4.0f));
        AddPart(hullPivot, "FunnelAft", _funnelCyl!, new Vector3(0f, 9.2f, 14f), Quaternion.RotationX(0.14f), new Vector3(2.6f, 6.6f, 3.8f));

        // Fore superfiring turrets (A & B) and aft turrets (X & Y).
        AddTurret(hullPivot, "TurretA", new Vector3(0f, 5.4f, -38f), pointingForward: true);
        AddTurret(hullPivot, "TurretB", new Vector3(0f, 7.4f, -31f), pointingForward: true);
        AddTurret(hullPivot, "TurretX", new Vector3(0f, 6.6f, 30f), pointingForward: false);
        AddTurret(hullPivot, "TurretY", new Vector3(0f, 5.0f, 39f), pointingForward: false);

        // Midships torpedo tube mount + stern depth-charge rails.
        AddPart(hullPivot, "TorpedoBank", _turretBox!, new Vector3(0f, 5.4f, 4f), Quaternion.Identity, new Vector3(4.6f, 1.6f, 6.4f));
        AddPart(hullPivot, "DepthChargeRailsPort", _turretBox!, new Vector3(-2.6f, 4.9f, 48f), Quaternion.Identity, new Vector3(1.4f, 1.1f, 7.5f));
        AddPart(hullPivot, "DepthChargeRailsStbd", _turretBox!, new Vector3(2.6f, 4.9f, 48f), Quaternion.Identity, new Vector3(1.4f, 1.1f, 7.5f));
    }

    private void AddTurret(Entity hullPivot, string name, Vector3 position, bool pointingForward)
    {
        AddPart(hullPivot, $"{name}_House", _turretBox!, position, Quaternion.Identity, new Vector3(3.6f, 2.1f, 4.2f));
        float barrelDir = pointingForward ? -1f : 1f;
        AddPart(
            hullPivot,
            $"{name}_BarrelL",
            _pipeCyl!,
            new Vector3(position.X - 0.65f, position.Y + 0.25f, position.Z + barrelDir * 3.8f),
            Quaternion.RotationX(MathUtil.PiOverTwo),
            new Vector3(0.26f, 6.4f, 0.26f));
        AddPart(
            hullPivot,
            $"{name}_BarrelR",
            _pipeCyl!,
            new Vector3(position.X + 0.65f, position.Y + 0.25f, position.Z + barrelDir * 3.8f),
            Quaternion.RotationX(MathUtil.PiOverTwo),
            new Vector3(0.26f, 6.4f, 0.26f));
    }

    private void EnsureSharedModels(IServiceRegistry services, GraphicsDevice device)
    {
        if (ReferenceEquals(_cachedDevice, device) && _hullGrayBox is not null)
        {
            return;
        }

        _cachedDevice = device;

        Material navalGray = CreatePbrMaterial(device, new Color4(0.32f, 0.36f, 0.40f, 1f), metalness: 0.55f, glossiness: 0.42f);
        Material merchantHull = CreatePbrMaterial(device, new Color4(0.18f, 0.20f, 0.22f, 1f), metalness: 0.45f, glossiness: 0.35f);
        Material rustRed = CreatePbrMaterial(device, new Color4(0.36f, 0.14f, 0.11f, 1f), metalness: 0.28f, glossiness: 0.30f);
        Material deckSteel = CreatePbrMaterial(device, new Color4(0.26f, 0.25f, 0.22f, 1f), metalness: 0.30f, glossiness: 0.34f);
        Material superCream = CreatePbrMaterial(device, new Color4(0.62f, 0.63f, 0.60f, 1f), metalness: 0.20f, glossiness: 0.45f);
        Material funnelBlack = CreatePbrMaterial(device, new Color4(0.12f, 0.13f, 0.14f, 1f), metalness: 0.62f, glossiness: 0.38f);
        Material pipeSteel = CreatePbrMaterial(device, new Color4(0.42f, 0.43f, 0.44f, 1f), metalness: 0.78f, glossiness: 0.58f);
        Material turretDark = CreatePbrMaterial(device, new Color4(0.24f, 0.27f, 0.30f, 1f), metalness: 0.70f, glossiness: 0.48f);
        Material lifeboatWhite = CreatePbrMaterial(device, new Color4(0.76f, 0.75f, 0.70f, 1f), metalness: 0.10f, glossiness: 0.52f);

        _hullGrayBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, navalGray);
        _hullMerchantBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, merchantHull);
        _hullRustBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, rustRed);
        _deckBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, deckSteel);
        _superstructureBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, superCream);
        _funnelCyl = CreateUnitModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 12 }, funnelBlack);
        _pipeCyl = CreateUnitModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 10 }, pipeSteel);
        _mastCyl = CreateUnitModel(services, new CylinderProceduralModel { Radius = 0.5f, Height = 1.0f, Tessellation = 8 }, navalGray);
        _turretBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, turretDark);
        _lifeboatBox = CreateUnitModel(services, new CubeProceduralModel { Size = Vector3.One }, lifeboatWhite);
    }

    /// <summary>
    /// Releases the tracking slot associated with <paramref name="shipVisualEntity"/> and detaches it
    /// from its scene if still attached. Zero heap allocations.
    /// </summary>
    public void ReleaseShipEntity(Entity shipVisualEntity)
    {
        if (shipVisualEntity is null)
        {
            return;
        }

        int idx = FindSlotIndex(shipVisualEntity);
        if (idx >= 0)
        {
            _slots[idx] = default;
            TrimHighWater();
        }

        if (shipVisualEntity.Scene is not null)
        {
            shipVisualEntity.Scene = null;
        }
    }

    private void RegisterSlot(
        Entity root,
        TransformComponent hullPivot,
        TransformComponent fireAnchor,
        TransformComponent smokeAnchor,
        TransformComponent plumeAnchor,
        LightComponent fireLight,
        StaticComponent staticCollider,
        float maxSinkDropMeters,
        float baseFireIntensity)
    {
        // First pass: reclaim any slot that is empty or whose entity was detached from its Scene.
        int targetIndex = -1;
        for (int i = 0; i < _slotHighWater; i++)
        {
            Entity? existing = _slots[i].RootEntity;
            if (existing is null || existing.Scene is null)
            {
                _slots[i] = default;
                if (targetIndex < 0)
                {
                    targetIndex = i;
                }
            }
        }

        if (targetIndex < 0)
        {
            if (_slotHighWater < MaxTrackedShips)
            {
                targetIndex = _slotHighWater++;
            }
            else
            {
                // All 64 slots are actively attached to a scene; reuse the oldest slot cleanly.
                targetIndex = MaxTrackedShips - 1;
            }
        }

        _slots[targetIndex] = new ShipVisualSlot
        {
            RootEntity = root,
            RootTransform = root.Transform,
            HullPivot = hullPivot,
            FireAnchor = fireAnchor,
            SmokeAnchor = smokeAnchor,
            PlumeAnchor = plumeAnchor,
            FireLight = fireLight,
            StaticCollider = staticCollider,
            MaxSinkDropMeters = maxSinkDropMeters,
            BaseFireIntensity = baseFireIntensity,
        };
    }

    private int FindSlotIndex(Entity entity)
    {
        for (int i = 0; i < _slotHighWater; i++)
        {
            if (ReferenceEquals(_slots[i].RootEntity, entity))
            {
                return i;
            }
        }

        return -1;
    }

    private void TrimHighWater()
    {
        while (_slotHighWater > 0 && _slots[_slotHighWater - 1].RootEntity is null)
        {
            _slotHighWater--;
        }
    }

    private static void AddPart(Entity parent, string name, Model model, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var part = new Entity(name);
        part.Transform.Position = position;
        part.Transform.Rotation = rotation;
        part.Transform.Scale = scale;
        part.Add(new ModelComponent(model));
        parent.AddChild(part);
    }

    private static TransformComponent CreateAnchor(Entity parent, string name, Vector3 position)
    {
        var anchor = new Entity(name);
        anchor.Transform.Position = position;
        parent.AddChild(anchor);
        return anchor.Transform;
    }

    private static Model CreateUnitModel(IServiceRegistry services, PrimitiveProceduralModelBase generator, Material material)
    {
        var model = new Model();
        generator.Generate(services, model);
        model.Materials.Add(material);
        return model;
    }

    private static Material CreatePbrMaterial(GraphicsDevice device, Color4 diffuse, float metalness, float glossiness)
    {
        var attributes = new MaterialAttributes
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(diffuse)),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            Specular = new MaterialMetalnessMapFeature(new ComputeFloat(metalness)),
            SpecularModel = new MaterialSpecularMicrofacetModelFeature(),
            MicroSurface = new MaterialGlossinessMapFeature(new ComputeFloat(glossiness)),
        };

        return Material.New(device, new MaterialDescriptor { Attributes = attributes });
    }
}
