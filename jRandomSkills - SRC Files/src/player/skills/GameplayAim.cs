using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using System.Drawing;
using CounterStrikeSharp.API.Modules.Utils;
using jRandomSkills.src.utils;
using src.utils;

namespace src.player.skills;

internal static class GameplayAim
{
    internal static CustomTraceResult? Trace(CCSPlayerController player, float range)
    {
        if (SkillPackPlayers.LivePawn(player) is not { AbsOrigin: { } origin } pawn) return null;
        var start = new Vector(origin.X, origin.Y, origin.Z + pawn.ViewOffset.Z);
        return RayTrace.TraceShape(player, start, start + SkillUtils.GetForwardVector(pawn.EyeAngles) * range, allowDebugBeam: false);
    }

    internal static CCSPlayerController? HitPlayer(in CustomTraceResult hit)
    {
        if (!hit.DidHit || hit.IsAllSolid || !hit.HitEntity(out var entity)) return null;
        return PlayerManager.GetPlayerEvent(SkillPackPlayers.Controller(entity));
    }

    internal static CDynamicProp? SpawnMarker(uint owner, string model, Vector origin, Color color)
    {
        if (EntityManager.CreateTrackedPropOverride(owner) is not { IsValid: true } prop) return null;
        using (var keys = new CEntityKeyValues())
        {
            keys.SetString("model", model);
            keys.SetVector("origin", origin);
            keys.SetInt("solid", (int)SolidType_t.SOLID_NONE);
            prop.DispatchSpawn(keys);
        }
        if (!prop.IsValid) return null;
        prop.RenderMode = RenderMode_t.kRenderTransAlpha;
        prop.Render = color;
        Utilities.SetStateChanged(prop, "CBaseModelEntity", "m_clrRender");
        prop.AcceptInput("DisableCollision");
        EntityManager.MakeNonSolid(prop);
        return prop;
    }

    internal static float DistanceSquared(Vector origin, float x, float y, float z)
    {
        float dx = origin.X - x, dy = origin.Y - y, dz = origin.Z - z;
        return dx * dx + dy * dy + dz * dz;
    }
}
