using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;
using System.Drawing;

namespace src.player.skills;

public sealed class Trampoline : ISkill
{
    private const Skills Skill = Skills.Trampoline;
    private const string Model = "models/props/de_dust/hr_dust/dust_wood_pallet/dust_wood_pallet_01_small.vmdl";
    private sealed record Pad(CDynamicProp Marker, float X, float Y, float Z, float RadiusSquared, float LaunchSpeed, float Until);
    private static readonly Dictionary<uint, Pad> Pads = [];
    private static readonly HashSet<uint> Used = [];
    private static readonly List<uint> Expired = [];

    public static void LoadSkill()
    {
        SkillPackPlayers.Register(Skill);
        jRandomSkills.Instance.AddToManifest(Model);
    }

    public static void UseSkill(CCSPlayerController player)
    {
        uint key = player.Key();
        if (Used.Contains(key) || Pads.ContainsKey(key)) return;
        float range = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Range"), 32, 500);
        if (GameplayAim.Trace(player, range) is not { DidHit: true, IsAllSolid: false, NormalZ: > .95f } floor) return;
        var position = new Vector(floor.EndPosX, floor.EndPosY, floor.EndPosZ + 1);
        if (GameplayAim.SpawnMarker(key, Model, position, Color.FromArgb(230, 76, 222, 129)) is not { } marker) return;

        float radius = Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Radius"), 16, 96);
        Pads.Add(key, new(marker, position.X, position.Y, position.Z, radius * radius,
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "LaunchSpeed"), 320, 800), Server.CurrentTime + 8));
        Used.Add(key);
    }

    public static void PlayerJump(EventPlayerJump e)
    {
        if (Pads.Count == 0 || SkillPackPlayers.LivePawn(e.Userid) is not { AbsOrigin: { } pos } airborne) return;
        float speed = 0;
        foreach (var pad in Pads.Values)
        {
            if (!pad.Marker.IsValid || pad.Until <= Server.CurrentTime || MathF.Abs(pos.Z - pad.Z) > 12) continue;
            if (GameplayAim.DistanceSquared(pos, pad.X, pad.Y, pos.Z) <= pad.RadiusSquared)
                speed = Math.Max(speed, pad.LaunchSpeed);
        }
        if (speed > 0) airborne.AbsVelocity.Z = Math.Max(airborne.AbsVelocity.Z, speed);
    }

    public static void OnTick()
    {
        if (Pads.Count == 0 || Server.TickCount % 8 != 0) return;
        foreach (var (key, pad) in Pads)
            if (!pad.Marker.IsValid || pad.Until <= Server.CurrentTime) Expired.Add(key);
        foreach (uint key in Expired) Stop(key);
        Expired.Clear();
    }

    public static void DisableSkill(CCSPlayerController player) => Stop(player.Key());
    public static void PlayerDisconnect(uint key)
    {
        Stop(key);
        Used.Remove(key);
    }

    public static void NewRound()
    {
        foreach (var pad in Pads.Values)
            if (pad.Marker.IsValid) EntityManager.DestroyEntity(pad.Marker.Index);
        Pads.Clear();
        Used.Clear();
        Expired.Clear();
    }

    public static void RoundEnd() => NewRound();
    private static void Stop(uint key)
    {
        if (Pads.Remove(key, out var pad) && pad.Marker.IsValid)
            EntityManager.DestroyEntity(pad.Marker.Index);
    }

    public sealed class SkillConfig() : SkillsInfo.DefaultSkillInfo(Skill, color: "#4cde81", disableOnFreezeTime: true, maxPerServer: 2)
    {
        public float Range { get; set; } = 175;
        public float Radius { get; set; } = 27;
        public float LaunchSpeed { get; set; } = 490;
    }
}
