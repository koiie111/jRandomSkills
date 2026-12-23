using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;
using System.Drawing;

namespace src.player.skills;

public sealed class TrashCan : ISkill
{
    private const Skills Skill = Skills.TrashCan;
    private const string Model = "models/props/cs_office/trash_can.vmdl";
    private sealed class Disguise(CCSPlayerController owner, CCSPlayerPawn pawn, CDynamicProp prop, float speed, float kickDistance, float rattleDistance)
    {
        public readonly CCSPlayerController Owner = owner;
        public readonly CCSPlayerPawn Pawn = pawn;
        public readonly CDynamicProp Prop = prop;
        public readonly Color Render = pawn.Render;
        public readonly float SpeedBefore = pawn.VelocityModifier;
        public readonly float Speed = speed;
        public readonly float KickDistance = kickDistance;
        public readonly float RattleDistance = rattleDistance;
        public readonly float Until = Server.CurrentTime + 6;
        public float X, Y, Travel;
    }
    private static readonly Dictionary<uint, Disguise> Active = [];
    private static readonly Dictionary<uint, float> ReadyAt = [];
    private static readonly List<uint> StopKeys = [];
    private static readonly Dictionary<uint, bool> UseHeld = [];

    public static void LoadSkill()
    {
        SkillPackPlayers.Register(Skill);
        jRandomSkills.Instance.AddToManifest(Model);
    }

    public static void UseSkill(CCSPlayerController player)
    {
        uint key = player.Key();
        float now = Server.CurrentTime;
        if (Active.ContainsKey(key) || ReadyAt.GetValueOrDefault(key) > now ||
            SkillPackPlayers.LivePawn(player) is not { AbsOrigin: { } pos } pawn ||
            GameplayAim.SpawnMarker(key, Model, pos, Color.White) is not { } prop) return;

        var disguise = new Disguise(player, pawn, prop,
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "SpeedFactor"), .15f, .8f),
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "KickDistance"), 24, 160),
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "RattleDistance"), 32, 240))
        {
            X = pos.X, Y = pos.Y
        };
        pawn.Render = Color.Transparent;
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
        Active.Add(key, disguise);
        ReadyAt[key] = now + Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Cooldown"), 6, 120);
        RefreshSpeed(disguise);
        // Snapshot currently held keys so activation never turns an existing hold into a kick.
        if (Active.Count == 1)
        {
            foreach (var viewer in PlayerManager.GetTickPlayers())
                if (viewer is { IsValid: true }) UseHeld[viewer.Key()] = (viewer.Buttons & PlayerButtons.Use) != 0;
        }
    }

    public static void OnTick()
    {
        if (Active.Count == 0) return;
        float now = Server.CurrentTime;
        foreach (var (key, disguise) in Active)
        {
            if (now >= disguise.Until || !disguise.Prop.IsValid ||
                SkillPackPlayers.LivePawn(disguise.Owner) is not { AbsOrigin: { } position } current ||
                current.EntityHandle.Raw != disguise.Pawn.EntityHandle.Raw)
            {
                StopKeys.Add(key);
                continue;
            }
            RefreshSpeed(disguise);
            if (Server.TickCount % 2 != 0) continue;
            float dx = position.X - disguise.X, dy = position.Y - disguise.Y;
            if (disguise.Prop.AbsOrigin is not { } propPosition ||
                GameplayAim.DistanceSquared(propPosition, position.X, position.Y, position.Z) > .25f)
                disguise.Prop.Teleport(position);
            disguise.Travel += MathF.Sqrt(dx * dx + dy * dy);
            disguise.X = position.X;
            disguise.Y = position.Y;
            if (disguise.Travel < disguise.RattleDistance) continue;
            disguise.Travel = 0;
            disguise.Prop.EmitSound("SolidMetal.BulletImpact", volume: .55f);
        }
        foreach (var key in StopKeys) Stop(key);
        StopKeys.Clear();
        if (Active.Count == 0) return;

        foreach (var player in PlayerManager.GetTickPlayers())
        {
            if (player is not { IsValid: true, PawnIsAlive: true }) continue;
            uint key = player.Key();
            bool pressed = (player.Buttons & PlayerButtons.Use) != 0;
            bool wasPressed = UseHeld.GetValueOrDefault(key);
            if (wasPressed != pressed) UseHeld[key] = pressed;
            if (!pressed || wasPressed) continue;
            if (GameplayAim.Trace(player, 160) is not { DidHit: true, IsAllSolid: false } hit ||
                GameplayAim.HitPlayer(hit) is not { } target || target.Key() == key ||
                !Active.TryGetValue(target.Key(), out var disguise) || hit.Distance > disguise.KickDistance ||
                disguise.Prop.AbsOrigin is not { } position ||
                hit.EndPosZ < position.Z || hit.EndPosZ > position.Z + Math.Max(32, disguise.Prop.Collision.Maxs.Z)) continue;
            StopKeys.Add(target.Key());
        }
        foreach (var key in StopKeys) Stop(key);
        StopKeys.Clear();
    }

    private static void RefreshSpeed(Disguise disguise)
    {
        if (disguise.Pawn.VelocityModifier <= disguise.Speed) return;
        disguise.Pawn.VelocityModifier = disguise.Speed;
        Utilities.SetStateChanged(disguise.Pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }

    public static void CheckTransmit(CCheckTransmitInfoList list)
    {
        if (Active.Count == 0) return;
        foreach (var disguise in Active.Values)
        {
            if (!disguise.Pawn.IsValid || !disguise.Owner.IsValid) continue;
            var weapon = disguise.Pawn.WeaponServices?.ActiveWeapon.Value;
            int ownerSlot = disguise.Owner.Slot;
            foreach (var (info, viewer) in list)
            {
                if (viewer == null || viewer.Slot == ownerSlot) continue;
                info.TransmitEntities.Remove(disguise.Pawn);
                if (weapon is { IsValid: true }) info.TransmitEntities.Remove(weapon);
            }
        }
    }

    private static void Stop(uint key)
    {
        if (!Active.Remove(key, out var disguise)) return;
        if (disguise.Prop.IsValid) EntityManager.DestroyEntity(disguise.Prop.Index);
        if (disguise.Pawn.IsValid)
        {
            if (disguise.Pawn.Render == Color.Transparent || disguise.Pawn.Render.A == 0)
            {
                disguise.Pawn.Render = disguise.Render;
                Utilities.SetStateChanged(disguise.Pawn, "CBaseModelEntity", "m_clrRender");
            }
            if (MathF.Abs(disguise.Pawn.VelocityModifier - disguise.Speed) < .001f)
            {
                disguise.Pawn.VelocityModifier = disguise.SpeedBefore;
                Utilities.SetStateChanged(disguise.Pawn, "CCSPlayerPawn", "m_flVelocityModifier");
            }
        }
        if (Active.Count == 0) UseHeld.Clear();
    }

    public static void DisableSkill(CCSPlayerController player) => Stop(player.Key());
    public static void PlayerDisconnect(uint key)
    {
        Stop(key);
        UseHeld.Remove(key);
        ReadyAt.Remove(key);
    }
    public static void NewRound()
    {
        foreach (var key in Active.Keys) StopKeys.Add(key);
        foreach (var key in StopKeys) Stop(key);
        StopKeys.Clear();
        ReadyAt.Clear();
        UseHeld.Clear();
    }
    public static void RoundEnd() => NewRound();

    public sealed class SkillConfig() : SkillsInfo.DefaultSkillInfo(Skill, color: "#c5e1a1", disableOnFreezeTime: true, maxPerServer: 2)
    {
        public float SpeedFactor { get; set; } = .35f;
        public float KickDistance { get; set; } = 100;
        public float RattleDistance { get; set; } = 75;
        public float Cooldown { get; set; } = 30;
    }
}
