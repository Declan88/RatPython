using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rat.Core;
using Rat.Framework;

namespace Rat.Game;

/// <summary>
/// The player's options (settings.py), kept in ~/.ratwar/settings.json with the Python game's names, so the two share
/// one file. Systems read <see cref="Current"/> when they need a value (the death effect reads Gibs when someone
/// dies), so a change from the menu applies at once; the renderer and window options are pushed by <see cref="Apply"/>.
/// </summary>
public sealed class RatSettings
{
    public bool Ssr { get; set; } = true;
    public bool Gibs { get; set; } = true;
    public bool Bloom { get; set; } = true;
    /// <summary>Frames shown per second: 0 matches the monitor, below zero is uncapped.</summary>
    public int FpsLimit { get; set; }
    public bool DamageNumbers { get; set; } = true;
    /// <summary>One number for a direct hit plus its blast on the same player.</summary>
    public bool CombineExplosionDamage { get; set; } = true;
    public float ControllerSensitivity { get; set; } = 1f;
    public bool ControllerInvertY { get; set; }
    public bool AimAssist { get; set; } = true;
    public bool ControllerVibration { get; set; } = true;
    /// <summary>The wardrobe's hat ("" for none) and fur colour (null: natural). C# only: the Python game keeps
    /// them for a session and drops them from the file when it saves.</summary>
    public string Hat { get; set; } = "";
    public float[] FurColor { get; set; }

    [JsonIgnore]
    public Vector3? Fur
    {
        get => FurColor is [var r, var g, var b] ? new Vector3(r, g, b) : null;
        set => FurColor = value is { } c ? [c.X, c.Y, c.Z] : null;
    }


    /// <summary>Where settings live; tests point it somewhere else.</summary>
    public static string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ratwar", "settings.json");

    static RatSettings _current;
    public static RatSettings Current => _current ??= Load();

    /// <summary>Forgets the loaded settings: the next <see cref="Current"/> reads <see cref="FilePath"/> again.</summary>
    public static void Reset() => _current = null;

    public static RatSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize(File.ReadAllText(FilePath), RatSettingsJson.Default.RatSettings) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"[Settings] {FilePath}: {e.Message}; using defaults");
        }
        return new RatSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, RatSettingsJson.Default.RatSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"[Settings] could not save {FilePath}: {e.Message}");
        }
    }

    /// <summary>Pushes the renderer and window options to the running game (startup, and after each change).</summary>
    public void Apply()
    {
        if (Engine.Instance?.Viewport is not { } viewport) return;
        viewport.Renderer.Settings.Ssr = Ssr;
        viewport.Renderer.Settings.Bloom = Bloom;
        viewport.Window.SetFrameRate(FpsLimit);
    }

    /// <summary>Saves and applies (what every menu control does after changing a value).</summary>
    public void Changed()
    {
        Save();
        Apply();
    }
}

/// <summary>The settings file's serializer (source-generated: the game runs with reflection-based JSON off).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(RatSettings))]
internal partial class RatSettingsJson : JsonSerializerContext;
