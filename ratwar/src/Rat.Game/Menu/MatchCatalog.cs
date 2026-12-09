using System.Text;
using Rat.Objects;

namespace Rat.Game;

/// <summary>A map the menus offer: its key (what lobbies carry), name and level file.</summary>
public sealed record RatMap(string Key, string DisplayName, string Level);

/// <summary>A game mode the menus offer: its id (what lobbies carry), name and class.</summary>
public sealed record RatMode(string Id, string DisplayName, RatClass Class)
{
    /// <summary>The maps it can be played on (null: every map).</summary>
    public IReadOnlyList<string> Maps => (Class.Default as RatGameMode)?.PlayableMaps;
}

/// <summary>
/// What a match can be: the maps and the game modes (Python's MAPS and GameModes/registry.py). Modes are found from
/// the classes (every RatGameMode subclass); a mode's id is its class name without "GameMode" in snake case
/// (CheeseWarGameMode: cheese_war), as the Python game names them in lobbies.
/// </summary>
public static class MatchCatalog
{
    public const string DefaultMap = "mainmap", DefaultMode = "deathmatch";

    public static readonly IReadOnlyList<RatMap> Maps = [new("mainmap", "Boardwalk", "levels/mainmap.ratlevel")];

    static IReadOnlyList<RatMode> _modes;

    /// <summary>Every mode, Cheese War first (the lobby's default pick), then by name.</summary>
    public static IReadOnlyList<RatMode> Modes => _modes ??= RatClasses.DerivedFrom(RatGameMode.StaticClass)
        .Where(c => c != RatGameMode.StaticClass && !c.IsAbstract)
        .Select(c => new RatMode(IdOf(c), (c.Default as RatGameMode)?.DisplayName ?? c.Name, c))
        .OrderBy(m => m.Id != "cheese_war").ThenBy(m => m.DisplayName, StringComparer.Ordinal).ToList();

    public static RatMap Map(string key) => Maps.FirstOrDefault(m => m.Key == key);
    public static RatMode Mode(string id) => Modes.FirstOrDefault(m => m.Id == id);

    /// <summary>The maps <paramref name="modeId"/> can be played on (all of them if it names none we have).</summary>
    public static IReadOnlyList<RatMap> MapsFor(string modeId)
    {
        var allowed = Mode(modeId)?.Maps;
        var maps = allowed == null ? Maps : Maps.Where(m => allowed.Contains(m.Key)).ToList();
        return maps.Count > 0 ? maps : Maps;
    }

    /// <summary><paramref name="mapKey"/> if the mode allows it, else the mode's first map.</summary>
    public static string CoerceMap(string modeId, string mapKey)
    {
        var maps = MapsFor(modeId);
        return maps.Any(m => m.Key == mapKey) ? mapKey : maps[0].Key;
    }

    public static string IdOf(RatClass mode)
    {
        var name = mode.Name.EndsWith("GameMode") && mode.Name.Length > 8 ? mode.Name[..^8] : mode.Name;
        var id = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) id.Append('_');
            id.Append(char.ToLowerInvariant(name[i]));
        }
        return id.ToString();
    }
}
