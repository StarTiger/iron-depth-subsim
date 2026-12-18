using System.Text.Json;

namespace SubSim.Core.Missions;

public sealed class AudioSettings
{
    public float MasterVolume { get; set; } = 0.85f;
    public float SfxVolume { get; set; } = 0.90f;
    public float HydrophoneVolume { get; set; } = 1.0f;
    public bool MuteAll { get; set; }
}

public sealed class GraphicsSettings
{
    public int TargetFps { get; set; } = 60;
    public float RenderScale { get; set; } = 1.0f;
    public bool EnableBloom { get; set; } = true;
    public bool HighQualityWater { get; set; } = true;
}

public sealed class PlayerProfile
{
    public List<int> UnlockedMissionIds { get; set; } = [1];

    public float TotalTonnageSunk { get; set; }

    public int MissionsCompleted { get; set; }

    public AudioSettings Audio { get; set; } = new();

    public GraphicsSettings Graphics { get; set; } = new();

    public static PlayerProfile CreateDefault() => new();

    public void RecordMissionVictory(int completedMissionId, float sunkTonnage, int maxMissionId = 5)
    {
        if (float.IsFinite(sunkTonnage) && sunkTonnage > 0f)
        {
            TotalTonnageSunk += sunkTonnage;
        }

        MissionsCompleted++;

        if (completedMissionId >= 1 && !UnlockedMissionIds.Contains(completedMissionId))
        {
            UnlockedMissionIds.Add(completedMissionId);
        }

        int nextId = completedMissionId + 1;
        if (completedMissionId >= 1 && nextId <= maxMissionId && !UnlockedMissionIds.Contains(nextId))
        {
            UnlockedMissionIds.Add(nextId);
        }

        UnlockedMissionIds.Sort();
    }
}

public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string FilePath { get; }

    public ProfileStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
    }

    public PlayerProfile Load() => Load(FilePath);

    public void Save(PlayerProfile profile) => Save(FilePath, profile);

    public static PlayerProfile Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return PlayerProfile.CreateDefault();
        }

        try
        {
            string json = File.ReadAllText(filePath);
            PlayerProfile? loaded = JsonSerializer.Deserialize<PlayerProfile>(json, JsonOptions);
            return Sanitize(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return PlayerProfile.CreateDefault();
        }
    }

    public static void Save(string filePath, PlayerProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(profile);

        PlayerProfile clean = Sanitize(profile);
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(clean, JsonOptions);
        string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    private static PlayerProfile Sanitize(PlayerProfile? profile)
    {
        if (profile is null)
        {
            return PlayerProfile.CreateDefault();
        }

        profile.UnlockedMissionIds ??= [1];
        if (!profile.UnlockedMissionIds.Contains(1))
        {
            profile.UnlockedMissionIds.Add(1);
        }

        profile.UnlockedMissionIds.Sort();

        if (!float.IsFinite(profile.TotalTonnageSunk) || profile.TotalTonnageSunk < 0f)
        {
            profile.TotalTonnageSunk = 0f;
        }

        if (profile.MissionsCompleted < 0)
        {
            profile.MissionsCompleted = 0;
        }

        profile.Audio ??= new AudioSettings();
        profile.Audio.MasterVolume = Clamp01(profile.Audio.MasterVolume, 0.85f);
        profile.Audio.SfxVolume = Clamp01(profile.Audio.SfxVolume, 0.90f);
        profile.Audio.HydrophoneVolume = Clamp01(profile.Audio.HydrophoneVolume, 1.0f);

        profile.Graphics ??= new GraphicsSettings();
        profile.Graphics.TargetFps = Math.Clamp(profile.Graphics.TargetFps, 30, 144);
        profile.Graphics.RenderScale = float.IsFinite(profile.Graphics.RenderScale)
            ? Math.Clamp(profile.Graphics.RenderScale, 0.5f, 1.5f)
            : 1.0f;

        return profile;
    }

    private static float Clamp01(float value, float fallback)
    {
        return float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : fallback;
    }
}
