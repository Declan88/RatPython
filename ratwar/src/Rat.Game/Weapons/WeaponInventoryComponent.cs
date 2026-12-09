using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// The weapons a character carries and which one is out (inventory.py). Weapons are actors owned by the character
/// and go with it. Switching puts the old one away (losing a reload in progress) and draws the new one.
/// </summary>
public partial class WeaponInventoryComponent : ActorComponent
{
    /// <summary>Most weapons carried; 0 for no limit.</summary>
    [Property] public int Capacity;

    readonly List<RatWeapon> _weapons = new();

    public IReadOnlyList<RatWeapon> Weapons => _weapons;
    public int CurrentIndex { get; private set; } = -1;
    public RatWeapon Current => CurrentIndex >= 0 && CurrentIndex < _weapons.Count ? _weapons[CurrentIndex] : null;
    public int Count => _weapons.Count;

    /// <summary>The weapon in hand changed (null: none).</summary>
    public event Action<RatWeapon> WeaponChanged;
    /// <summary>A weapon was given (before it's drawn, if it is the first).</summary>
    public event Action<RatWeapon> WeaponAdded;

    public bool Has(RatClass weaponClass) => _weapons.Exists(w => w.Class == weaponClass);

    /// <summary>Gives the owner a new weapon of <paramref name="weaponClass"/> in the next slot (drawn if it is the
    /// first). Null if it's not a weapon, already carried, or the inventory is full.</summary>
    public RatWeapon Add(RatClass weaponClass)
    {
        if (weaponClass == null || !weaponClass.IsChildOf(RatWeapon.StaticClass) || Has(weaponClass)) return null;
        if (Capacity > 0 && _weapons.Count >= Capacity) return null;
        var owner = Owner;
        var weapon = (RatWeapon)World?.SpawnActor(weaponClass, new Transform(owner.ActorLocation),
            new SpawnParameters { Owner = owner, Transient = true });
        if (weapon == null) return null;
        weapon.Instigator = owner as Pawn;
        _weapons.Add(weapon);
        WeaponAdded?.Invoke(weapon);
        if (Current == null) Select(_weapons.Count - 1);
        return weapon;
    }

    /// <summary>Takes a weapon away (destroying it); the selection stays on the same weapon where it can.</summary>
    public bool Remove(RatWeapon weapon)
    {
        int index = _weapons.IndexOf(weapon);
        if (index < 0) return false;
        var current = Current;
        if (weapon == current) weapon.Unequip();
        _weapons.RemoveAt(index);
        weapon.Destroy();
        if (weapon == current)
        {
            CurrentIndex = -1;
            if (_weapons.Count > 0) Select(Math.Min(index, _weapons.Count - 1));
            else WeaponChanged?.Invoke(null);
        }
        else CurrentIndex = _weapons.IndexOf(current);
        return true;
    }

    /// <summary>Takes out the weapon in slot <paramref name="index"/> (wrapping). Returns it.</summary>
    public RatWeapon Select(int index)
    {
        if (_weapons.Count == 0) return null;
        index = ((index % _weapons.Count) + _weapons.Count) % _weapons.Count;
        if (index == CurrentIndex) return Current;
        Current?.Unequip();
        CurrentIndex = index;
        Current.Equip();
        WeaponChanged?.Invoke(Current);
        return Current;
    }

    /// <summary>
    /// A client's copy: the weapons the host gave (it spawns them; they arrive as actors of their own) with slot
    /// <paramref name="current"/> out. New ones are announced like <see cref="Add"/>'s.
    /// </summary>
    public void Replace(IReadOnlyList<RatWeapon> weapons, int current)
    {
        bool same = weapons.Count == _weapons.Count;
        for (int i = 0; same && i < weapons.Count; i++) same = weapons[i] == _weapons[i];
        if (!same)
        {
            var held = Current;
            var added = weapons.Where(w => !_weapons.Contains(w)).ToList();
            _weapons.Clear();
            _weapons.AddRange(weapons);
            foreach (var w in added)
            {
                w.Instigator = Owner as Pawn;
                WeaponAdded?.Invoke(w);
            }
            CurrentIndex = _weapons.IndexOf(held);
            if (held != null && CurrentIndex < 0) held.Unequip();
        }
        if (_weapons.Count == 0)
        {
            if (!same) WeaponChanged?.Invoke(null);
        }
        else if (current >= 0 && current < _weapons.Count && current != CurrentIndex) Select(current);
    }

    /// <summary>The next (+1) or previous (-1) slot, wrapping.</summary>
    public RatWeapon Step(int direction) => Select(CurrentIndex + direction);

    public override void EndPlay(EndPlayReason reason)
    {
        foreach (var w in _weapons) w.Destroy();
        _weapons.Clear();
        CurrentIndex = -1;
        base.EndPlay(reason);
    }
}
