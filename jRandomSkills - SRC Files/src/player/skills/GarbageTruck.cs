using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;

namespace src.player.skills;

public sealed class GarbageTruck : ISkill
{
    private const Skills Skill = Skills.GarbageTruck;
    private sealed class Haul(CCSPlayerController owner, float until, float radiusSquared, int limit)
    {
        public readonly CCSPlayerController Owner = owner;
        public readonly float Until = until;
        public readonly float RadiusSquared = radiusSquared;
        public readonly int Limit = limit;
        public readonly List<uint> Guns = new(limit);
        public float NextSound;
    }

    private static readonly Dictionary<uint, Haul> Hauls = [];
    private static readonly Dictionary<uint, float> ReadyAt = [];
    private const int CandidateLimit = 512;
    private static readonly List<uint> Candidates = [];
    private static readonly HashSet<uint> Claimed = [];
    private static readonly List<uint> Expired = [];

    public static void LoadSkill() => SkillPackPlayers.Register(Skill);

    public static void UseSkill(CCSPlayerController player)
    {
        uint key = player.Key();
        if (Hauls.ContainsKey(key))
        {
            Stop(key);
            return;
        }

        float now = Server.CurrentTime;
        if (ReadyAt.GetValueOrDefault(key) > now ||
            SkillPackPlayers.LivePawn(player) is not { AbsOrigin: { } origin }) return;
        float range = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Radius"), 64, 800);
        int limit = Math.Clamp(SkillsInfo.GetValue<int>(Skill, "MaxWeapons"), 1, 10);
        var haul = new Haul(player, now + 5, range * range, limit);
        if (Hauls.Count == 0)
        {
            foreach (var entity in Utilities.GetAllEntities())
            {
                if (Candidates.Count >= CandidateLimit) break;
                AddCandidate(entity);
            }
        }
        CollectNearby(haul, origin);
        Hauls.Add(key, haul);
        ReadyAt[key] = now + Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Cooldown"), 5, 120);
    }

    public static void OnEntitySpawned(CEntityInstance entity)
    {
        if (Hauls.Count > 0) AddCandidate(entity);
    }

    private static void AddCandidate(CEntityInstance entity)
    {
        if (Candidates.Count < CandidateLimit && entity.IsValid && entity.DesignerName.StartsWith("weapon_", StringComparison.Ordinal))
            Candidates.Add(entity.EntityHandle.Raw);
    }

    private static void CollectNearby(Haul haul, Vector origin)
    {
        for (int i = Candidates.Count - 1; i >= 0 && haul.Guns.Count < haul.Limit; --i)
        {
            uint handle = Candidates[i];
            var gun = new CHandle<CCSWeaponBase>(handle).Value;
            if (gun is not { IsValid: true })
            {
                Candidates.RemoveAt(i);
                continue;
            }
            if (Claimed.Contains(handle) || !Dropped(gun) || gun.AbsOrigin is not { } position ||
                GameplayAim.DistanceSquared(position, origin.X, origin.Y, origin.Z) > haul.RadiusSquared) continue;
            Claimed.Add(handle);
            haul.Guns.Add(handle);
        }
    }

    private static bool Dropped(CCSWeaponBase weapon) =>
        weapon.IsValid && weapon.OwnerEntity.Value is not { IsValid: true } &&
        weapon.VData?.GearSlot is gear_slot_t.GEAR_SLOT_PISTOL or gear_slot_t.GEAR_SLOT_RIFLE;

    public static void OnTick()
    {
        if (Hauls.Count == 0 || Server.TickCount % 8 != 0) return;
        float now = Server.CurrentTime;
        foreach (var (key, haul) in Hauls)
        {
            if (now >= haul.Until || SkillPackPlayers.LivePawn(haul.Owner) is not { AbsOrigin: { } owner } pawn)
            {
                Expired.Add(key);
                continue;
            }

            if (Server.TickCount % 32 == 0 && haul.Guns.Count < haul.Limit) CollectNearby(haul, owner);
            var (sin, cos) = MathF.SinCos(pawn.EyeAngles.Y * (MathF.PI / 180));
            bool rattled = false;
            for (int i = haul.Guns.Count - 1; i >= 0; --i)
            {
                var gun = new CHandle<CCSWeaponBase>(haul.Guns[i]).Value;
                if (gun is not { IsValid: true } || !Dropped(gun) || gun.AbsOrigin is not { } position)
                {
                    Release(haul, i);
                    continue;
                }

                float behind = 40 + i * 12;
                float side = (i % 3 - 1) * 12;
                float dx = owner.X - cos * behind - sin * side - position.X;
                float dy = owner.Y - sin * behind + cos * side - position.Y;
                float distance = MathF.Sqrt(dx * dx + dy * dy);
                if (distance < 10 || distance * distance > haul.RadiusSquared || MathF.Abs(owner.Z - position.Z) > 80) continue;
                float speed = Math.Min(distance * 6, 290);
                // The normal weapon physics preserves floor contact and solid world collisions.
                gun.Teleport(velocity: new Vector(dx / distance * speed, dy / distance * speed, Math.Min(0, gun.AbsVelocity.Z)));
                if (!rattled && haul.NextSound <= now)
                {
                    gun.EmitSound("SolidMetal.BulletImpact", volume: .65f);
                    haul.NextSound = now + .55f;
                    rattled = true;
                }
            }
        }
        foreach (var key in Expired) Stop(key);
        Expired.Clear();
    }

    private static void Release(Haul haul, int index)
    {
        uint handle = haul.Guns[index];
        Claimed.Remove(handle);
        var weapon = new CHandle<CCSWeaponBase>(handle).Value;
        if (weapon is { IsValid: true } && Dropped(weapon)) weapon.Teleport(velocity: new Vector(0, 0, Math.Min(0, weapon.AbsVelocity.Z)));
        haul.Guns.RemoveAt(index);
    }

    private static void Stop(uint key)
    {
        if (!Hauls.Remove(key, out var haul)) return;
        for (int i = haul.Guns.Count - 1; i >= 0; --i) Release(haul, i);
        if (Hauls.Count == 0) Candidates.Clear();
    }

    public static void DisableSkill(CCSPlayerController player) => Stop(player.Key());
    public static void PlayerDisconnect(uint key)
    {
        Stop(key);
        ReadyAt.Remove(key);
    }
    public static void NewRound()
    {
        foreach (var key in Hauls.Keys) Expired.Add(key);
        foreach (var key in Expired) Stop(key);
        Expired.Clear();
        Claimed.Clear();
        ReadyAt.Clear();
    }
    public static void RoundEnd() => NewRound();
    public sealed class SkillConfig() : SkillsInfo.DefaultSkillInfo(Skill, color: "#bba36f", disableOnFreezeTime: true, maxPerServer: 2)
    {
        public float Radius { get; set; } = 350;
        public int MaxWeapons { get; set; } = 6;
        public float Cooldown { get; set; } = 30;
    }
}
