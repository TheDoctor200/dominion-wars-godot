using System;
using System.Linq;
using System.Numerics;
using DW.Formats;

namespace DW.Sim;

/// <summary>What the script intrinsics do to a ship (handler 0x410530); called by <see cref="Battle"/>.</summary>
public sealed partial class Ship
{
    internal int DisabledTicks => disabled ? Math.Max(1, DisabledUntil - World.TickCount) : 0;
    internal bool PowerLocked => powerTimer > 0;

    /// <summary>0x411051.</summary>
    internal void ScriptAttack(Ship target, float range, float speed)
    {
        if (!IsPlayer)
        {
            SetSpeed = MathF.Max(1.5f, MathF.Min(speed, MaxImpulse));
            DesiredSpeed = SetSpeed * SpeedUnit;
        }
        Path = PathMode.None;
        SetAttackPoint(target, range);
        PlanPath();
        State = ShipState.Approaching;
        // 0x4110f2: once per battle, for the race that built the target
        if (target.Class.Race switch { Race.Federation => Xp.FoughtFederation, Race.Klingon => Xp.FoughtKlingon, Race.Cardassian => Xp.FoughtCardassian,
            Race.JemHadar => Xp.FoughtJemHadar, _ => (Xp?)null } is { } fought) AddXp(fought);
    }

    /// <summary>0x411204, 0x40ab90.</summary>
    internal void ScriptMove(float x, float z, float speed)
    {
        SetSpeed = speed;
        groupSpeed = 0;
        DesiredSpeed = speed * SpeedUnit;
        Vector3 to = new(x, World.Center, z);
        if (FlatDistance(to, Pos) < MathF.Sqrt(Class.Radius * Class.Radius + 250000)) return;
        Destination = to;
        Path = PathMode.None;
        PlanPath();
        State = ShipState.Moving;
    }

    /// <summary>0x40ace0, 0x413860.</summary>
    internal void ScriptHalt()
    {
        DesiredSpeed = 0;
        turnRate = 0;
        desiredYaw = Yaw;
        Path = PathMode.None;
    }

    internal void ScriptShields(bool up) { if (up) RaiseShields(); else LowerShields(); }

    internal void ScriptPower(bool on)
    {
        if (on) PowerUp();
        else { DisabledUntil = 0; PowerDown(); }
    }

    internal void ScriptMark() => trigger = true;
    internal bool ForeWeaponsReady => VolleyReady();

    internal bool ScriptCloak(bool on)
    {
        if (on)
        {
            if ((Sight[TeamId] & Sim.Sight.CanCloak) == 0) return false;
            StartCloak();
            return AmCloaked || CloakTimer > 0;
        }
        bool was = AmCloaked;
        Decloak();
        return was;
    }

    internal bool HasLineOfFire => Target is { } t && !FriendInLine(t) && World.ClearOfRocks(Pos, t.Pos, Class.Radius);

    internal void ScriptSweep() { current = new(OrderCode.SensorSweep); DoOrder(); }

    internal bool ScriptTransport(Ship target, bool send, int crew, int count)
    {
        if (send) EndRetrieval();
        TransportTarget = target;
        if (!send && !BeginRetrieval()) return false;
        bool any = false;
        foreach (int type in crew < 0 ? new[] { 7, 6, 5 } : [crew])
            any |= Select(send ? this : target, send ? TransportState.Sending : TransportState.Retrieving, new(OrderCode.None, 0, type, count));
        return send ? BeginTransport() : any;
    }

    internal void ScriptCancelTransport() => CancelTransport();

    internal bool ScriptDock(Ship station)
    {
        if (DockShip != null) { CancelDock(); return false; }
        current = new(OrderCode.Dock, station.Id);
        DoOrder();
        return DockShip != null;
    }

    internal void ScriptRemove(CompType type, int count, int team)
    {
        foreach (var c in Components.Where(c => c.Def.Type == type && (!c.Def.IsCrew || c.Team == team)).Take(count).ToArray()) Detach(c);
    }

    internal void ScriptDamage(int section, float damage)
    {
        SectionHit = Math.Clamp(section, 0, 3);
        Damage(null, damage, null);
    }
}
