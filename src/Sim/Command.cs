using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DW.Sim;

public enum CommandKind : byte { Order, Formation, Leave }

/// <summary>One thing a player does in a battle: an order for some of the own ships, a move in formation, or leaving. Everything the interface changes in a battle is one
/// of these, so a network game only has to run the same ones in the same tick everywhere.</summary>
/// <param name="Team">who gives it; from the network the host's word, never the sender's</param>
public sealed record Command(CommandKind Kind, int Team, OrderCode Code, float A, float B, float C, float D, int[] Ships)
{
    public const int MaxShips = 64;
    /// <summary>Highest value of any argument: the far end of the map.</summary>
    const float Most = 1e6f;

    public Command(OrderCode code, IEnumerable<Ship> ships, int team, float a = 0, float b = 0, float c = 0, float d = 0)
        : this(CommandKind.Order, team, code, a, b, c, d, [.. ships.Take(MaxShips).Select(s => s.Id)]) { }

    /// <summary>What doesn't depend on the state of the battle. Orders of other players are not trusted: enums are cast and values used as they are further down.</summary>
    public bool Valid => Enum.IsDefined(Kind) && Team is >= 0 and < World.MaxTeams && Ships.Length <= MaxShips && Fits(A) && Fits(B) && Fits(C) && Fits(D)
        && (Kind != CommandKind.Order || Code switch
        {
            // a place in a formation comes from the simulation itself
            OrderCode.None or OrderCode.Rotate or OrderCode.SensorScan or OrderCode.MoveToFormation => false,
            OrderCode.SetSpeed or OrderCode.SetPursuitRange => A >= 0,
            OrderCode.Attack => B == -1 || Is<Tactic>(B),
            OrderCode.SetTactic => Is<Tactic>(A),
            OrderCode.SetFireMethod => Is<FireRule>(A),
            OrderCode.AimAtSystem => Is<AimAt>(A),
            OrderCode.SetAlertStatus => Is<Alert>(A),
            OrderCode.MoveTo or OrderCode.MoveToWay => D is >= 0 and <= 50000,
            _ => Enum.IsDefined(Code),
        });

    static bool Fits(float x) => MathF.Abs(x) <= Most;       // false for NaN
    static bool Is<T>(float x) where T : struct, Enum => x == (int)x && Enum.IsDefined((T)(object)(int)x);
}

public sealed partial class Battle
{
    /// <summary>The only way in for players. The same on every PC of a network game; does nothing with what the own interface wouldn't ask for.</summary>
    public bool Execute(Command c)
    {
        if (!c.Valid || !World.Teams[c.Team].Human) return false;
        if (c.Kind == CommandKind.Leave) { Leave(c.Team); return true; }
        var own = c.Ships.Distinct().Select(World.ShipById).OfType<Ship>().Where(s => s.IsPlayer && s.Alive && s.TeamId == c.Team).ToList();
        if (own.Count == 0) return false;
        bool moves = c.Kind == CommandKind.Formation || c.Code is OrderCode.MoveTo or OrderCode.MoveToWay;
        var to = World.Clamp(new Vector3(c.A, World.Center, c.C));
        if (moves && c.D < 1200 && World.TouchesSolid(to, 1200)) return false;       // else it is enough to come near
        if (c.Kind == CommandKind.Formation) { World.MoveFormation(own, to); return true; }
        if (c.Code == OrderCode.Dock && World.ShipById((int)c.A) is { } dock && World.IsEnemy(dock.TeamId, c.Team)) return false;
        foreach (var s in own)
            if (moves) s.Order(c.Code, to.X, to.Y, to.Z, c.D);
            else s.Order(c.Code, c.Code == OrderCode.SetSpeed ? MathF.Min(c.A, s.Class.MaxWarp) : c.A, c.B, c.C, c.D);
        return true;
    }

    /// <summary>0x468e3a: the computer fights on with the ships of a player who has left a network game.</summary>
    void Leave(int team)
    {
        World.Teams[team].Human = false;
        foreach (var s in World.Ships)
        {
            if (!s.IsPlayer || s.TeamId != team) continue;
            s.IsPlayer = false;
            brains[s] = "fight";
            Scripts.AttachBrain(s.Id, brains[s]);
            Scripts.InitShip(s.Id);
        }
    }

    // ---------------------------------------------------------------- network games

    /// <summary>Results of the players of a network game by team, as <see cref="Status"/>; null with one player. The mission scripts only know one: they were run
    /// separately on every PC, but here the battle has to be the same everywhere.</summary>
    int[]? results, endsAt;

    public int StatusOf(int team) => results == null ? Status : endsAt![team] is > 0 and var t && t <= World.TickCount ? results[team] : 0;
    public bool IsHuman(int team) => World.Teams[team].Human;

    /// <summary>What the scripts decide for their player (HandlePlayerDead, and at the end of Control), for all of them.</summary>
    void Judge()
    {
        for (int t = 0; t < results!.Length; t++)
        {
            if (!World.Teams[t].Human || results[t] != 0) continue;
            int Bases(int of, bool foes) => World.Ships.Count(s => s.Category == ObjCategory.Starbase && World.IsEnemy(of, s.TeamId) == foes && Scripts.Cells(s.Id).ShipStatus > (int)ShipStatus.Withdrawn);
            if (World.TickCount > 300 && !World.Ships.Exists(s => s.IsPlayer && s.TeamId == t && !Gone(s))) results[t] = 1;
            else if (Scores != null) { if (Objectives[0].Status > 1) results[t] = Scores[t] == Scores.Max() ? 3 : 1; }
            else if (World.TickCount > 5)
                // guess: the first decision between two players decides it for both. In the original each only looks at his own, where neutral platforms can be in the way
                results[t] = Bases(t, false) == 0 ? 1 : Bases(t, true) == 0 ? 3 : Array.IndexOf(results, 3) is >= 0 and var w ? World.IsEnemy(w, t) ? 1 : 3
                    : Enumerable.Range(0, results.Length).Any(e => World.Teams[e].Human && World.IsEnemy(e, t) && Bases(e, false) == 0) ? 3 : 0;
            if (results[t] != 0) endsAt![t] = World.TickCount + 240;       // HandleMissionEnd
        }
    }

    /// <summary>Tells apart battles that should be the same. Covers what orders, movement, fights and random numbers lead to.</summary>
    public ulong Checksum()
    {
        ulong h = 14695981039346656037;
        void Add(uint x) => h = (h ^ x) * 1099511628211;
        void AddF(float x) => Add(BitConverter.SingleToUInt32Bits(x));
        Add((uint)World.TickCount); Add(World.RandomState); Add(Scripts.Random.State);
        foreach (var s in World.Ships)
        {
            AddF(s.Pos.X); AddF(s.Pos.Y); AddF(s.Pos.Z); AddF(s.Yaw); AddF(s.CurrentSpeed); AddF(s.ShieldFore); AddF(s.ShieldAft);
            foreach (var x in s.Sections) AddF(x.Hits);
            foreach (var c in s.Components) AddF(c.Hits);
            Add((uint)(s.TeamId | (int)s.State << 4 | s.TargetId << 12));
        }
        foreach (var g in World.Grounds) { Add((uint)g.TeamId); foreach (var c in g.Components) AddF(c.Hits); }
        foreach (var x in World.Shots) { AddF(x.Pos.X); AddF(x.Pos.Z); }
        if (Scores != null) foreach (int x in Scores) Add((uint)x);
        return h;
    }
}
