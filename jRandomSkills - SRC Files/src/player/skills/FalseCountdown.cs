using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;
using System.Drawing;

namespace src.player.skills;

public sealed class FalseCountdown : ISkill
{
    private const Skills Skill = Skills.FalseCountdown;
    private const string Model = "models/sprays/spray_plane.vmdl";
    private static readonly HashSet<uint> Used = [];

    public static void LoadSkill()
    {
        SkillPackPlayers.Register(Skill);
        jRandomSkills.Instance.AddToManifest(Model);
    }

    public static void UseSkill(CCSPlayerController player)
    {
        uint key = player.Key();
        if (Used.Contains(key) || SkillPackPlayers.LivePawn(player) is not { AbsOrigin: { } origin }) return;
        GameplayEntities.EnsureInitialized();
        CPlantedC4? planted = null;
        foreach (var bomb in GameplayEntities.Bombs)
        {
            if (bomb is not { IsValid: true, BombTicking: true, BombDefused: false }) continue;
            planted = bomb;
            break;
        }

        if (player.Team == CsTeam.CounterTerrorist)
        {
            if (planted?.AbsOrigin is not { } target) return;
            float defuseRange = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "DefuseRange"), 32, 500);
            if (GameplayAim.DistanceSquared(origin, target.X, target.Y, target.Z) > defuseRange * defuseRange) return;
            planted.EmitSound("c4.disarmstart");
            Used.Add(key);
            return;
        }

        if (player.Team != CsTeam.Terrorist || planted != null || GameplayEntities.Sites.Count == 0) return;
        float range = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Range"), 32, 1200);
        if (GameplayAim.Trace(player, range) is not { DidHit: true, IsAllSolid: false } hit ||
            !InsideSite(hit.EndPosX, hit.EndPosY, hit.EndPosZ + 3)) return;

        if (GameplayAim.SpawnMarker(key, Model, new Vector(hit.EndPosX, hit.EndPosY, hit.EndPosZ + 3),
                Color.Transparent) is not { } emitter) return;
        emitter.EmitSound("c4.initiate");
        EntityManager.DestroyEntity(emitter.Index, 2f, hideFromTransmit: false);
        Used.Add(key);
    }

    private static bool InsideSite(float x, float y, float z)
    {
        foreach (var site in GameplayEntities.Sites)
        {
            if (!site.IsValid || site.AbsOrigin is not { } center) continue;
            var collision = site.Collision;
            var mins = collision.Mins;
            var maxs = collision.Maxs;
            if (x >= center.X + mins.X && x <= center.X + maxs.X &&
                y >= center.Y + mins.Y && y <= center.Y + maxs.Y &&
                z >= center.Z + mins.Z && z <= center.Z + maxs.Z) return true;
        }
        return false;
    }

    public static void NewRound() => Used.Clear();
    public static void PlayerDisconnect(uint key) => Used.Remove(key);
    public sealed class SkillConfig() : SkillsInfo.DefaultSkillInfo(Skill, color: "#ece091", disableOnFreezeTime: true, maxPerServer: 2)
    {
        public float Range { get; set; } = 500;
        public float DefuseRange { get; set; } = 150;
    }
}
