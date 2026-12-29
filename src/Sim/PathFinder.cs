using System;
using System.Collections.Generic;
using System.Numerics;

namespace DW.Sim;

/// <summary>Routes around stations and rocks, 0x4094b0: straight if clear, else A* on a grid of 2000 units.</summary>
sealed class PathFinder(World world)
{
    const int Cell = 2000, MaxLeg = 5; // one search reaches 10000 units per axis, then the ship plans again

    static (int X, int Z) CellOf(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Z / Cell));
    static Vector3 Middle((int X, int Z) c) => new(c.X * Cell + Cell / 2, World.Center, c.Z * Cell + Cell / 2);

    public void Plan(Ship s)
    {
        s.Destination = world.Clamp(s.Destination);
        s.WaypointIndex = 0;
        s.Waypoints.Clear();
        if (Clear(s, s.Destination)) { s.Path = Ship.PathMode.Direct; return; }
        s.Path = Ship.PathMode.Near;
        var d = s.Destination - s.Pos;
        if (d.X * d.X + d.Z * d.Z <= 8e6f) return;

        var start = CellOf(s.Pos);
        var leg = new Vector3(Math.Clamp(d.X, -MaxLeg * Cell, MaxLeg * Cell), 0, Math.Clamp(d.Z, -MaxLeg * Cell, MaxLeg * Cell));
        var goal = CellOf(s.Pos + leg);
        if (Blocked(s, goal))
        {
            if (Free(s, goal) is not { } free) return;
            // only the last leg moves the destination itself
            if (goal == CellOf(s.Destination)) s.Destination = Middle(free);
            goal = free;
        }
        if (goal == start || !Search(s, start, goal)) return;
        s.Path = Ship.PathMode.Waypoints;
    }

    bool Clear(Ship s, Vector3 to)
    {
        if (!world.ClearOfRocks(s.Pos, to, 500 + s.Class.Radius)) return false;
        foreach (var o in world.Ships)
            if (o != s && Obstacle(o) && o != s.DockShip && World.SegmentNear(s.Pos, to, o.Pos, s.Class.Radius + 500 + o.Class.Radius)) return false;
        return true;
    }

    static bool Obstacle(Ship o) => !o.Mobile && !o.Dead && !o.Hidden;

    bool Blocked(Ship s, (int X, int Z) c)
    {
        foreach (var o in world.Ships)
        {
            if (o == s || !Obstacle(o)) continue;
            var r = new Vector3(o.Class.Radius);
            var (a, b) = (CellOf(o.Pos - r), CellOf(o.Pos + r));
            if (c.X >= a.X && c.X <= b.X && c.Z >= a.Z && c.Z <= b.Z) return true;
        }
        return world.TouchesSolid(Middle(c) with { Y = s.Pos.Y }, Cell / 2 + s.Class.Radius);
    }

    (int, int)? Free(Ship s, (int X, int Z) c)
    {
        for (int r = 1; r <= MaxLeg; r++)
            for (int x = -r; x <= r; x++)
                for (int z = -r; z <= r; z++)
                    if (Math.Max(Math.Abs(x), Math.Abs(z)) == r && !Blocked(s, (c.X + x, c.Z + z))) return (c.X + x, c.Z + z);
        return null;
    }

    bool Search(Ship s, (int X, int Z) start, (int X, int Z) goal)
    {
        var open = new PriorityQueue<(int X, int Z), float>();
        var cost = new Dictionary<(int X, int Z), float> { [start] = 0 };
        var from = new Dictionary<(int X, int Z), (int X, int Z)>();
        var closed = new HashSet<(int, int)>();
        open.Enqueue(start, 0);
        while (open.TryDequeue(out var c, out _) && closed.Count < 1200) // the original has a pool of 1000 nodes
        {
            if (c == goal)
            {
                for (; c != start; c = from[c]) s.Waypoints.Add(Middle(c));
                s.Waypoints.Reverse();
                if (s.Waypoints.Count > 30) s.Waypoints.RemoveRange(30, s.Waypoints.Count - 30);
                return true;
            }
            if (!closed.Add(c)) continue;
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                {
                    var n = (X: c.X + x, Z: c.Z + z);
                    if (closed.Contains(n) || Blocked(s, n)) continue;
                    float g = cost[c] + (x != 0 && z != 0 ? 1.414f : 1);
                    if (cost.TryGetValue(n, out float old) && old <= g) continue;
                    cost[n] = g;
                    from[n] = c;
                    int dx = Math.Abs(goal.X - n.X), dz = Math.Abs(goal.Z - n.Z);
                    open.Enqueue(n, g + Math.Min(dx, dz) * 1.414f + Math.Abs(dx - dz));
                }
        }
        return false;
    }
}
