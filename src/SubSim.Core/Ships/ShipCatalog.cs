using System.Numerics;

namespace SubSim.Core.Ships;

public enum ShipClass
{
    MerchantFreighter,
    OilTanker,
    TroopTransport,
    Corvette,
    NavalDestroyer,
}

public readonly record struct ShipSpec(
    ShipClass Class,
    int Tonnage,
    float MaxSpeedKnots,
    float CruiseSpeedKnots,
    float MaxHP,
    float AcousticBaseDb,
    float ScrewBladeRateHz,
    float TurnRateDegPerSec,
    bool HasActiveSonar,
    bool HasDepthCharges,
    int InitialDepthCharges,
    int DepthChargePatternSize,
    bool HasNavalGun,
    bool IsVolatileFireTarget,
    bool ZigZagsInConvoy);

public static class ShipCatalog
{
    private const float DegToRad = MathF.PI / 180f;

    private static readonly ShipSpec MerchantFreighterSpec = new(
        Class: ShipClass.MerchantFreighter,
        Tonnage: 7200,
        MaxSpeedKnots: 10.5f,
        CruiseSpeedKnots: 9.0f,
        MaxHP: 150f,
        AcousticBaseDb: 112f,
        ScrewBladeRateHz: 3.5f,
        TurnRateDegPerSec: 1.8f,
        HasActiveSonar: false,
        HasDepthCharges: false,
        InitialDepthCharges: 0,
        DepthChargePatternSize: 0,
        HasNavalGun: false,
        IsVolatileFireTarget: false,
        ZigZagsInConvoy: false);

    private static readonly ShipSpec OilTankerSpec = new(
        Class: ShipClass.OilTanker,
        Tonnage: 10500,
        MaxSpeedKnots: 11.5f,
        CruiseSpeedKnots: 10.0f,
        MaxHP: 140f,
        AcousticBaseDb: 115f,
        ScrewBladeRateHz: 3.2f,
        TurnRateDegPerSec: 1.5f,
        HasActiveSonar: false,
        HasDepthCharges: false,
        InitialDepthCharges: 0,
        DepthChargePatternSize: 0,
        HasNavalGun: false,
        IsVolatileFireTarget: true,
        ZigZagsInConvoy: false);

    private static readonly ShipSpec TroopTransportSpec = new(
        Class: ShipClass.TroopTransport,
        Tonnage: 14800,
        MaxSpeedKnots: 17.5f,
        CruiseSpeedKnots: 15.5f,
        MaxHP: 240f,
        AcousticBaseDb: 122f,
        ScrewBladeRateHz: 6.5f,
        TurnRateDegPerSec: 2.5f,
        HasActiveSonar: false,
        HasDepthCharges: false,
        InitialDepthCharges: 0,
        DepthChargePatternSize: 0,
        HasNavalGun: false,
        IsVolatileFireTarget: false,
        ZigZagsInConvoy: true);

    private static readonly ShipSpec CorvetteSpec = new(
        Class: ShipClass.Corvette,
        Tonnage: 950,
        MaxSpeedKnots: 17.5f,
        CruiseSpeedKnots: 14.0f,
        MaxHP: 100f,
        AcousticBaseDb: 126f,
        ScrewBladeRateHz: 8.5f,
        TurnRateDegPerSec: 6.0f,
        HasActiveSonar: true,
        HasDepthCharges: true,
        InitialDepthCharges: 24,
        DepthChargePatternSize: 3,
        HasNavalGun: true,
        IsVolatileFireTarget: false,
        ZigZagsInConvoy: false);

    private static readonly ShipSpec NavalDestroyerSpec = new(
        Class: ShipClass.NavalDestroyer,
        Tonnage: 2100,
        MaxSpeedKnots: 32.0f,
        CruiseSpeedKnots: 16.0f,
        MaxHP: 160f,
        AcousticBaseDb: 136f,
        ScrewBladeRateHz: 12.0f,
        TurnRateDegPerSec: 5.5f,
        HasActiveSonar: true,
        HasDepthCharges: true,
        InitialDepthCharges: 40,
        DepthChargePatternSize: 5,
        HasNavalGun: true,
        IsVolatileFireTarget: false,
        ZigZagsInConvoy: false);

    public static ShipSpec GetSpec(ShipClass shipClass) => shipClass switch
    {
        ShipClass.MerchantFreighter => MerchantFreighterSpec,
        ShipClass.OilTanker => OilTankerSpec,
        ShipClass.TroopTransport => TroopTransportSpec,
        ShipClass.Corvette => CorvetteSpec,
        ShipClass.NavalDestroyer => NavalDestroyerSpec,
        _ => MerchantFreighterSpec,
    };

    /// <summary>
    /// Computes a world-space convoy formation slot offset (zero-allocation) relative to convoy center.
    /// Compass heading: 0 = North (+Y), 90 = East (+X).
    /// </summary>
    public static Vector2 ComputeConvoySlotOffset(
        float convoyHeadingDeg,
        int columnIndex,
        int totalColumns,
        int rowIndex,
        float columnSpacingMeters = 450f,
        float rowSpacingMeters = 350f)
    {
        float headingRad = convoyHeadingDeg * DegToRad;
        var forward = new Vector2(MathF.Sin(headingRad), MathF.Cos(headingRad));
        var starboard = new Vector2(MathF.Cos(headingRad), -MathF.Sin(headingRad));

        float centeredCol = columnIndex - (Math.Max(1, totalColumns) - 1) * 0.5f;
        return starboard * (centeredCol * columnSpacingMeters) - forward * (rowIndex * rowSpacingMeters);
    }

    /// <summary>
    /// Computes an escort destroyer/corvette screen position offset around the convoy vanguard/flanks.
    /// </summary>
    public static Vector2 ComputeEscortScreenOffset(
        float convoyHeadingDeg,
        float relativeBearingDeg,
        float screenRadiusMeters = 1100f)
    {
        float worldAngleRad = (convoyHeadingDeg + relativeBearingDeg) * DegToRad;
        return new Vector2(MathF.Sin(worldAngleRad), MathF.Cos(worldAngleRad)) * screenRadiusMeters;
    }
}
