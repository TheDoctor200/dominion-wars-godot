using System;
using System.Linq;
using System.Numerics;
using DW.Formats;

namespace DW.Sim;

/// <summary>A docking ring of a station with its entry and exit points.</summary>
public sealed class DockRing
{
    public readonly Ship Station;
    public readonly Component Component;
    public Ship? User { get; internal set; }
    public DockMove Move => (DockMove)(int)Component.Mount!.Facing;
    /// <summary>Heading of a docked ship relative to the station.</summary>
    public float Heading => Component.Mount!.ArcWidth;
    internal readonly Vector3? Entry, Exit;
    internal Vector3 Ring => Component.Mount!.Point;

    internal DockRing(Ship station, Component c)
    {
        Station = station; Component = c;
        Vector3? Point(CompType t) => station.Class.Mounts.LastOrDefault(m => m.Component.Type == t && m.Extra == c.Mount!.PointIndex)?.Point;
        Entry = Point(CompType.DockingEntry); Exit = Point(CompType.DockingExit);
    }

    /// <summary>Ring parameters 0..4 say which ship sizes fit, 0x40d910.</summary>
    public bool Accepts(int size)
    {
        var d = Component.Def;
        return size switch { 1 => d.Param0, 2 => d.Param1, 3 => d.Param2, 4 => d.Param3, 5 => d.Param4, _ => 0 } != 0;
    }
}

public sealed partial class Ship
{
    public Ship? DockShip;                   // station this ship is docking with
    public DockRing? Ring;
    public DockState DockState { get; private set; }
    public bool AmDocked => DockState == DockState.Docked;
    public int AmDockingWithShipId => DockShip?.Id ?? 0;
    /// <summary>Set by the player or script to let a repaired ship leave by itself.</summary>
    public bool PermitExitDock;
    int dockTick;
    Vector3 dockPoint;                       // station-local

    public DockRing? FreeRing(int size) => Alive ? Rings.Find(r => r.User == null && r.Component.Works && r.Accepts(size)) : null;

    /// <summary>Keeps the reserved ring, or finds another when it broke down.</summary>
    bool ClaimRing()
    {
        if (Ring is { } r && r.Component.Works) return true;
        if (Ring != null) { Ring.User = null; Ring = null; }
        return DockShip!.FreeRing(Class.Size) is { } free && Reserve(free);
    }

    /// <summary>0x40d320: a ship's centre stays one radius + 100 off the station's points, at the entry, in the ring and at the exit.</summary>
    bool Reserve(DockRing ring)
    {
        if (ring.Entry is not { } p) return false;
        Ring = ring;
        ring.User = this;
        dockPoint = p + Offset(ring);
        return true;
    }

    Vector3 Offset(DockRing ring)
    {
        float r = Class.Radius + 100, a = ring.Component.Mount!.Extra * Deg;
        float y = ring.Move == DockMove.HoverDown ? r : ring.Move == DockMove.HoverUp ? -r : 0;
        return new(MathF.Sin(a) * r, y, MathF.Cos(a) * r);
    }

    /// <summary>0x40d830: fly to the entry point until the station is close, then the dock takes over.</summary>
    void ApproachRing()
    {
        Destination = DockShip!.ToWorld(dockPoint - Offset(Ring!));
        if (FlatDistance(Destination, Pos) > Class.Radius + 3000) return;
        DockState = DockState.Approach;
        Raise(SimEventType.DockingStarted, DockShip);
    }

    /// <summary>0x40dad0.</summary>
    void PutIntoDock(Ship station, DockRing ring)
    {
        DockShip = station;
        if (!Reserve(ring)) { DockShip = null; return; }
        Pos = station.ToWorld(ring.Ring + Offset(ring));
        ResetHeading(station.Yaw + ring.Heading);
        DockState = DockState.Arrived;
    }

    /// <summary>0x40e300.</summary>
    void CancelDock()
    {
        if (DockShip == null) return;
        if (Ring != null) Ring.User = null;
        Ring = null;
        DockShip = null;
        DockState = DockState.None;
        Target = null;
        State = ShipState.Idle;
        DesiredSpeed = 0;
        ResetHeading(Yaw);
    }

    /// <summary>0x40da30: only a docked ship has to leave first.</summary>
    void Undock() { if (AmDocked) Leave(); }

    void Leave()
    {
        DockState = DockState.Leaving;
        dockPoint = (Ring!.Exit ?? Ring.Entry ?? Ring.Ring) + Offset(Ring);
        Raise(SimEventType.Undocked, DockShip);
    }

    /// <summary>The docking sequence, 0x40dbe0.</summary>
    void TickDocking()
    {
        var station = DockShip!;
        var move = Ring!.Move;
        switch (DockState)
        {
            case DockState.Approach:
            {
                var p = station.ToWorld(dockPoint);
                SteerTo(p);
                bool there = FlatDistance(p, Pos) <= 300;
                DesiredSpeed = there ? 0 : 11.25f;
                if (there) DockState = DockState.Align;
                break;
            }
            case DockState.Align:
            {
                var d = station.ToWorld(dockPoint) - Pos;
                if (d.Length() < Class.Radius * 0.5f) { DockState = DockState.Rotate; break; }
                Pos += new Vector3(Slide(d.X), Slide(d.Y), Slide(d.Z));
                break;
            }
            case DockState.Rotate:
                desiredYaw = Yaw + Wrap180(station.Yaw + Ring.Heading - Yaw);
                if (MathF.Abs(desiredYaw - Yaw) >= 1) { turnHalf = MathF.Abs(desiredYaw - Yaw) / 2; break; }
                ResetHeading(Yaw);
                dockPoint = Ring.Ring + Offset(Ring);
                DockState = DockState.MoveIn;
                break;
            case DockState.MoveIn or DockState.Leaving:
            {
                bool enter = DockState == DockState.MoveIn;
                var d = station.ToWorld(dockPoint) - Pos;
                bool hover = move is DockMove.HoverUp or DockMove.HoverDown;
                if (hover || FlatDistance(d, default) <= 300)
                {
                    if (d.Length() < Class.Radius * 0.5f) { DockState++; break; }
                    Pos += new Vector3(Slide(d.X), Slide(d.Y), Slide(d.Z));
                    break;
                }
                float side = move switch
                {
                    DockMove.NoseIn => enter ? 0 : 180,
                    DockMove.BackIn => enter ? 180 : 0,
                    DockMove.Right => enter ? 90 : 270,
                    DockMove.Left => enter ? 270 : 90,
                    _ => 0,
                };
                // the original drives on along the slot axis; a big ship that starts beside the axis could pass the point for good, so aim at it then
                var axis = new Vector3(MathF.Sin((Yaw + side) * Deg), 0, MathF.Cos((Yaw + side) * Deg));
                var flat = (d with { Y = 0 }) / FlatDistance(d, default);
                Pos += (Vector3.Dot(axis, flat) > 0.98f ? axis : flat) * 11.25f;
                break;
            }
            case DockState.Arrived:
                DockState = DockState.Docked;
                dockTick = World.TickCount;
                PermitExitDock = true;
                Raise(SimEventType.Docked, station);
                break;
            case DockState.Docked:
                if (DockRepair() && PermitExitDock && World.TickCount > dockTick + 180 || !station.Alive) Leave();
                break;
            case DockState.Release:
                CancelDock();
                break;
        }

        static float Slide(float d) => MathF.Abs(d) <= 0.5f ? 0 : Math.Clamp(d, -10, 10);
    }

    /// <summary>0x487220: crews work four times as fast, and lost sections come back one at a time.</summary>
    bool DockRepair()
    {
        bool lost = false;
        for (int i = 0; i < 4; i++)
        {
            if (!Sections[i].Destroyed) continue;
            lost = true;
            if (World.TickCount <= dockTick + (Class.Size + 2) * 40) continue;
            Sections[i].Hits = 0.1f;
            foreach (var c in Components) if (c.Section == i && c.Destroyed) c.Hits = 0;
            dockTick = World.TickCount;
            lost = false;
        }
        return Repair(4) && !lost;
    }
}
