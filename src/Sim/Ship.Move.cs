using System;
using System.Collections.Generic;
using System.Numerics;

namespace DW.Sim;

public sealed partial class Ship
{
    Spring yawSpring, rollSpring, speed;
    float desiredYaw, turnRate, turnHalf;

    /// <summary>How the ship gets to its destination (ship+0x642).</summary>
    internal enum PathMode { None, Waypoints = 1, Near = 2, Direct = 3 }
    internal PathMode Path;
    internal readonly List<Vector3> Waypoints = [];
    internal int WaypointIndex;
    public Vector3 Destination;

    // evasive manoeuvres
    public bool AmEvading;
    int evadeStart, evadeDir, evadeClimb;

    public Vector3 Forward => new(MathF.Cos(Pitch * Deg) * MathF.Sin(Yaw * Deg), -MathF.Sin(Pitch * Deg), MathF.Cos(Pitch * Deg) * MathF.Cos(Yaw * Deg));
    internal const float Deg = MathF.PI / 180;

    /// <summary>Ship-local (x starboard, y up, z forward) to world; pitch and roll do not matter outside the death spin.</summary>
    public Vector3 ToWorld(Vector3 p) => Pos + Rotate(Bank(p, Roll), Yaw);
    public Vector3 ToLocal(Vector3 p) => Bank(Rotate(p - Pos, -Yaw), -Roll);
    static Vector3 Bank(Vector3 p, float roll)
    {
        float s = MathF.Sin(roll * Deg), c = MathF.Cos(roll * Deg);
        return new(p.X * c - p.Y * s, p.X * s + p.Y * c, p.Z);
    }
    internal static Vector3 Rotate(Vector3 p, float yaw)
    {
        float s = MathF.Sin(yaw * Deg), c = MathF.Cos(yaw * Deg);
        return new(p.X * c + p.Z * s, p.Y, p.Z * c - p.X * s);
    }

    /// <summary>Direction of a point relative to the bow, -180..180, 0x40be60.</summary>
    public float Bearing(Vector3 p) => Wrap180(Heading(p - Pos) - Yaw);
    internal static float Heading(Vector3 d) => MathF.Atan2(d.X, d.Z) / Deg;
    internal static float Wrap180(float a) { a %= 360; return a > 180 ? a - 360 : a <= -180 ? a + 360 : a; }
    internal static float Wrap360(float a) { a %= 360; return a < 0 ? a + 360 : a; }
    internal static float FlatDistance(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    void ResetHeading(float yaw)
    {
        Yaw = desiredYaw = Wrap360(yaw);
        yawSpring.Reset(Yaw);
        rollSpring.Target = 0;
        turnRate = turnHalf = 0;
    }

    /// <summary>Turn towards a point, 0x40a9f0 / 0x47f7e0. Called every tick it restarts the turn, so the turn rate stays at one
    /// step of the class's yaw acceleration.</summary>
    void SteerTo(Vector3 p)
    {
        turnRate = 0;
        Yaw %= 360;
        desiredYaw = Yaw + Wrap180(Heading(p - Pos) - Yaw);
        turnHalf = MathF.Abs(desiredYaw - Yaw) / 2;
    }

    /// <summary>0x483630.</summary>
    void Turn()
    {
        if (SystemsOff) return;
        float f = MathF.Min(1, DesiredSpeed == 0 ? 0.3f : AbsoluteSpeed / DesiredSpeed * 1.2f);
        float accel = Class.TurnAccel.Y * Mul(Mod.RotationSpeed), bank = Class.TurnAccel.Z * Mul(Mod.RotationSpeed) * f;
        ref float yaw = ref yawSpring.Target;
        ref float roll = ref rollSpring.Target;
        if (turnHalf <= MathF.Abs(desiredYaw - yaw)) turnRate = MathF.Max(accel, turnRate - accel * f);
        else turnRate = MathF.Min(Class.MaxTurnRate.Y, turnRate + accel * f);

        // 0x452c30 keeps the target on the same turn of the circle as the smoothed value
        yaw = yawSpring.Value + Wrap180(yaw - yawSpring.Value);
        yawSpring.Step();
        Yaw = Wrap360(yawSpring.Value);
        float diff = MathF.Abs(desiredYaw - yaw);
        // desiredYaw and the target may sit on different turns of the circle
        if (diff > 180) { desiredYaw = yaw + Wrap180(desiredYaw - yaw); diff = MathF.Abs(desiredYaw - yaw); }
        if (turnRate <= 0) return;
        if (turnRate > diff)
        {
            float level = roll == rollSpring.Value || roll == 0 ? 1 : 1 - MathF.Abs(MathF.Abs(roll) - MathF.Abs(rollSpring.Value)) / MathF.Abs(roll);
            level = MathF.Min(0.2f, MathF.Abs(level * 0.2f));
            turnRate = 0;
            yaw = desiredYaw;
            if (MathF.Abs(roll) > level) roll -= MathF.Sign(roll) * level;
        }
        else if (desiredYaw < yaw)
        {
            roll = diff <= turnHalf ? MathF.Max(0, roll - bank) : roll + bank > Class.MaxBank ? roll : roll + bank;
            yaw = MathF.Max(desiredYaw, yaw - f * turnRate);
        }
        else if (desiredYaw > yaw)
        {
            roll = diff <= turnHalf ? (roll + bank > 0 ? roll : roll + bank) : MathF.Max(-Class.MaxBank, roll - bank);
            // the original turns up to twice as fast to starboard while the smoothed heading lags behind
            float lag = MathF.Abs(MathF.Abs(yaw) - MathF.Abs(yawSpring.Value));
            lag = lag != 0 && yaw != 0 ? lag / MathF.Abs(yaw) : 1;
            yaw = MathF.Min(desiredYaw, yaw + f * turnRate * (1 + lag));
        }
        rollSpring.Step();
        Roll = rollSpring.Value;
    }

    /// <summary>0x47fbf0.</summary>
    void UpdateSpeed()
    {
        if (!Mobile) return;
        float want = DesiredSpeed, impulse = MaxImpulse * SpeedUnit, damaged = MaxImpulseSpd * SpeedUnit;
        if (damaged < want && want <= impulse) DesiredSpeed = damaged;
        ref float p = ref speed.Target;
        if (DesiredSpeed < p) p = MathF.Max(want, p - (p <= impulse || impulse < want ? Class.ImpulseAccel : Class.WarpAccel));
        else p = MathF.Min(want, p + (p > impulse ? Class.WarpAccel : Class.ImpulseAccel));
        speed.Step();
        // the original snaps at the spring's eps; without it a ship never quite stops
        if (p == 0 && MathF.Abs(speed.Value) < 0.001f) speed.Reset(0);
        CurrentSpeed = speed.Value;
    }

    /// <summary>Position step of 0x480a60.</summary>
    void Move()
    {
        var dir = Forward;
        if (Collide()) speed.Reset(0);
        else
        {
            Vel = CurrentSpeed == 0 ? Vel * (Class.Deceleration * 0.999f) : dir * CurrentSpeed;
            Vel += SideThrust * new Vector3(MathF.Sin((Yaw - 90) * Deg), 0, MathF.Cos((Yaw - 90) * Deg));
            Vel.Y += VerticalThrust;
            AbsoluteSpeed = Vel.Length();
        }
        if (!Alive && !Hidden) return;
        FacingSpeed = Vector3.Dot(dir, Vel);
        Pos = World.Clamp(Pos + Vel);
    }

    int collidedWith = -1, collidedAt = -10;

    /// <summary>0x47fd20: half the radii touch during this tick. The new speed is the mean of a perfectly elastic and a perfectly
    /// plastic hit, the change in squared speed is the damage, at most the other ship's mass.</summary>
    bool Collide()
    {
        if (DockState > 0 || Hidden) return false; // guess: nobody bumps into a ship that is not there yet
        foreach (var o in World.Ships)
        {
            if (o == this || !o.Alive && !o.Wreck || o.DockState > 0 || collidedWith == o.Id && World.TickCount <= collidedAt + 2) continue;
            var gap = o.Pos - Pos;
            var rel = Vel - o.Vel;
            float len = rel.LengthSquared(), t = len < 0.01f ? 0 : Math.Clamp(Vector3.Dot(gap, rel) / len, 0, 1);
            float reach = (Class.Radius + o.Class.Radius) * 0.5f;
            if ((gap - rel * t).LengthSquared() > reach * reach) continue;

            var n = gap == Vector3.Zero ? Vector3.UnitX : Vector3.Normalize(gap);
            float m1 = Class.Mass, m2 = o.Class.Mass, a = Vector3.Dot(Vel, n), b = Vector3.Dot(o.Vel, n);
            float common = (a * m1 + b * m2) / (m1 + m2);
            var v1 = Vel + n * ((common + (2 * common - a)) / 2 - a);
            var v2 = o.Vel + n * ((common + (2 * common - b)) / 2 - b);
            float d1 = MathF.Min(m2, MathF.Abs(Vel.LengthSquared() - v1.LengthSquared()));
            float d2 = MathF.Min(m1, MathF.Abs(o.Vel.LengthSquared() - v2.LengthSquared()));
            collidedWith = o.Id; o.collidedWith = Id;
            collidedAt = o.collidedAt = World.TickCount;
            Raise(SimEventType.Collision, o, a - b);
            Damage(null, d1, null);
            if (!Alive) return true;
            Vel = v1; AbsoluteSpeed = v1.Length();
            if (o.Alive) o.Damage(null, d2, null);
            if (o.Alive) { o.Vel = v2; o.AbsoluteSpeed = v2.Length(); }
            return true;
        }
        return false;
    }

    /// <summary>0x40a150: ships that come close pass over and under each other, otherwise everything returns to the y=500000 plane.</summary>
    void KeepAltitude()
    {
        if (!Mobile || DockShip != null || World.TouchesSolid(Pos, Class.Radius + 500)) return;
        bool near = false;
        float best = float.MaxValue, want = Pos.Y;
        foreach (var o in World.Ships)
        {
            if (o == this || o.Dead || o.Dying || o.Hidden) continue;
            float r = o.Class.Radius + Class.Radius, dy = o.Pos.Y - Pos.Y;
            if (FlatDistance(o.Pos, Pos) >= r + 1500) continue;
            near = true;
            if (MathF.Abs(dy) >= r || MathF.Abs(dy) >= best) continue;
            best = MathF.Abs(dy);
            want = dy < 0 || dy == 0 && o.Id <= Id ? o.Pos.Y + r : o.Pos.Y - r;
        }
        float step = near ? (want - Pos.Y) * 0.01f : (World.Center - Pos.Y) * 0.005f;
        Pos.Y = MathF.Abs(step) < 0.1f ? near ? want : World.Center : Pos.Y + step;
    }

    /// <summary>0x499bc0.</summary>
    void CheckWarp()
    {
        if (EnteringWarp || LeavingWarp) return;
        if (!AtWarp && CurrentSpeed > 63.45f)
        {
            EnteringWarp = true;
            Decloak();
            DelayWeapons(1);
            Raise(SimEventType.WarpEntering);
        }
        else if (AtWarp && CurrentSpeed <= 107.1f)
        {
            LeavingWarp = true;
            DelayWeapons(0.95f);
            SetSpeed = MathF.Min(SetSpeed, MaxImpulse);
            Raise(SimEventType.WarpLeaving);
        }
        else return;
        warpStart = World.TickCount;
        warpCounter = 1;
    }

    /// <summary>0x499870, 0x499a50: the ship stretches for 43 ticks, snaps back in 7 and is then in (or out of) warp.</summary>
    void TickWarpTransition()
    {
        if (warpCounter != 0)
        {
            if (warpCounter < 0) WarpStretch = 1 - warpCounter * 0.42f;
            else if ((WarpStretch = 1 + warpCounter * 0.07f) > 4) warpCounter = -8;
            if (++warpCounter == 0)
            {
                WarpStretch = 1;
                AtWarp = DesiredSpeed > MaxImpulse * SpeedUnit;
                Raise(AtWarp ? SimEventType.WarpEntered : SimEventType.WarpLeft);
            }
        }
        if (World.TickCount - warpStart < (EnteringWarp ? 300 : 180)) LowerShields();
        else if (warpCounter == 0) { EnteringWarp = LeavingWarp = false; RaiseShields(); }
    }

    /// <summary>Navigation and firing, 0x413450.</summary>
    void Navigate()
    {
        if (DockState > 0) { TickDocking(); return; }
        if (DockShip != null && !Class.IsDock)
        {
            if (DockShip.Alive && ClaimRing()) { ApproachRing(); NavigateTo(); return; }
            CancelDock();
        }
        if (AmEvading)
        {
            if (Threat() is { } threat) { SteerEvasion(threat); NavigateTo(); return; }
            EndEvasion();
        }
        if (!IsPlayer) AttackRangeInit = MathF.Min(AttackRangeInit, BestWeaponRange);
        var target = Target;
        switch (State)
        {
            case ShipState.Moving: NavigateTo(); break;
            case ShipState.Approaching or ShipState.Attacking when target == null: GoIdle(); break;
            case ShipState.Approaching:
            {
                float range = AttackRangeInit - 200;
                if ((World.TickCount & 15) == 0) SetAttackPoint(target!, range - 500);
                NavigateTo();
                // a ship may reach its attack point just short of its range; 0x413450 then leaves it idle but at speed, and it circles
                if (State == ShipState.Idle) State = ShipState.Approaching;
                float d = FlatDistance(target!.Pos, Pos);
                if (d < range) { State = ShipState.Attacking; DesiredSpeed = 0; speed.Target = 0; }
                else if (Path != PathMode.Waypoints) DesiredSpeed = Approach(d * 0.00135f, Bearing(target.Pos)); // 0x4138a0
                break;
            }
            case ShipState.Attacking:
                SteerTo(target!.Pos);
                if (FlatDistance(target.Pos, Pos) >= AttackRangeInit)
                {
                    State = ShipState.Approaching;
                    SetAttackPoint(target, AttackRangeInit - 700);
                    PlanPath();
                }
                break;
            default:
                if (target != null && !SystemsOff) SteerTo(target.Pos);
                break;
        }
        if (FireRule == FireRule.Hold || SystemsOff || EnteringWarp || LeavingWarp || CloakTimer != 0) return;
        Acquire();
        Fire();
    }

    void GoIdle() { State = ShipState.Idle; CurrentOrder = -1; DesiredSpeed = 0; }

    /// <summary>Common end of 0x413950 and 0x4138a0: slow with distance, no warp while pointing elsewhere.</summary>
    float Approach(float v, float bearing)
    {
        if (MaxImpulse < SetSpeed && CurrentSpeed < MaxImpulse * SpeedUnit && MathF.Abs(bearing) > 20 && MaxImpulse < v) v = MaxImpulse;
        return MathF.Min(v, (groupSpeed > 0 && State == ShipState.Moving ? MathF.Min(groupSpeed, SetSpeed) : SetSpeed) * SpeedUnit);
    }

    /// <summary>Speed that lets a formation arrive together, class units, 0 when on its own; not in the original.</summary>
    float groupSpeed;

    /// <summary>Ticks to a place: cruise, then the slowing down of 0x413950 with distance until the ship counts as there.</summary>
    internal float TravelTime(Vector3 to, float speed)
    {
        float v = speed * SpeedUnit, d = FlatDistance(to, Pos), near = Class.Radius + 500, slow = MathF.Max(near, v / 0.0045f);
        return MathF.Max(0, d - slow) / v + MathF.Max(0, MathF.Log(MathF.Min(d, slow) / near)) / 0.0045f;
    }

    /// <summary>No slower than a third of the ordered speed, a ship that is nearly there need not creep.</summary>
    internal float SpeedToArrive(Vector3 to, float time)
    {
        float low = SetSpeed / 3, high = SetSpeed;
        for (int i = 0; i < 12; i++)
        {
            float v = (low + high) / 2;
            if (TravelTime(to, v) > time) low = v; else high = v;
        }
        return high;
    }

    /// <summary>0x413950.</summary>
    float SpeedFor(float distance, float bearing)
    {
        if (Path == PathMode.Waypoints)
        {
            float off = MathF.Abs(Wrap180(desiredYaw - Yaw)), rate = Class.MaxTurnRate.Y;
            if (off > 15) return rate <= 2 ? 2.25f : rate <= 4 ? 4.5f : rate <= 6 ? 6.75f : 9;
            if (rate <= 2 && off > 1) return 2.25f;
        }
        return Approach(distance * 0.0045f, bearing);
    }

    /// <summary>0x40eb00.</summary>
    void NavigateTo()
    {
        if (!Mobile) return;
        if (Path != PathMode.Waypoints)
        {
            Destination.Y = Pos.Y;
            PlanPath();
            if (Path != PathMode.Waypoints)
            {
                SteerTo(Destination);
                float d = FlatDistance(Destination, Pos);
                if (d < Class.Radius + 500) Arrive();
                else DesiredSpeed = SpeedFor(d, Bearing(Destination));
                return;
            }
        }
        if (WaypointIndex > 0) PlanPath();
        if (Path == PathMode.Waypoints && !FollowPath())
        {
            PlanPath();
            if (Path == PathMode.Waypoints && !FollowPath()) Path = PathMode.Near;
        }
        if (Path == PathMode.Waypoints)
        {
            var w = Waypoints[WaypointIndex];
            SteerTo(w);
            DesiredSpeed = SpeedFor(FlatDistance(Destination, Pos), Bearing(w));
        }
        else { SteerTo(Destination); DesiredSpeed = SpeedFor(FlatDistance(Destination, Pos), Bearing(Destination)); }
    }

    void Arrive()
    {
        State = ShipState.Idle;
        DesiredSpeed = 0;
        if (Target != null && FlatDistance(Target.Pos, Pos) > MaxWorkingWeaponRange) Target = null;
    }

    /// <summary>0x409b70.</summary>
    bool FollowPath()
    {
        if (WaypointIndex >= Waypoints.Count) return false;
        int last = Waypoints.Count - 1;
        float d = FlatDistance(Waypoints[WaypointIndex], Pos);
        if (d < 800)
        {
            if (FlatDistance(Destination, Pos) <= 2828.4f) { Path = PathMode.Near; return false; } // 8e6 squared
            if (WaypointIndex >= last) return false;
            WaypointIndex = Math.Min(last, WaypointIndex + 2);
            return true;
        }
        int nearest = 0;
        for (int i = WaypointIndex + 1; i <= last; i++)
            if (FlatDistance(Waypoints[i], Pos) is var n && n <= d) { d = n; nearest = i; }
        if (nearest != 0) WaypointIndex = Math.Min(last, nearest + 2);
        return true;
    }

    internal void PlanPath() => World.Paths.Plan(this);

    /// <summary>0x409ce0: with a tactic set, a point on the ring slot the target assigned; otherwise straight in.</summary>
    void SetAttackPoint(Ship target, float range)
    {
        if (!Mobile) return;
        Destination = target.Pos;
        if (Tactic != Tactic.Ranged)
            Destination += range * new Vector3(MathF.Sin(AttackBearing * Deg), 0, MathF.Cos(AttackBearing * Deg));
        else if (FlatDistance(target.Pos, Pos) is var d && d > range)
        {
            var dir = (target.Pos - Pos) with { Y = 0 };
            Destination = Pos + dir / d * (d - range);
        }
    }

    /// <summary>Where on the ring around its target this ship may attack from, handed out by World (0x40bc00).</summary>
    public float AttackBearing { get; internal set; }

    /// <summary>The projectile about to hit this ship, or else the ship targeting it: 0x40e6b0, 0x40e7e0.</summary>
    Vector3? Threat()
    {
        Vector3? found = null;
        float angle = 180, dist = float.MaxValue;
        foreach (var s in World.Shots)
        {
            if (s.Target != this) continue;
            var from = s.Def.IsBeam ? s.Source.Pos : s.Pos;
            float a = MathF.Abs(Wrap180(Heading(Pos - from) - (s.Def.IsBeam ? s.Source.Yaw : Heading(s.Velocity)))), d = FlatDistance(from, Pos);
            if (a <= 90 && a < angle && d < dist) { found = from; angle = a; dist = d; }
        }
        if (found != null) return found;
        foreach (var o in World.Ships)
        {
            if (!o.Alive || o.Target != this) continue;
            found = o.Pos;                   // the last one counts even when it is facing away
            float a = MathF.Abs(o.Bearing(Pos)), d = FlatDistance(o.Pos, Pos);
            if (a <= 90 && a < angle && d < dist) { angle = a; dist = d; }
        }
        return found;
    }

    /// <summary>0x40e390: the ship stops, or it would go on in circles around whatever it turns to next.</summary>
    void EndEvasion()
    {
        if (!AmEvading) return;
        AmEvading = false;
        DesiredSpeed = 0;
        ResetHeading(Yaw);
    }

    /// <summary>0x40e3e0.</summary>
    void StartEvasion()
    {
        if (AmEvading || !Mobile) return;
        AmEvading = true;
        SetSpeed = MaxImpulse;
        Target = attackOrder = null;
        State = ShipState.Idle;
        Path = PathMode.None;
        evadeStart = World.TickCount;
        evadeDir = World.Rand(8);
        evadeClimb = World.Rand(3) * 2000 - 2000;
    }

    /// <summary>0x40e490: run 10000 units on a random heading away from the threat, a new one every three seconds.</summary>
    void SteerEvasion(Vector3 threat)
    {
        if (World.TickCount - evadeStart > 0xb2)
        {
            evadeStart = World.TickCount;
            evadeDir = World.Rand(8);
            evadeClimb = World.Rand(3) * 2000 - 2000;
            if (Pos.Y <= 496000 && evadeClimb < 0 || Pos.Y >= 504000 && evadeClimb > 0) evadeClimb = -evadeClimb;
        }
        float a = (Heading(Pos - threat) + evadeDir * 23 - 80) * Deg, edge = World.Radius - 10000;
        bool inside = MathF.Abs(Pos.X - World.Center) <= edge && MathF.Abs(Pos.Z - World.Center) <= edge;
        Destination = inside ? Pos + 10000 * new Vector3(MathF.Sin(a), 0, MathF.Cos(a)) : new(World.Center);
        Destination.Y = Pos.Y + evadeClimb;  // NavigateTo flattens it again, as in the original
        Path = PathMode.None;
    }
}
