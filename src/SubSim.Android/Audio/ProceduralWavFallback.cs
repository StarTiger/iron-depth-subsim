using System.Buffers.Binary;

namespace SubSim.Android.Audio;

/// <summary>
/// Enumeration of all 14 naval sound cues in Iron Depth.
/// Ordinal values [0..13] are used directly as zero-allocation array indices in <see cref="NavalAudioMixer"/>.
/// </summary>
public enum NavalSfx
{
    ScrewMerchant = 0,
    ScrewDestroyer = 1,
    AsdicPing = 2,
    TorpedoFlood = 3,
    TorpedoLaunch = 4,
    DcSplash = 5,
    DcBlastDistant = 6,
    DcBlastClose = 7,
    HullCreak = 8,
    PipeSpray = 9,
    ElectricSpark = 10,
    DeckGun = 11,
    DiveKlaxon = 12,
    DecoyBlow = 13,
}

/// <summary>
/// Runtime RIFF/WAVE PCM validator and procedural fallback synthesizer for all 14 <see cref="NavalSfx"/> cues.
/// Ensures missing or corrupt <c>.wav</c> assets never throw or mute critical naval audio cues.
/// </summary>
public static class ProceduralWavFallback
{
    public const int SfxCount = 14;
    public const int DefaultSampleRate = 44100;
    public const int DefaultChannels = 1;
    public const int DefaultBitsPerSample = 16;

    private const float TwoPi = MathF.PI * 2f;

    /// <summary>Returns the exact asset filename for <paramref name="sfx"/> (zero allocations).</summary>
    public static string GetAssetFileName(NavalSfx sfx) => sfx switch
    {
        NavalSfx.ScrewMerchant => "screw_merchant.wav",
        NavalSfx.ScrewDestroyer => "screw_destroyer.wav",
        NavalSfx.AsdicPing => "asdic_ping.wav",
        NavalSfx.TorpedoFlood => "torpedo_flood.wav",
        NavalSfx.TorpedoLaunch => "torpedo_launch.wav",
        NavalSfx.DcSplash => "dc_splash.wav",
        NavalSfx.DcBlastDistant => "dc_blast_distant.wav",
        NavalSfx.DcBlastClose => "dc_blast_close.wav",
        NavalSfx.HullCreak => "hull_creak.wav",
        NavalSfx.PipeSpray => "pipe_spray.wav",
        NavalSfx.ElectricSpark => "electric_spark.wav",
        NavalSfx.DeckGun => "deck_gun.wav",
        NavalSfx.DiveKlaxon => "dive_klaxon.wav",
        NavalSfx.DecoyBlow => "decoy_blow.wav",
        _ => "asdic_ping.wav",
    };

    /// <summary>Returns the Android asset relative path under <c>Assets/</c> (zero allocations).</summary>
    public static string GetAndroidAssetPath(NavalSfx sfx) => sfx switch
    {
        NavalSfx.ScrewMerchant => "Audio/screw_merchant.wav",
        NavalSfx.ScrewDestroyer => "Audio/screw_destroyer.wav",
        NavalSfx.AsdicPing => "Audio/asdic_ping.wav",
        NavalSfx.TorpedoFlood => "Audio/torpedo_flood.wav",
        NavalSfx.TorpedoLaunch => "Audio/torpedo_launch.wav",
        NavalSfx.DcSplash => "Audio/dc_splash.wav",
        NavalSfx.DcBlastDistant => "Audio/dc_blast_distant.wav",
        NavalSfx.DcBlastClose => "Audio/dc_blast_close.wav",
        NavalSfx.HullCreak => "Audio/hull_creak.wav",
        NavalSfx.PipeSpray => "Audio/pipe_spray.wav",
        NavalSfx.ElectricSpark => "Audio/electric_spark.wav",
        NavalSfx.DeckGun => "Audio/deck_gun.wav",
        NavalSfx.DiveKlaxon => "Audio/dive_klaxon.wav",
        NavalSfx.DecoyBlow => "Audio/decoy_blow.wav",
        _ => "Audio/asdic_ping.wav",
    };

    /// <summary>Returns whether the cue is designed as a seamless continuous loop.</summary>
    public static bool IsLoopingCue(NavalSfx sfx) => sfx is
        NavalSfx.ScrewMerchant or
        NavalSfx.ScrewDestroyer or
        NavalSfx.PipeSpray or
        NavalSfx.ElectricSpark;

    /// <summary>
    /// Validates a RIFF/WAVE PCM buffer and locates its <c>data</c> chunk.
    /// Returns <see langword="false"/> for truncated, non-RIFF, non-PCM, or silent/empty payloads.
    /// </summary>
    public static bool TryValidateWavPcm(
        ReadOnlySpan<byte> wavBytes,
        out int sampleRate,
        out int channels,
        out int bitsPerSample,
        out int dataOffset,
        out int dataLength)
    {
        sampleRate = 0;
        channels = 0;
        bitsPerSample = 0;
        dataOffset = 0;
        dataLength = 0;

        if (wavBytes.Length < 44)
        {
            return false;
        }

        // Check "RIFF" and "WAVE"
        if (wavBytes[0] != (byte)'R' || wavBytes[1] != (byte)'I' || wavBytes[2] != (byte)'F' || wavBytes[3] != (byte)'F' ||
            wavBytes[8] != (byte)'W' || wavBytes[9] != (byte)'A' || wavBytes[10] != (byte)'V' || wavBytes[11] != (byte)'E')
        {
            return false;
        }

        bool foundFmt = false;
        bool foundData = false;
        int offset = 12;

        while (offset + 8 <= wavBytes.Length)
        {
            uint chunkId = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.Slice(offset, 4));
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.Slice(offset + 4, 4));
            int payloadStart = offset + 8;

            if (chunkSize > (uint)(wavBytes.Length - payloadStart))
            {
                return false;
            }

            // "fmt " = 0x20746D66
            if (chunkId == 0x20746D66u && chunkSize >= 16)
            {
                ushort audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.Slice(payloadStart, 2));
                ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.Slice(payloadStart + 2, 2));
                int sr = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.Slice(payloadStart + 4, 4));
                ushort bps = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.Slice(payloadStart + 14, 2));

                if (audioFormat != 1 || ch < 1 || ch > 2 || sr < 8000 || sr > 96000 || bps != 16)
                {
                    return false;
                }

                channels = ch;
                sampleRate = sr;
                bitsPerSample = bps;
                foundFmt = true;
            }
            // "data" = 0x61746164
            else if (chunkId == 0x61746164u)
            {
                dataOffset = payloadStart;
                dataLength = (int)chunkSize;
                foundData = dataLength >= 32;
            }

            // RIFF chunks are word-aligned (padded to even byte boundary)
            int advance = (int)chunkSize + ((chunkSize & 1u) != 0 ? 1 : 0);
            offset = payloadStart + advance;
            if (foundFmt && foundData)
            {
                return true;
            }
        }

        return foundFmt && foundData;
    }

    /// <summary>
    /// Synthesizes a complete, valid 16-bit mono RIFF/WAVE PCM byte array for <paramref name="sfx"/>.
    /// Intended for one-time initialization fallback when an asset is missing or corrupt.
    /// </summary>
    public static byte[] GenerateWav(NavalSfx sfx, int sampleRate = DefaultSampleRate)
    {
        short[] pcm = GeneratePcm16(sfx, sampleRate);
        int dataBytes = pcm.Length * sizeof(short);
        byte[] wav = new byte[44 + dataBytes];

        // RIFF header
        wav[0] = (byte)'R';
        wav[1] = (byte)'I';
        wav[2] = (byte)'F';
        wav[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        wav[8] = (byte)'W';
        wav[9] = (byte)'A';
        wav[10] = (byte)'V';
        wav[11] = (byte)'E';

        // fmt chunk
        wav[12] = (byte)'f';
        wav[13] = (byte)'m';
        wav[14] = (byte)'t';
        wav[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), DefaultChannels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * DefaultChannels * (DefaultBitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), DefaultChannels * (DefaultBitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), DefaultBitsPerSample);

        // data chunk
        wav[36] = (byte)'d';
        wav[37] = (byte)'a';
        wav[38] = (byte)'t';
        wav[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);

        for (int i = 0; i < pcm.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), pcm[i]);
        }

        return wav;
    }

    /// <summary>Synthesizes a 16-bit mono PCM buffer for <paramref name="sfx"/>.</summary>
    public static short[] GeneratePcm16(NavalSfx sfx, int sampleRate = DefaultSampleRate)
    {
        int sr = Math.Clamp(sampleRate, 8000, 96000);
        uint seed = 0x51A7F3C1u ^ ((uint)sfx * 0x9E3779B9u);

        float[] samples = sfx switch
        {
            NavalSfx.ScrewMerchant => SynthScrew(sr, 2.0f, 2.5f, 58f, 0.45f, false, ref seed),
            NavalSfx.ScrewDestroyer => SynthScrew(sr, 2.0f, 11.5f, 124f, 0.72f, true, ref seed),
            NavalSfx.AsdicPing => SynthAsdicPing(sr, 1.4f, ref seed),
            NavalSfx.TorpedoFlood => SynthTorpedoFlood(sr, 1.6f, ref seed),
            NavalSfx.TorpedoLaunch => SynthTorpedoLaunch(sr, 1.5f, ref seed),
            NavalSfx.DcSplash => SynthDcSplash(sr, 1.2f, ref seed),
            NavalSfx.DcBlastDistant => SynthDcBlastDistant(sr, 2.2f, ref seed),
            NavalSfx.DcBlastClose => SynthDcBlastClose(sr, 2.4f, ref seed),
            NavalSfx.HullCreak => SynthHullCreak(sr, 2.2f, ref seed),
            NavalSfx.PipeSpray => SynthPipeSpray(sr, 2.0f, ref seed),
            NavalSfx.ElectricSpark => SynthElectricSpark(sr, 2.0f, ref seed),
            NavalSfx.DeckGun => SynthDeckGun(sr, 1.8f, ref seed),
            NavalSfx.DiveKlaxon => SynthDiveKlaxon(sr, 1.8f, ref seed),
            NavalSfx.DecoyBlow => SynthDecoyBlow(sr, 1.6f, ref seed),
            _ => SynthAsdicPing(sr, 1.2f, ref seed),
        };

        NormalizePeak(samples, 0.88f);

        short[] pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Math.Clamp(samples[i], -1f, 1f);
            pcm[i] = (short)MathF.Round(clamped * 32767f);
        }

        return pcm;
    }

    private struct OnePole
    {
        private readonly float _a0;
        private readonly float _b1;
        private float _z1;

        public OnePole(float cutoffHz, int sampleRate)
        {
            float c = Math.Clamp(cutoffHz, 10f, sampleRate * 0.45f);
            _b1 = MathF.Exp(-TwoPi * c / sampleRate);
            _a0 = 1f - _b1;
            _z1 = 0f;
        }

        public float LowPass(float x)
        {
            _z1 = _a0 * x + _b1 * _z1;
            return _z1;
        }

        public float HighPass(float x) => x - LowPass(x);
    }

    private struct BandPass
    {
        private OnePole _hp;
        private OnePole _lp;

        public BandPass(float lowHz, float highHz, int sampleRate)
        {
            _hp = new OnePole(lowHz, sampleRate);
            _lp = new OnePole(highHz, sampleRate);
        }

        public float Process(float x) => _lp.LowPass(_hp.HighPass(x));
    }

    private static float[] SynthScrew(
        int sr, float duration, float bladeHz, float fundHz, float cavLevel, bool twinScrew, ref uint seed)
    {
        int n = (int)(duration * sr);
        float snappedBlade = MathF.Max(1f, MathF.Round(bladeHz * duration) / duration);
        float snappedBlade2 = MathF.Max(1f, MathF.Round(snappedBlade * 1.045f * duration) / duration);
        float snappedFund = MathF.Max(20f, MathF.Round(fundHz * duration) / duration);

        var bpCav = new BandPass(twinScrew ? 220f : 110f, twinScrew ? 1850f : 720f, sr);
        var lpSub = new OnePole(twinScrew ? 190f : 140f, sr);
        float[] buf = new float[n];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float p1 = MathF.Pow(0.5f + 0.5f * MathF.Sin(TwoPi * snappedBlade * t), twinScrew ? 2.0f : 1.6f);
            float pulse;
            if (twinScrew)
            {
                float p2 = MathF.Pow(0.5f + 0.5f * MathF.Sin(TwoPi * snappedBlade2 * t + 1.1f), 2.0f);
                pulse = 0.35f + 0.65f * (0.55f * p1 + 0.45f * p2);
            }
            else
            {
                pulse = 0.55f + 0.45f * p1;
            }

            float thrum = 0.50f * MathF.Sin(TwoPi * snappedFund * t)
                + 0.26f * MathF.Sin(TwoPi * snappedFund * 2f * t + 0.4f)
                + (twinScrew ? 0.12f * MathF.Sin(TwoPi * snappedFund * 3f * t) : 0.14f * MathF.Sin(TwoPi * snappedFund * 0.5f * t));

            float cav = bpCav.Process(NextSigned(ref seed)) * pulse * cavLevel * 2.8f;
            float sub = lpSub.LowPass(NextSigned(ref seed)) * 0.72f * pulse;
            buf[i] = MathF.Tanh((thrum * pulse * 0.6f + cav + sub) * 1.1f);
        }

        MakeLoopSeamless(buf, Math.Min(1024, n / 8));
        return buf;
    }

    private static float[] SynthAsdicPing(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpTail = new BandPass(900f, 2100f, sr);
        float[] buf = new float[n];
        int delay1 = (int)(0.068f * sr);
        int delay2 = (int)(0.145f * sr);

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float attack = MathF.Min(1f, t / 0.004f);
            float env = attack * MathF.Exp(-t / 0.34f);
            float fm = 0.6f * MathF.Exp(-t / 0.04f) * MathF.Sin(TwoPi * 185f * t);

            float tone = 0.78f * MathF.Sin(TwoPi * 1410f * t + fm)
                + 0.16f * MathF.Sin(TwoPi * 2825f * t) * MathF.Exp(-t / 0.14f)
                + 0.12f * MathF.Sin(TwoPi * 1416.3f * t) * MathF.Exp(-t / 0.42f);

            float reverb = bpTail.Process(NextSigned(ref seed)) * 0.12f * MathF.Exp(-t / 0.45f);
            float sig = tone * env + reverb;
            if (i >= delay1) sig += buf[i - delay1] * 0.28f;
            if (i >= delay2) sig += buf[i - delay2] * 0.16f;

            float endFade = MathF.Min(1f, (n - 1 - i) / 800f);
            buf[i] = MathF.Tanh(sig * endFade);
        }

        return buf;
    }

    private static float[] SynthTorpedoFlood(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpRush = new BandPass(320f, 2600f, sr);
        var lpGurgle = new OnePole(480f, sr);
        float[] buf = new float[n];
        float phase = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;
            float clank = (0.5f * MathF.Sin(TwoPi * 520f * t) + 0.35f * MathF.Sin(TwoPi * 1180f * t)) * MathF.Exp(-t / 0.025f);
            float env = MathF.Min(1f, t / 0.15f) * (1f - MathF.Max(0f, (u - 0.80f) / 0.20f));

            float cavityHz = 220f + 460f * MathF.Pow(u, 1.35f);
            phase += TwoPi * cavityHz / sr;
            float cavity = MathF.Sin(phase) * 0.22f * env;

            float rush = bpRush.Process(NextSigned(ref seed)) * 2.2f * env;
            float gurgleMod = 0.65f + 0.35f * MathF.Sin(TwoPi * (7f + 9f * u) * t);
            float gurgle = lpGurgle.LowPass(NextSigned(ref seed)) * 1.4f * gurgleMod * env;
            buf[i] = MathF.Tanh(clank * 0.65f + rush + gurgle + cavity);
        }

        return buf;
    }

    private static float[] SynthTorpedoLaunch(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpAir = new BandPass(500f, 3800f, sr);
        var lpThump = new OnePole(180f, sr);
        float[] buf = new float[n];
        float spinPhase = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float thumpEnv = MathF.Min(1f, t / 0.005f) * MathF.Exp(-t / 0.11f);
            float thump = MathF.Sin(TwoPi * 74f * (1f + 0.6f * MathF.Exp(-t / 0.04f)) * t) * thumpEnv * 0.95f;
            float sub = lpThump.LowPass(NextSigned(ref seed)) * thumpEnv * 1.3f;

            float airEnv = MathF.Min(1f, t / 0.015f) * MathF.Exp(-t / 0.26f);
            float air = bpAir.Process(NextSigned(ref seed)) * airEnv * 2.8f;

            float spin = 0f;
            if (t > 0.10f)
            {
                float ts = t - 0.10f;
                float spinHz = 110f + 330f * (1f - MathF.Exp(-ts / 0.35f));
                spinPhase += TwoPi * spinHz / sr;
                float spinEnv = MathF.Min(1f, ts / 0.12f) * MathF.Exp(-ts / 0.75f);
                spin = (0.45f * MathF.Sin(spinPhase) + 0.20f * MathF.Sin(spinPhase * 2f)) * spinEnv;
            }

            float endFade = MathF.Min(1f, (n - 1 - i) / 900f);
            buf[i] = MathF.Tanh((thump + sub + air + spin) * endFade);
        }

        return buf;
    }

    private static float[] SynthDcSplash(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpSpray = new BandPass(450f, 3400f, sr);
        var lpPlunge = new OnePole(240f, sr);
        float[] buf = new float[n];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float plunkEnv = MathF.Min(1f, t / 0.004f) * MathF.Exp(-t / 0.075f);
            float plunk = MathF.Sin(TwoPi * 145f * (0.65f + 0.55f * MathF.Exp(-t / 0.03f)) * t) * plunkEnv * 0.85f;
            float splashEnv = MathF.Min(1f, t / 0.025f) * MathF.Exp(-t / 0.32f);
            float spray = bpSpray.Process(NextSigned(ref seed)) * splashEnv * 2.6f;
            float dt2 = t - 0.18f;
            float wave2 = MathF.Exp(-(dt2 * dt2) / (2f * 0.08f * 0.08f));
            float plunge = lpPlunge.LowPass(NextSigned(ref seed)) * (splashEnv + 0.6f * wave2) * 1.4f;
            float endFade = MathF.Min(1f, (n - 1 - i) / 800f);
            buf[i] = MathF.Tanh((plunk + spray + plunge) * endFade);
        }

        return buf;
    }

    private static float[] SynthDcBlastDistant(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var lpBoom = new OnePole(260f, sr);
        var lpRumble = new OnePole(125f, sr);
        float[] buf = new float[n];
        float phase = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float env = MathF.Min(1f, t / 0.028f) * MathF.Exp(-t / 0.62f);
            float freq = 42f * (1.25f - 0.35f * MathF.Min(1f, t / 0.8f));
            phase += TwoPi * freq / sr;
            float sub = MathF.Sin(phase) * env * 0.85f;

            float dtB = t - 0.42f;
            float bubble2 = 0.42f * MathF.Exp(-(dtB * dtB) / (2f * 0.14f * 0.14f));
            float boom = lpBoom.LowPass(NextSigned(ref seed)) * (env + bubble2) * 2.5f;
            float rumble = lpRumble.LowPass(NextSigned(ref seed)) * MathF.Exp(-t / 0.95f) * 1.8f;
            float endFade = MathF.Min(1f, (n - 1 - i) / 1500f);
            buf[i] = MathF.Tanh((sub + boom + rumble) * endFade);
        }

        return buf;
    }

    private static float[] SynthDcBlastClose(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var lpShock = new OnePole(420f, sr);
        var bpHull = new BandPass(240f, 1400f, sr);
        var lpBubble = new OnePole(160f, sr);
        float[] buf = new float[n];
        float subPhase = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float crack = bpHull.Process(NextSigned(ref seed)) * MathF.Min(1f, t / 0.002f) * MathF.Exp(-t / 0.055f) * 3.8f;
            float ringEnv = MathF.Min(1f, t / 0.003f) * MathF.Exp(-t / 0.24f);
            float ring = (0.55f * MathF.Sin(TwoPi * 310f * t)
                + 0.35f * MathF.Sin(TwoPi * 462f * t)
                + 0.20f * MathF.Sin(TwoPi * 716f * t)) * ringEnv;

            float subEnv = MathF.Min(1f, t / 0.008f) * MathF.Exp(-t / 0.58f);
            float dtB = t - 0.46f;
            float bubble2 = 0.65f * MathF.Exp(-(dtB * dtB) / (2f * 0.11f * 0.11f));
            float freq = 34f * (1.5f * MathF.Exp(-t / 0.14f) + 0.85f);
            subPhase += TwoPi * freq / sr;
            float sub = MathF.Sin(subPhase) * (subEnv + bubble2) * 1.15f;

            float roar = lpShock.LowPass(NextSigned(ref seed)) * (subEnv + 0.7f * bubble2) * 2.6f;
            float debris = lpBubble.LowPass(NextSigned(ref seed)) * MathF.Exp(-t / 1.05f) * 1.5f;
            float endFade = MathF.Min(1f, (n - 1 - i) / 1800f);
            buf[i] = MathF.Tanh((crack + ring * 0.75f + sub + roar + debris) * endFade);
        }

        return buf;
    }

    private static float[] SynthHullCreak(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpMetal = new BandPass(75f, 620f, sr);
        float[] buf = new float[n];
        float p1 = 0f, p2 = 0f, p3 = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float u = t / duration;
            float env = MathF.Pow(MathF.Max(0f, MathF.Sin(MathF.PI * u)), 1.4f);
            float chatter = 0.75f + 0.25f * MathF.Sin(TwoPi * (4.5f + 3f * u) * t);
            float f1 = 86f * (1f - 0.18f * u + 0.05f * MathF.Sin(TwoPi * 1.8f * t));
            p1 += TwoPi * f1 / sr;
            p2 += TwoPi * (f1 * 1.618f) / sr;
            p3 += TwoPi * (f1 * 2.73f) / sr;

            float groan = (0.55f * MathF.Sin(p1 + 0.6f * MathF.Sin(p2)) + 0.32f * MathF.Sin(p2) + 0.18f * MathF.Sin(p3)) * env * chatter;
            float dtPop = t - duration * 0.58f;
            float pop = dtPop >= 0f
                ? (MathF.Sin(TwoPi * 410f * dtPop) + 0.6f * MathF.Sin(TwoPi * 980f * dtPop)) * MathF.Exp(-dtPop / 0.032f) * 0.55f
                : 0f;
            float scrape = bpMetal.Process(NextSigned(ref seed)) * env * 0.65f;
            buf[i] = MathF.Tanh((groan + pop + scrape) * 1.1f);
        }

        return buf;
    }

    private static float[] SynthPipeSpray(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        float turbHz = MathF.Round(6.5f * duration) / duration;
        var bpHiss = new BandPass(1100f, 6800f, sr);
        var bpJet = new BandPass(380f, 1400f, sr);
        float[] buf = new float[n];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float turb = 0.82f + 0.18f * MathF.Sin(TwoPi * turbHz * t) + 0.08f * MathF.Sin(TwoPi * turbHz * 2f * t + 0.9f);
            float hiss = bpHiss.Process(NextSigned(ref seed)) * 2.2f * turb;
            float jet = bpJet.Process(NextSigned(ref seed)) * 1.15f * turb;
            buf[i] = MathF.Tanh(hiss + jet);
        }

        MakeLoopSeamless(buf, Math.Min(1024, n / 8));
        return buf;
    }

    private static float[] SynthElectricSpark(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpArc = new BandPass(1400f, 7500f, sr);
        float[] buf = new float[n];

        ReadOnlySpan<float> starts = [0.14f, 0.48f, 0.89f, 1.26f, 1.68f];
        ReadOnlySpan<float> lengths = [0.07f, 0.11f, 0.05f, 0.13f, 0.08f];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float hum = 0.16f * MathF.Sin(TwoPi * 120f * t) + 0.09f * MathF.Sin(TwoPi * 360f * t);
            float burstEnv = 0f;
            for (int b = 0; b < starts.Length; b++)
            {
                if (t >= starts[b] && t <= starts[b] + lengths[b])
                {
                    float u = (t - starts[b]) / lengths[b];
                    burstEnv = MathF.Max(burstEnv, MathF.Sqrt(MathF.Max(0f, MathF.Sin(MathF.PI * u))));
                }
            }

            float arc = 0f;
            if (burstEnv > 0f)
            {
                float buzz = 0.45f * MathF.Sin(TwoPi * 120f * t) + 0.35f * MathF.Sin(TwoPi * 360f * t);
                float crackle = bpArc.Process(NextSigned(ref seed)) * 3.2f;
                float snap = NextUnit(ref seed) < 0.035f ? NextSigned(ref seed) * 1.4f : 0f;
                arc = (buzz + crackle + snap) * burstEnv;
            }

            buf[i] = MathF.Tanh(hum + arc);
        }

        MakeLoopSeamless(buf, Math.Min(1024, n / 8));
        return buf;
    }

    private static float[] SynthDeckGun(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpCrack = new BandPass(600f, 5200f, sr);
        var lpBoom = new OnePole(280f, sr);
        float[] buf = new float[n];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float crack = bpCrack.Process(NextSigned(ref seed)) * MathF.Min(1f, t / 0.0015f) * MathF.Exp(-t / 0.045f) * 3.5f;
            float boomEnv = MathF.Min(1f, t / 0.004f) * MathF.Exp(-t / 0.24f);
            float boomTone = MathF.Sin(TwoPi * 68f * (1f + 0.4f * MathF.Exp(-t / 0.05f)) * t) * boomEnv * 0.9f;
            float boomRoar = lpBoom.LowPass(NextSigned(ref seed)) * MathF.Exp(-t / 0.55f) * 2.1f;
            float breech = MathF.Sin(TwoPi * 780f * t) * MathF.Exp(-t / 0.09f) * 0.28f;
            float dtE = t - 0.52f;
            float echo = lpBoom.LowPass(NextSigned(ref seed)) * 0.35f * MathF.Exp(-(dtE * dtE) / (2f * 0.26f * 0.26f)) * 1.4f;
            float endFade = MathF.Min(1f, (n - 1 - i) / 1200f);
            buf[i] = MathF.Tanh((crack + boomTone + boomRoar + breech + echo) * endFade);
        }

        return buf;
    }

    private static float[] SynthDiveKlaxon(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpHorn = new BandPass(220f, 2600f, sr);
        float[] buf = new float[n];
        float phase = 0f;

        ReadOnlySpan<float> starts = [0.04f, 0.94f];
        ReadOnlySpan<float> lengths = [0.72f, 0.76f];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float sig = 0f;
            for (int p = 0; p < starts.Length; p++)
            {
                if (t >= starts[p] && t <= starts[p] + lengths[p])
                {
                    float u = (t - starts[p]) / lengths[p];
                    float freq = u < 0.28f
                        ? 270f + 290f * MathF.Pow(u / 0.28f, 0.75f)
                        : (u < 0.68f
                            ? 560f + 14f * MathF.Sin(TwoPi * 18f * t)
                            : 560f - 322f * MathF.Pow((u - 0.68f) / 0.32f, 1.3f));

                    phase += TwoPi * freq / sr;
                    float env = MathF.Min(1f, u / 0.06f) * MathF.Min(1f, (1f - u) / 0.09f);
                    float horn = 0.55f * MathF.Sin(phase)
                        + 0.38f * MathF.Sin(phase * 2f + 0.3f)
                        + 0.24f * MathF.Sin(phase * 3f)
                        + 0.14f * MathF.Sin(phase * 4f)
                        + 0.08f * MathF.Sin(phase * 5f);
                    float rattle = bpHorn.Process(NextSigned(ref seed)) * 0.18f;
                    sig += MathF.Tanh((horn + rattle) * 1.45f) * env;
                }
            }

            buf[i] = sig;
        }

        return buf;
    }

    private static float[] SynthDecoyBlow(int sr, float duration, ref uint seed)
    {
        int n = (int)(duration * sr);
        var bpAir = new BandPass(800f, 5200f, sr);
        var bpBubble = new BandPass(260f, 1500f, sr);
        float[] buf = new float[n];

        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            float valve = MathF.Sin(TwoPi * 320f * (1f + 0.35f * MathF.Exp(-t / 0.03f)) * t)
                * MathF.Min(1f, t / 0.006f) * MathF.Exp(-t / 0.08f) * 0.7f;
            float air = bpAir.Process(NextSigned(ref seed))
                * MathF.Min(1f, t / 0.02f) * MathF.Exp(-t / 0.38f) * 2.6f;
            float bubbleEnv = MathF.Min(1f, MathF.Max(0f, (t - 0.10f) / 0.22f))
                * MathF.Exp(-MathF.Max(0f, t - 0.30f) / 0.85f);
            float fizz = 0.72f + 0.28f * MathF.Sin(TwoPi * 19f * t);
            float bubbles = bpBubble.Process(NextSigned(ref seed)) * bubbleEnv * fizz * 2.2f;
            float endFade = MathF.Min(1f, (n - 1 - i) / 1000f);
            buf[i] = MathF.Tanh((valve + air + bubbles) * endFade);
        }

        return buf;
    }

    private static void MakeLoopSeamless(float[] samples, int fadeSamples)
    {
        if (fadeSamples <= 1 || samples.Length < fadeSamples * 2)
        {
            return;
        }

        int n = samples.Length;
        for (int i = 0; i < fadeSamples; i++)
        {
            float w = i / (float)fadeSamples;
            samples[i] = samples[i] * w + samples[n - fadeSamples + i] * (1f - w);
        }
    }

    private static void NormalizePeak(float[] samples, float targetPeak)
    {
        float peak = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float a = MathF.Abs(samples[i]);
            if (a > peak) peak = a;
        }

        if (peak < 1e-6f)
        {
            return;
        }

        float scale = targetPeak / peak;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = Math.Clamp(samples[i] * scale, -1f, 1f);
        }
    }

    private static float NextUnit(ref uint state)
    {
        uint x = state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        state = x;
        return (x & 0x00FFFFFFu) / 16777215.0f;
    }

    private static float NextSigned(ref uint state) => NextUnit(ref state) * 2f - 1f;
}
