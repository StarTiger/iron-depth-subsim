using System.Numerics;

namespace SubSim.Core.Acoustics;

public readonly record struct AcousticSource(int SourceId, Vector2 Position, float NoiseDb, float BladeRateHz);
