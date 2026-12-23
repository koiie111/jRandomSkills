using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace src.player.skills;

// These entities can predate skill assignment (or a hot reload). Seed once per map,
// then use the existing spawn listener even between rounds and while no one has the skill.
internal static class GameplayEntities
{
    private const int WeaponLimit = 512;
    private static bool initialized;
    internal static readonly List<CCSWeaponBase> Weapons = [];
    internal static readonly List<CBombTarget> Sites = [];
    internal static readonly List<CPlantedC4> Bombs = [];

    internal static void Clear()
    {
        initialized = false;
        Weapons.Clear();
        Sites.Clear();
        Bombs.Clear();
    }

    internal static void EnsureInitialized()
    {
        if (initialized) return;
        Clear();
        foreach (var entity in Utilities.GetAllEntities())
            Track(entity, entity.DesignerName);
        initialized = true;
    }

    internal static void NoteSpawn(CEntityInstance entity, string? name)
    {
        if (initialized) Track(entity, name);
    }

    private static void Track(CEntityInstance entity, string? name)
    {
        if (name == "planted_c4")
        {
            Bombs.RemoveAll(static bomb => !bomb.IsValid);
            Bombs.Add(entity.As<CPlantedC4>());
        }
        else if (name == "func_bomb_target")
        {
            Sites.RemoveAll(static site => !site.IsValid);
            Sites.Add(entity.As<CBombTarget>());
        }
        else if (name?.StartsWith("weapon_", StringComparison.Ordinal) == true)
        {
            if (Weapons.Count >= WeaponLimit) Weapons.RemoveAll(static weapon => !weapon.IsValid);
            if (Weapons.Count < WeaponLimit) Weapons.Add(entity.As<CCSWeaponBase>());
        }
    }
}
