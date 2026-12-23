using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;
using jRandomSkills.src.utils;

namespace src.player.skills;

public sealed class Bodyguard : ISkill
{
    private const Skills Skill = Skills.Bodyguard;
    private sealed record Bond(uint Guard, uint GuardPawn, uint AllyPawn, float Until, float RangeSquared)
    {
        public int Remaining = 35;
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
        Bonds.Add(ally.Key(), new(key, guard.EntityHandle.Raw, protectedPawn.EntityHandle.Raw, Server.CurrentTime + 4, distance * distance));
        Used.Add(key);
    }

    public static void OnTick()
    {
        if (Bonds.Count == 0 || Server.TickCount % 4 != 0) return;
        foreach (var (key, bond) in Bonds)
            if (Resolve(bond, PlayerManager.GetController(key)) == null) Expired.Add(key);
        foreach (var key in Expired) Bonds.Remove(key);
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
            Bonds.Remove(ally.Key());
            return;
        }

        int amount = TransferAmount(info.Damage, bond.Remaining, guard.Health);
        if (amount <= 0) return;
        bond.Remaining -= amount;
        if (bond.Remaining == 0 || amount == guard.Health) Bonds.Remove(ally.Key());

        // The helper applies HP damage without reentering the current damage hook.
        // On a lethal transfer it queues the existing native kill attribution path.
        info.Damage -= amount;
        SkillUtils.TakeHealth(guard, amount, attacker, KillfeedIconsExtensions.FromWeaponName(weapon.DesignerName));
    }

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
    private static void Stop(uint key)
    {
        Bonds.Remove(key);
        foreach (var (ally, bond) in Bonds)
            if (bond.Guard == key) Expired.Add(ally);
        foreach (var ally in Expired) Bonds.Remove(ally);
        Expired.Clear();
    }
    public static void NewRound()
    {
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
