using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using src.utils;

namespace src.player.skills;

public sealed class BlackBox : ISkill
{
    private const Skills Skill = Skills.BlackBox;
    private readonly record struct Mark(uint Pawn, CsTeam Viewers, float Until);
    private static readonly Dictionary<uint, Mark> Marks = [];
    private static readonly List<uint> Expired = [];

    public static void LoadSkill() => SkillPackPlayers.Register(Skill);

    public static void PlayerDeath(EventPlayerDeath e)
    {
        if (e.Userid is not { IsValid: true } victim || e.Attacker is not { IsValid: true } killer ||
            victim.Team == killer.Team || victim.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist) ||
            !SkillPackPlayers.HasSkill(victim, Skill) || SkillPackPlayers.LivePawn(killer) is not { } pawn) return;
        Marks[killer.Key()] = new(pawn.EntityHandle.Raw, victim.Team, Server.CurrentTime + 5);
    }

    // Runs even if the last owner of the skill just died.
    internal static void RefreshMarks()
    {
        if (Marks.Count == 0) return;
        uint t0 = 0, t1 = 0, ct0 = 0, ct1 = 0;
        foreach (var viewer in PlayerManager.GetTickPlayers())
        {
            if (viewer is not { IsValid: true } || viewer.Slot is < 0 or >= 64) continue;
            uint bit = 1u << (viewer.Slot & 31);
            if (viewer.Team == CsTeam.Terrorist)
            {
                if (viewer.Slot < 32) t0 |= bit;
                else t1 |= bit;
            }
            else if (viewer.Team == CsTeam.CounterTerrorist)
            {
                if (viewer.Slot < 32) ct0 |= bit;
                else ct1 |= bit;
            }
        }

        float now = Server.CurrentTime;
        foreach (var (key, mark) in Marks)
        {
            var killer = PlayerManager.GetController(key);
            if (now >= mark.Until || SkillPackPlayers.LivePawn(killer) is not { } pawn ||
                pawn.EntityHandle.Raw != mark.Pawn || killer!.Team == mark.Viewers)
            {
                Expired.Add(key);
                continue;
            }
            // Let the engine recompute visibility. Never clear another source's bits.
            var mask = pawn.EntitySpottedState.SpottedByMask;
            mask[0] |= mark.Viewers == CsTeam.Terrorist ? t0 : ct0;
            mask[1] |= mark.Viewers == CsTeam.Terrorist ? t1 : ct1;
        }
        foreach (uint key in Expired) Marks.Remove(key);
        Expired.Clear();
    }

    public static void NewRound()
    {
        Marks.Clear();
        Expired.Clear();
    }

    public sealed class SkillConfig() : SkillsInfo.DefaultSkillInfo(Skill, color: "#b1a1ff", needsTeammates: true);
}
