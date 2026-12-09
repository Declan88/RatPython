using System.Text;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>One slash command: what it does, its argument hint, where its argument's completions come from, and the
/// handler (returns the line to show the player in chat, or null for none).</summary>
public sealed record ChatCommand(
    string Name, string Help, Func<ChatCommandContext, string[], string> Run, string ArgHint = "",
    Func<ChatCommandContext, IEnumerable<string>> Completions = null)
{
    public string Usage => $"/{Name} {ArgHint}".TrimEnd();
}

/// <summary>Who typed a command, and in which world.</summary>
public sealed record ChatCommandContext(PlayerController Player)
{
    public World World => Player?.World;
    public RatCharacter Rat => Player?.Pawn as RatCharacter;
}

/// <summary>
/// The admin slash commands typed into chat (commands.py): one registry that drives the chat box's autocomplete, help
/// and dispatch. Commands run with authority (the host, today: everyone playing locally); over the network the chat
/// box sends them to the host, which checks <see cref="IsAdmin"/>.
/// </summary>
public static class ChatCommands
{
    static readonly Dictionary<string, ChatCommand> Registry = new(StringComparer.OrdinalIgnoreCase);

    static ChatCommands()
    {
        Register(new("adddummy", "Puts the test dummy down in front of you (or moves it there if it's already up).", AddDummy));
        Register(new("give", "Adds a weapon to your inventory (tab-complete lists them).", Give, "<weapon>", _ => WeaponIds().Keys));
        Register(new("kill", "Kills you, or a named player or the test dummy.", (c, a) => Kill(c, a, smite: false), "[player]", KillTargets));
        Register(new("smite", "Like /kill, with a lightning strike on whoever it hits.", (c, a) => Kill(c, a, smite: true), "[player]", KillTargets));
    }

    public static void Register(ChatCommand command) => Registry[command.Name] = command;

    /// <summary>Every command, alphabetical (the autocomplete list).</summary>
    public static IEnumerable<ChatCommand> All => Registry.Values.OrderBy(c => c.Name, StringComparer.Ordinal);

    public static ChatCommand Find(string name) => Registry.GetValueOrDefault(name ?? "");

    /// <summary>The Steam account that may run commands in anyone's match (network_manager.py's ADMIN_STEAM_ID).</summary>
    public const ulong AdminSteamId = 76561198283674475;

    /// <summary>Whether this player may run commands: anyone playing alone, the host's own player, and the admin
    /// account (network_manager.py's is_admin).</summary>
    public static bool IsAdmin(PlayerController player) => player != null
        && (player.NetMode == NetMode.Standalone || (player.HasAuthority && player.IsLocalController) || player.PlayerState?.UniqueId == AdminSteamId);

    /// <summary>Runs a typed line ("/kill bob", the slash optional) and returns what to show in chat. Always says
    /// something, so a typo isn't silently nothing.</summary>
    public static string Run(PlayerController player, string line)
    {
        var parts = (line ?? "").Trim().TrimStart('/').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "Type a command after the / (press / to see what's available).";
        if (!IsAdmin(player)) return "Only an admin can use commands.";
        if (Find(parts[0]) is not { } command) return $"Unknown command: /{parts[0]} (press / to see what's available)";
        try
        {
            return command.Run(new ChatCommandContext(player), parts[1..]);
        }
        catch (Exception e)
        {
            return $"/{command.Name} failed: {e.Message}";
        }
    }

    // ---------------------------------------------------------------- the commands

    static string AddDummy(ChatCommandContext c, string[] _)
    {
        if (c.World == null) return "No map loaded.";
        return TestDummyController.Spawn(c.World, c.Player.Pawn) != null ? "Test dummy spawned." : "Couldn't put the dummy down.";
    }

    /// <summary>Weapons by id: the class name in snake case without "Weapon" (gouda_gun, farm_sweeper).</summary>
    public static Dictionary<string, RatClass> WeaponIds() =>
        RatClasses.DerivedFrom(RatWeapon.StaticClass).Where(c => c != RatWeapon.StaticClass).ToDictionary(c => WeaponId(c.Name), c => c, StringComparer.OrdinalIgnoreCase);

    static string WeaponId(string className)
    {
        if (className.EndsWith("Weapon") && className.Length > 6) className = className[..^6];
        var id = new StringBuilder();
        for (int i = 0; i < className.Length; i++)
        {
            if (char.IsUpper(className[i]) && i > 0) id.Append('_');
            id.Append(char.ToLowerInvariant(className[i]));
        }
        return id.ToString();
    }

    static string Give(ChatCommandContext c, string[] args)
    {
        var weapons = WeaponIds();
        var available = string.Join(", ", weapons.Keys.Order());
        if (args.Length == 0) return $"Usage: /give <weapon> - {available}";
        if (!weapons.TryGetValue(args[0], out var cls)) return $"No weapon '{args[0]}'. Available: {available}.";
        if (c.Rat is not { IsDead: false } rat) return "You need to be alive for that.";
        var weapon = rat.Inventory.Add(cls);
        return weapon == null ? "You already have that (or the inventory is full)." : $"Gave {weapon.DisplayName}.";
    }

    static IEnumerable<string> KillTargets(ChatCommandContext c)
    {
        if (c.Player?.PlayerState?.PlayerName is { Length: > 0 } me) yield return me;
        if (TestDummyController.Find(c.World)?.Pawn is RatCharacter { IsDead: false }) yield return TestDummyController.DummyName;
        foreach (var other in c.World?.GameState?.PlayerArray ?? [])
            if (other != c.Player?.PlayerState && !string.IsNullOrEmpty(other.PlayerName)) yield return other.PlayerName;
    }

    /// <summary>/kill or /smite [name]: you (no name, "me", or your own), the test dummy, or another player.</summary>
    static string Kill(ChatCommandContext c, string[] args, bool smite)
    {
        var name = string.Join(' ', args).Trim();
        var damage = new DamageEvent(smite ? SmiteDamage.StaticClass : BulletDamage.StaticClass);
        string Done(RatCharacter victim, string message)
        {
            if (victim is not { IsDead: false }) return null;
            GameplayStatics.ApplyDamage(victim, victim.Health + 1000f, damage, victim == c.Rat ? null : c.Player, null);
            return message;
        }

        var lower = name.ToLowerInvariant();
        if (lower is "" or "me" or "you" or "self" || string.Equals(name, c.Player?.PlayerState?.PlayerName, StringComparison.OrdinalIgnoreCase))
            return Done(c.Rat, smite ? "Smitten." : "You died.") ?? "You're already dead.";
        if (lower is "dummy" or "test dummy")
        {
            if (TestDummyController.Find(c.World) is not { } dummy) return "No test dummy - use /adddummy first.";
            return Done(dummy.Pawn as RatCharacter, "Test dummy killed.") ?? "The test dummy is already down.";
        }
        foreach (var other in c.World?.GameState?.PlayerArray ?? [])
            if (string.Equals(other.PlayerName, name, StringComparison.OrdinalIgnoreCase))
                return Done((other.Owner as Controller)?.Pawn as RatCharacter, smite ? $"Smote {other.PlayerName}." : $"Killed {other.PlayerName}.")
                    ?? $"{other.PlayerName} is already dead.";
        return $"No connected player named '{name}'.";
    }
}
