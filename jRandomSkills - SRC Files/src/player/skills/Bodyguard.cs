using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;
using jRandomSkills.src.utils;
using System.Drawing;

namespace src.player.skills;

public sealed class Bodyguard : ISkill
{
    private const Skills Skill = Skills.Bodyguard;
    private sealed record Bond(uint Guard, uint GuardPawn, uint AllyPawn, float Until, float RangeSquared)
    {
        public int Remaining = 35;
        public CBeam? Link;
    }

    private static readonly Dictionary<uint, Bond> Bonds = [];
    private static readonly HashSet<uint> Used = [];
    private static readonly List<uint> Expired = [];

    internal static bool HasBonds => Bonds.Count > 0;

    public static void LoadSkill() => SkillPackPlayers.Register(Skill);

    public static void UseSkill(CCSPlayerController player)
    {
        uint key = player.Key();
        if (Used.Contains(key) || SkillPackPlayers.LivePawn(player) is not { } guard) return;
        float range = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "AimRange"), 16, 2000);
        if (GameplayAim.Trace(player, range) is not { DidHit: true, IsAllSolid: false } hit ||
            GameplayAim.HitPlayer(hit) is not { } ally || ally.Team != player.Team || ally.Key() == key ||
            Bonds.ContainsKey(ally.Key()) || SkillPackPlayers.LivePawn(ally) is not { } protectedPawn) return;
        float distance = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "BreakRange"), range, 3000);
        var bond = new Bond(key, guard.EntityHandle.Raw, protectedPawn.EntityHandle.Raw, Server.CurrentTime + 4, distance * distance);
        if (guard.AbsOrigin is { } start && protectedPawn.AbsOrigin is { } end)
            bond.Link = EntityManager.CreateTrackedBeam(key, Chest(start), Chest(end), Color.FromArgb(110, 150, 210, 230));
        Bonds.Add(ally.Key(), bond);
        Used.Add(key);
    }

    public static void OnTick()
    {
        if (Bonds.Count == 0 || Server.TickCount % 4 != 0) return;
        foreach (var (key, bond) in Bonds)
        {
            var ally = PlayerManager.GetController(key);
            var guard = Resolve(bond, ally);
            if (guard == null)
            {
                Expired.Add(key);
                continue;
            }

            if (bond.Link is { IsValid: true } link && guard.AbsOrigin is { } start &&
                ally?.PlayerPawn.Value?.AbsOrigin is { } end)
            {
                if (link.AbsOrigin is not { } linkStart || linkStart.X != start.X ||
                    linkStart.Y != start.Y || linkStart.Z != start.Z + 42)
                    link.Teleport(Chest(start));
                var linkEnd = link.EndPos;
                if (linkEnd.X == end.X && linkEnd.Y == end.Y && linkEnd.Z == end.Z + 42) continue;
                linkEnd.X = end.X;
                linkEnd.Y = end.Y;
                linkEnd.Z = end.Z + 42;
                Utilities.SetStateChanged(link, "CBeam", "m_vecEndPos");
            }
        }
        foreach (var key in Expired) EndBond(key);
        Expired.Clear();
    }

    internal static void SplitHit(CBaseEntity victim, CTakeDamageInfo info)
    {
        if (Bonds.Count == 0 || info.Damage < 2 || !float.IsFinite(info.Damage) ||
            SkillPackPlayers.Controller(victim) is not { } ally ||
            !Bonds.TryGetValue(ally.Key(), out var bond) ||
            SkillPackPlayers.Controller(info.Attacker.Value) is not { } attacker ||
            attacker.Team == ally.Team || info.Ability.Value is not { IsValid: true } weapon ||
            !weapon.DesignerName.StartsWith("weapon_", StringComparison.Ordinal)) return;

        if (Resolve(bond, ally) is not { } guard)
        {
            EndBond(ally.Key());
            return;
        }

        // The entity pre-hook sees weapon damage before the engine applies standard armor.
        // Split the expected HP loss, then convert the ally's share back to a weapon hit.
        float rawDamage = info.Damage;
        int armor = 0;
        float armorRatio = 1;
        if ((info.BitsDamageType & DamageTypes_t.DMG_BULLET) != 0 &&
            ally.PlayerPawn.Value is { IsValid: true, ArmorValue: > 0 } pawn &&
            IsArmoredHit(pawn, info.HitGroupId) &&
            weapon.As<CCSWeaponBase>().VData is { } data)
        {
            armor = pawn.ArmorValue;
            armorRatio = Math.Clamp(data.ArmorRatio * .5f, .01f, 1f);
        }

        float healthDamage = Math.Max(rawDamage * armorRatio, rawDamage - 2f * armor);
        int amount = TransferAmount(healthDamage, bond.Remaining, guard.Health);
        if (amount <= 0) return;
        bond.Remaining -= amount;
        if (bond.Remaining == 0 || amount == guard.Health) EndBond(ally.Key());

        // The helper applies HP damage without reentering the current damage hook.
        // On a lethal transfer it queues the existing native kill attribution path.
        float remaining = healthDamage - amount;
        info.Damage = armor > 0
            ? Math.Min(MathF.BitIncrement(remaining / armorRatio), remaining + 2f * armor)
            : remaining;
        SkillUtils.TakeHealth(guard, amount, attacker, KillfeedIconsExtensions.FromWeaponName(weapon.DesignerName));
    }

    private static bool IsArmoredHit(CCSPlayerPawn pawn, HitGroup_t group) => group switch
    {
        HitGroup_t.HITGROUP_HEAD => pawn.ItemServices?.As<CCSPlayer_ItemServices>().HasHelmet == true,
        HitGroup_t.HITGROUP_GENERIC or HitGroup_t.HITGROUP_CHEST or HitGroup_t.HITGROUP_STOMACH or
            HitGroup_t.HITGROUP_LEFTARM or HitGroup_t.HITGROUP_RIGHTARM => true,
        _ => false
    };

    internal static int TransferAmount(float damage, int budget, int health) =>
        (int)MathF.Min(MathF.Floor(damage / 2), Math.Min(budget, health));

    private static CCSPlayerPawn? Resolve(Bond bond, CCSPlayerController? ally)
    {
        if (bond.Until <= Server.CurrentTime || SkillPackPlayers.LivePawn(ally) is not { AbsOrigin: { } target } pawn ||
            pawn.EntityHandle.Raw != bond.AllyPawn) return null;
        var controller = PlayerManager.GetController(bond.Guard);
        if (controller?.Team != ally!.Team || SkillPackPlayers.LivePawn(controller) is not { AbsOrigin: { } origin } guard ||
            guard.EntityHandle.Raw != bond.GuardPawn || guard.Health <= 0 ||
            GameplayAim.DistanceSquared(origin, target.X, target.Y, target.Z) > bond.RangeSquared) return null;
        return guard;
    }

    public static void DisableSkill(CCSPlayerController player) => Stop(player.Key());
    public static void PlayerDisconnect(uint key)
    {
        Stop(key);
        Used.Remove(key);
    }
    private static Vector Chest(Vector origin) => new(origin.X, origin.Y, origin.Z + 42);

    private static void EndBond(uint ally)
    {
        if (Bonds.Remove(ally, out var bond) && bond.Link is { IsValid: true } link)
            EntityManager.DestroyBeam(link.Index);
    }

    private static void Stop(uint key)
    {
        EndBond(key);
        foreach (var (ally, bond) in Bonds)
            if (bond.Guard == key) Expired.Add(ally);
        foreach (var ally in Expired) EndBond(ally);
        Expired.Clear();
    }
    public static void NewRound()
    {
        foreach (var bond in Bonds.Values)
            if (bond.Link is { IsValid: true } link) EntityManager.DestroyBeam(link.Index);
        Bonds.Clear();
        Used.Clear();
        Expired.Clear();
    }
    public static void RoundEnd() => NewRound();
    public sealed class SkillConfig() : SkillsInfo.DefaultSkillInfo(Skill, color: "#95cedf", disableOnFreezeTime: true, needsTeammates: true, maxPerServer: 2)
    {
        public float AimRange { get; set; } = 300;
        public float BreakRange { get; set; } = 450;
    }
}
