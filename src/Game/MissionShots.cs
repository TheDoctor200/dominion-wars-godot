using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using DW.Game.Space;
using DW.Sim;
using Godot;
using Num = System.Numerics;
using Ship = DW.Sim.Ship;

namespace DW.Game;

/// <summary>Beams, bolts and torpedoes on the screen. The simulation knows where the tip of a shot is after each tick; here it starts at the emitter of
/// the ship as it is drawn, ends on the surface that stops it and stays on both while the ships move.</summary>
public partial class MissionView
{
    sealed class ShotNode
    {
        public required Node3D Node;
        public Ship? Struck;
        public Num.Vector3 End;          // where it struck, in the space of that ship
        public int EndTick = -1;
    }

    readonly Dictionary<Shot, ShotNode> _shots = [];

    /// <summary>Original: a beam that misses bursts at the edge of the target's box. guess: here it flies on this far instead.</summary>
    const float PastTarget = 3000;

    Transform3D PoseOf(ShipNode n) => new(Coords.Rotation(Angle(n.OldTurn.X, n.Turn.X, _alpha), Angle(n.OldTurn.Y, n.Turn.Y, _alpha), Angle(n.OldTurn.Z, n.Turn.Z, _alpha)), Coords.Position(At(n)));

    void PlaceShots()
    {
        foreach (var shot in Battle.World.Shots)
        {
            if (_shots.ContainsKey(shot) || Effects.Weapon((int)shot.Def.Type) is not { } look) continue;
            Node3D node;
            if (look.Beam > 0) node = Effects.Beam((int)shot.Def.Type, default, default);
            else
            {
                node = new Node3D();
                for (int i = 0; i < look.Shots; i++) node.AddChild(Effects.Projectile((int)shot.Def.Type));
            }
            _shots[shot] = new ShotNode { Node = node };
            Draw(shot, _shots[shot]);
            AddChild(node);
        }
        foreach (var (shot, v) in _shots.ToArray())
            if (!Draw(shot, v)) { v.Node.QueueFree(); _shots.Remove(shot); }
    }

    /// <summary>False when it is over.</summary>
    bool Draw(Shot shot, ShotNode v)
    {
        float age = 0;                       // ticks since the end
        if (shot.Ended)
        {
            age = Battle.World.TickCount - v.EndTick + (float)_alpha;
            if (v.EndTick < 0 || age >= 1 && (v.Struck != null || !shot.IsBeam)) return false;
        }
        // the last step of the way, up to the surface, is drawn after the tick in which the simulation ended the shot
        var tip = Coords.Position(Mix(shot.PrevPos, shot.Pos, _alpha));
        if (v.Struck is { } struck) tip = Coords.Position(shot.Pos).Lerp(PoseOf(_ships[struck]) * Coords.Direction(v.End), (float)_alpha);
        if (v.Node is not BeamEffect beam)
        {
            var back = Coords.Direction(shot.Velocity == default ? default : Num.Vector3.Normalize(shot.Velocity)) * -200;     // 0x49cd00
            for (int i = 0; i < v.Node.GetChildCount(); i++) ((Node3D)v.Node.GetChild(i)).Position = tip + back * i;
            return !shot.Ended || v.Struck != null;
        }
        beam.From = PoseOf(_ships[shot.Source]) * Coords.Direction(shot.Weapon.Point);
        if (v.Struck == null)
        {
            if (shot.Ended)
            {
                if (age * shot.Def.Speed / 60 > PastTarget) return false;
                tip = beam.From + (Coords.Position(shot.Hits ? shot.Pos : shot.AimPoint) - beam.From).Normalized() * (shot.Length + age * shot.Def.Speed / 60);
            }
            tip = Stop(shot.Source, beam.From, tip);
        }
        beam.To = tip;
        return true;
    }

    /// <summary>Shortens a line to the first surface in its way.</summary>
    Vector3 Stop(Ship source, Vector3 from, Vector3 to)
    {
        float best = from.DistanceSquaredTo(to);
        foreach (var (s, n) in _ships)
        {
            if (s == source || !s.StopsShots) continue;
            var pose = PoseOf(n);
            if (Geometry3D.GetClosestPointToSegment(pose.Origin, from, to).DistanceTo(pose.Origin) > s.Class.Radius * 1.5f) continue;
            var inv = pose.AffineInverse();
            Num.Vector3 a = Local(inv * from), b = Local(inv * to);
            // a shot that passes the box around the ship passes its shield too
            if (s.Class.Shape is not { } shape || !shape.Crosses(a, a + (b - a) * 3) || Meet(s, a, b, ShieldHolds(s, b)) is not { } p) continue;
            var at = pose * Coords.Direction(p);
            if (from.DistanceSquaredTo(at) < best) (best, to) = (from.DistanceSquaredTo(at), at);
        }
        return to;
    }

    static Num.Vector3 Local(Vector3 v) => new(v.X, v.Y, -v.Z);

    static bool ShieldHolds(Ship s, Num.Vector3 local) => s.ShieldActiveStat && (local.Z < 0 ? s.ShieldAft : s.ShieldFore) > 0;

    /// <summary>Where a line from a to b meets the shield, or the hull if that is down; ship-local. The hull may lie a little beyond b.</summary>
    static Num.Vector3? Meet(Ship s, Num.Vector3 a, Num.Vector3 b, bool shield)
    {
        if (shield && HitShape.Shell(a, b, s.Class.ShieldOffset, s.Class.ShieldSize) is { } p) return Within(p);
        return s.Class.Shape?.Surface(a, b, i => !s.Sections[i].Destroyed) is { } q ? Within(q) : null;
        Num.Vector3? Within(Num.Vector3 x) => Num.Vector3.DistanceSquared(a, x) <= Num.Vector3.DistanceSquared(a, b) ? x : null;
    }

    Shot? _breached;                         // the last shot that got through to a hull

    /// <summary>The end of a shot: 0x49c750, 0x49cd00.</summary>
    void ShowEnd(Shot shot, Ship? struck)
    {
        int type = (int)shot.Def.Type;
        if (_shots.TryGetValue(shot, out var v)) v.EndTick = Battle.World.TickCount;
        if (struck == null)
        {
            if (Battle.World.TouchesSolid(shot.Pos, 10)) Put(shot.IsBeam ? Effects.Hit(type, true) : new Sparks(5, 14, 10), shot.Pos);
            else if (shot.IsBeam && v != null && !(shot.Source.Alive && shot.Target is { Alive: true })) v.EndTick = -1;
            return;
        }
        // the simulation lets a shot end somewhere inside the box of a section
        Num.Vector3 way = Path(shot), a = struck.ToLocal(shot.Pos - way), b = struck.ToLocal(shot.Pos), dir = a == b ? default : Num.Vector3.Normalize(b - a);
        bool shield = _breached != shot && struck.ShieldActiveStat;
        var end = Meet(struck, a, b + dir * struck.Class.Radius * 2, shield) ?? b;
        if (v != null) (v.Struck, v.End) = (struck, end);
        // they ride along with the ship; a little in front of the surface
        foreach (var (effect, gap) in new[] { (Effects.Hit(type, shot.IsBeam), 10), (Effects.Strike(type, shot.IsBeam), 60) })
        {
            effect.Position = Coords.Direction(end - dir * gap);
            _ships[struck].Node.AddChild(effect);
        }
        if (!shot.IsBeam) Noise(0x150a, shot.Pos);
    }
}
