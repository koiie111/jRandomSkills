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
    private sealed class Disguise(CCSPlayerController owner, CCSPlayerPawn pawn, CPhysicsPropMultiplayer prop, float speed, float kickDistance, float rattleDistance)
    {
        public readonly CCSPlayerController Owner = owner;
        public readonly CCSPlayerPawn Pawn = pawn;
        public readonly CPhysicsPropMultiplayer Prop = prop;
        public readonly Color Render = pawn.Render;
        public readonly float SpeedBefore = pawn.VelocityModifier;
        public readonly float Speed = speed;
        public readonly float KickDistance = kickDistance;
        public readonly float RattleDistance = rattleDistance;
        public readonly float Until = Server.CurrentTime + 6;
        public bool Kicked;
        public float X, Y, Travel;
    }
    private static readonly Dictionary<uint, Disguise> Active = [];
    private static readonly Dictionary<uint, float> ReadyAt = [];
    private static readonly List<uint> StopKeys = [];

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
            SpawnUrn(key, pos) is not { } prop) return;

        var disguise = new Disguise(player, pawn, prop,
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "SpeedFactor"), .15f, .8f),
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "KickDistance"), 24, 160),
            Math.Clamp(SkillsInfo.GetValue<float>(Skill, "RattleDistance"), 32, 240))
        {
            X = pos.X, Y = pos.Y
        };
        Event.EnableTransmit();
        if (Active.Count == 0)
            jRandomSkills.Instance.RegisterListener<Listeners.OnPlayerButtonsChanged>(OnButtonsChanged);
        pawn.Render = Color.Transparent;
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
        Active.Add(key, disguise);
        ReadyAt[key] = now + Math.Clamp(SkillsInfo.GetValue<float>(Skill, "Cooldown"), 6, 120);
        RefreshSpeed(disguise);
    }

    private static CPhysicsPropMultiplayer? SpawnUrn(uint owner, Vector position)
    {
        if (EntityManager.CreateTrackedPhysicsProp(owner) is not { IsValid: true } prop) return null;
        using (var keys = new CEntityKeyValues())
        {
            keys.SetString("model", Model);
            keys.SetVector("origin", position);
            prop.DispatchSpawn(keys);
        }
        if (!prop.IsValid) return null;
        prop.AcceptInput("DisableMotion");
        prop.AcceptInput("DisableCollision");
        EntityManager.MakeNonSolid(prop);
        prop.TakesDamage = false;
        return prop;
    }

    public static void OnTick()
    {
        if (Active.Count == 0) return;
        float now = Server.CurrentTime;
        foreach (var (key, disguise) in Active)
        {
            if (disguise.Kicked || now >= disguise.Until || !disguise.Prop.IsValid ||
                !SkillPackPlayers.IsCurrentLivePawn(disguise.Owner, disguise.Pawn))
            {
                StopKeys.Add(key);
                continue;
            }
            RefreshSpeed(disguise);
            if (Server.TickCount % 2 != 0 || disguise.Pawn.AbsOrigin is not { } position) continue;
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
    }

    private static void OnButtonsChanged(CCSPlayerController viewer, PlayerButtons pressed, PlayerButtons _)
    {
        if (Active.Count == 0 || (pressed & PlayerButtons.Use) == 0 ||
            PlayerManager.GetPlayerEvent(viewer) is not { IsValid: true } player ||
            SkillPackPlayers.LivePawn(player) is not { AbsOrigin: { } origin } pawn) return;

        var start = new Vector(origin.X, origin.Y, origin.Z + pawn.ViewOffset.Z);
        var direction = SkillUtils.GetForwardVector(pawn.EyeAngles);
        uint playerKey = player.Key();
        uint? target = null;
        float nearest = float.PositiveInfinity;
        foreach (var (key, disguise) in Active)
        {
            if (key == playerKey || !disguise.Prop.IsValid || disguise.Prop.AbsOrigin is not { } center) continue;
            var collision = disguise.Prop.Collision;
            var mins = collision.Mins;
            var maxs = collision.Maxs;
            float enter = 0;
            float exit = Math.Min(nearest, disguise.KickDistance);
            if (!IntersectAxis(start.X, direction.X, center.X + mins.X, center.X + maxs.X, ref enter, ref exit) ||
                !IntersectAxis(start.Y, direction.Y, center.Y + mins.Y, center.Y + maxs.Y, ref enter, ref exit) ||
                !IntersectAxis(start.Z, direction.Z, center.Z + mins.Z, center.Z + maxs.Z, ref enter, ref exit)) continue;
            target = key;
            nearest = enter;
        }

        if (target is not { } targetKey) return;
        // The visual prop has no solid collision. Trace to its visible bounds before revealing it.
        if (GameplayAim.Trace(player, nearest + .5f) is not { IsAllSolid: false } trace ||
            (trace.DidHit && GameplayAim.HitPlayer(trace)?.Key() != targetKey)) return;
        // Stop on the next tick so we never unregister the listener inside its own callback.
        Active[targetKey].Kicked = true;
    }

    private static bool IntersectAxis(float eye, float direction, float min, float max, ref float enter, ref float exit)
    {
        if (MathF.Abs(direction) < .0001f) return eye >= min && eye <= max;
        float near = (min - eye) / direction;
        float far = (max - eye) / direction;
        if (near > far) (near, far) = (far, near);
        enter = Math.Max(enter, near);
        exit = Math.Min(exit, far);
        return enter <= exit;
    }

    private static void RefreshSpeed(Disguise disguise)
    {
        if (disguise.Pawn.VelocityModifier <= disguise.Speed) return;
        disguise.Pawn.VelocityModifier = disguise.Speed;
        Utilities.SetStateChanged(disguise.Pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }

    public static void CheckTransmit(CCheckTransmitInfoList list)
    {
        if (Active.Count == 0 || list.Count == 0) return;
        Span<uint> carried = stackalloc uint[32];
        foreach (var disguise in Active.Values)
        {
            if (!disguise.Pawn.IsValid || !disguise.Owner.IsValid) continue;
            int count = 0;
            if (disguise.Pawn.WeaponServices is { } weapons)
            {
                if (weapons.ActiveWeapon.Value is { IsValid: true } activeWeapon)
                    carried[count++] = activeWeapon.Index;
                foreach (var handle in weapons.MyWeapons)
                {
                    if (count == carried.Length) break;
                    if (handle.Value is { IsValid: true } weapon && !carried[..count].Contains(weapon.Index))
                        carried[count++] = weapon.Index;
                }
            }

            int ownerSlot = disguise.Owner.Slot;
            uint pawnIndex = disguise.Pawn.Index;
            for (int j = 0; j < list.Count; ++j)
            {
                var (info, viewer) = list[j];
                if (viewer is not { IsValid: true } || viewer.Slot == ownerSlot) continue;
                // A dead player still needs the target pawn for the spectator camera.
                if (!viewer.PawnIsAlive && viewer.Pawn.Value?.ObserverServices?.ObserverTarget.Raw == disguise.Pawn.EntityHandle.Raw)
                    continue;
                info.TransmitEntities.Remove(pawnIndex);
                for (int i = 0; i < count; ++i) info.TransmitEntities.Remove(carried[i]);
            }
        }
    }

    private static void Stop(uint key)
    {
        if (!Active.Remove(key, out var disguise)) return;
        if (Active.Count == 0)
            jRandomSkills.Instance.RemoveListener<Listeners.OnPlayerButtonsChanged>(OnButtonsChanged);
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
    }

    public static void DisableSkill(CCSPlayerController player) => Stop(player.Key());
    public static void PlayerDisconnect(uint key)
    {
        Stop(key);
        ReadyAt.Remove(key);
    }
    public static void NewRound()
    {
        foreach (var key in Active.Keys) StopKeys.Add(key);
        foreach (var key in StopKeys) Stop(key);
        StopKeys.Clear();
        ReadyAt.Clear();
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
