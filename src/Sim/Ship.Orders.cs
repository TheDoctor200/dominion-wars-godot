using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DW.Formats;

namespace DW.Sim;

public readonly record struct Order(OrderCode Code, float A = 0, float B = 0, float C = 0, float D = 0);

public sealed partial class Ship
{
    readonly Queue<Order> orders = new();
    Order current;
    Ship? attackOrder;
    public int CurrentOrder = -1;            // OrderCode, -1 when done
    public ShipState State;
    public int GuardObject;                  // ship id, 0 = none
    /// <summary>The ship's AI. Null: orders are carried out as they come. A script must call GetOrder and DoOrder itself.</summary>
    public Action<Ship>? Script;

    public IReadOnlyCollection<Order> PendingOrders => orders;

    void ResetOrders()
    {
        orders.Clear();
        CurrentOrder = -1;
        State = ShipState.Idle;
        Target = TransportTarget = attackOrder = null;
        GuardObject = 0;
        FireRule = FireRule.AtWill;
        Tactic = Tactic.Ranged;
        AimAtSystem = AimAt.Ship;
        PursuitRange = 0;
        AttackRangeInit = BestWeaponRange;
        Path = PathMode.None;
        EndEvasion();
        TransportState = TransportState.Idle;
        DockShip = null; Ring = null; DockState = DockState.None;
        PermitExitDock = true;
        lastBeam = lastTorpedo = -1000;
    }

    /// <summary>Queues an order; the oldest of more than five is lost, 0x41cfa0.</summary>
    public void Order(OrderCode code, float a = 0, float b = 0, float c = 0, float d = 0)
    {
        if (orders.Count == 5) orders.Dequeue();
        orders.Enqueue(new Order(code, a, b, c, d));
        Raise(SimEventType.OrderGiven, value: (int)code);
    }

    public void MoveTo(Vector3 p, float scatter = 0) => Order(OrderCode.MoveTo, p.X, p.Y, p.Z, scatter);
    public void Attack(Ship target, Tactic? tactic = null) => Order(OrderCode.Attack, target.Id, tactic is { } t ? (int)t : -1);
    public void Guard(Ship ship) => Order(OrderCode.Guard, ship.Id);
    public void Dock(Ship station) => Order(OrderCode.Dock, station.Id);
    public void AllStop() => Order(OrderCode.Clear);
    public void Speed(float classUnits) => Order(OrderCode.SetSpeed, classUnits);
    public void FullImpulse() => Order(OrderCode.FullImpulse);
    public void WarpSpeed() => Order(OrderCode.Warp);
    public void Cloak(bool on) => Order(OrderCode.SetCloaking, on ? 1 : 0);
    public void Fire(FireRule rule) => Order(OrderCode.SetFireMethod, (int)rule);
    public void AlphaStrike() => Fire(FireRule.Alpha);
    public void SetTactic(Tactic t) => Order(OrderCode.SetTactic, (int)t);
    public void Aim(AimAt system) => Order(OrderCode.AimAtSystem, (int)system);
    public void SetAlert(Alert a) => Order(OrderCode.SetAlertStatus, (int)a);
    public void Shields(bool up) => Order(OrderCode.ToggleShields, up ? 1 : 0);
    public void Evade() => Order(OrderCode.GoEvasive);
    public void Sweep() => Order(OrderCode.SensorSweep);
    public void UseDevice(int index) => Order(OrderCode.UseDevice, index);
    /// <summary>Boarding: marks crew (count -1 = all) and starts the transporters.</summary>
    public void BeamOver(Ship target, CompType crew, int count = -1)
    {
        Order(OrderCode.SelectForTransport, 0, (int)crew, count);
        Order(OrderCode.SetTransportTarget, target.Id);
    }

    /// <summary>Takes the next order from the queue, 0x4812f0.</summary>
    public bool GetOrder()
    {
        if (!orders.TryDequeue(out current)) return false;
        CurrentOrder = (int)current.Code;
        return true;
    }

    /// <summary>Carries out the order GetOrder fetched, 0x4813b0.</summary>
    public void DoOrder()
    {
        var o = current;
        current = default;
        if (o.Code == OrderCode.None) return;
        if (SystemsOff && World.TickCount <= DisabledUntil && o.Code is OrderCode.Attack or OrderCode.Dock or OrderCode.MoveToFormation or OrderCode.MoveToWay or OrderCode.ToggleShields
            or OrderCode.SensorScan or OrderCode.SensorSweep or OrderCode.SetAlertStatus or OrderCode.SetCloaking or OrderCode.TorpedoesOnOff
            or OrderCode.BeamsOnOff or OrderCode.GoEvasive) { CurrentOrder = -1; return; }
        bool wasOff = SystemsOff, wakes = false;
        var ship = World.ShipById((int)o.A);
        switch (o.Code)
        {
            case OrderCode.SetSpeed: SetSpeed = o.A; groupSpeed = 0; break;
            case OrderCode.FullImpulse: SetSpeed = MaxImpulse; groupSpeed = 0; break;
            case OrderCode.Warp: SetSpeed = Class.MaxWarp; groupSpeed = 0; break;
            case OrderCode.Attack:
                wakes = true;
                Undock();
                EndEvasion();
                GuardObject = 0;
                Target = null;
                if (o.B > -1) Tactic = (Tactic)(int)o.B;
                if (ship is not { Alive: true } || ship == this) break;
                attackOrder = ship;
                Engage(ship);
                break;
            case OrderCode.Guard:
                // 0x47c770; following the guarded ship is left to the script
                if (ship == null || (ship.Sight[TeamId] & Sim.Sight.CanGuard) == 0) break;
                Undock();
                EndEvasion();
                GuardObject = ship.Id;
                attackOrder = null;
                break;
            case OrderCode.Dock:
                wakes = true;
                EndEvasion();
                ClearTactics();
                if (DockShip != null) CancelDock();
                DockShip = ship == this ? null : ship;
                if (DockShip?.FreeRing(Class.Size) is not { } ring || !Reserve(ring)) CancelDock();
                break;
            case OrderCode.MoveTo or OrderCode.MoveToFormation or OrderCode.MoveToWay:
                wakes = o.Code != OrderCode.MoveTo;
                if (DockState != DockState.None) { Undock(); break; }
                EndEvasion();
                if (SetSpeed == 0) break;
                float a = World.Scatter++ * 20;  // radians, as in the original
                World.Scatter %= 29;
                ClearTactics();
                if (DockShip != null) CancelDock();
                groupSpeed = o.Code == OrderCode.MoveToFormation ? o.D : 0;
                float scatter = groupSpeed > 0 ? 0 : o.D;
                Destination = new(o.A + MathF.Sin(a) * scatter, World.Center, o.C + MathF.Cos(a) * scatter);
                DesiredSpeed = (groupSpeed > 0 ? MathF.Min(groupSpeed, SetSpeed) : SetSpeed) * SpeedUnit;
                Path = PathMode.None;
                PlanPath();
                State = ShipState.Moving;
                break;
            case OrderCode.Clear: CancelDock(); EndEvasion(); Stop(); break;
            case OrderCode.ToggleShields:
                if (o.A == 0) LowerShields(); else if (!AmCloaked) RaiseShields();
                wakes = o.A != 0;
                break;
            case OrderCode.SetFireMethod:
                FireRule = (FireRule)(int)o.A;
                if (FireRule is FireRule.OnMark or FireRule.InSight) trigger = true;
                break;
            case OrderCode.Rotate:
                desiredYaw = o.A + Yaw;          // the half angle of the previous turn stays (0x4813b0)
                break;
            case OrderCode.SensorScan: wakes = true; break; // only selects the scanner display's subject
            case OrderCode.SensorSweep:
                if ((Sight[TeamId] & Sim.Sight.CanSweep) == 0 || Sweeping) break;
                Sweeping = wakes = true;
                sweepTicks = 0;
                Raise(SimEventType.SweepStarted);
                break;
            case OrderCode.SetTransportTarget:
                if (ship == null || ship == this || (ship.Sight[TeamId] & Sim.Sight.CanTransport) == 0
                    || World.Distance(this, ship) > MathF.Max(CurrentVisualRange, CurrentSensorRange)) break;
                TransportTarget = ship;
                wakes = true;
                BeginTransport();            // 0x495ff0
                break;
            case OrderCode.SelectForTransport:
                EndRetrieval();
                Select(this, TransportState.Sending, o);
                if (TransportState == TransportState.Sending) BeginTransport();
                break;
            case OrderCode.SelectForRetrieval:
                if (BeginRetrieval()) Select(TransportTarget!, TransportState.Retrieving, o);
                break;
            case OrderCode.CancelTransport: TransportState = TransportState.Idle; break;
            case OrderCode.DeselectForTransport:
                Select(TransportState == TransportState.Retrieving && TransportTarget != null ? TransportTarget : this, TransportState.Idle, o);
                break;
            case OrderCode.SetTactic:
                if (Tactic == (Tactic)(int)o.A) { if (Tactic != Tactic.Ranged) { Tactic = Tactic.Ranged; FireRule = FireRule.AtWill; } }
                else Tactic = (Tactic)(int)o.A;
                break;
            case OrderCode.SetPursuitRange:
                PursuitRange = o.A;
                AttackRangeInit = o.A == 0 ? BestWeaponRange : o.A;
                break;
            case OrderCode.AimAtSystem: AimAtSystem = (AimAt)(int)o.A; break;
            case OrderCode.SetAlertStatus:
                if (o.A == (int)Alert.PowerOff) { DisabledUntil = 0; PowerDown(); wasOff = false; }
                else if (SystemsOff) { PowerUp(); AlertStage = (Alert)(int)o.A; }
                else AlertStage = (Alert)(int)o.A;
                break;
            case OrderCode.SetShieldRatio:
                float sum = ShieldFore + ShieldAft;
                ShieldRatio = Math.Clamp(o.A, 0, 1);
                ShieldFore = sum * ShieldRatio; ShieldAft = sum * (1 - ShieldRatio);
                break;
            case OrderCode.SetCloaking:
                if ((Sight[TeamId] & Sim.Sight.CanCloak) == 0) break;
                if (o.A == 0) Decloak(); else StartCloak();
                wakes = AmCloaked;
                break;
            case OrderCode.TorpedoesOnOff: TorpedoesOff = o.A == 0; wakes = !TorpedoesOff; break;
            case OrderCode.BeamsOnOff: BeamsOff = o.A == 0; wakes = !BeamsOff; break;
            case OrderCode.ReinforceShields: ShieldsReinforced = o.A != 0; break;
            case OrderCode.GoEvasive: StartEvasion(); wakes = true; break;
            case OrderCode.BeginTransport: BeginTransport(); break;
            case OrderCode.UseDevice: Use((int)o.A); break;
        }
        if (wasOff && wakes && SystemsOff && World.TickCount > DisabledUntil) PowerUp();
        CurrentOrder = -1;
    }

    void Engage(Ship target)
    {
        Target = target;
        AttackRangeInit = PursuitRange > 0 ? PursuitRange : BestWeaponRange;
        Path = PathMode.None;
        SetAttackPoint(target, AttackRangeInit);
        PlanPath();
        State = ShipState.Approaching;
    }

    /// <summary>The engine counts an approach as finished just short of weapon range and may drop the target; the original's ship
    /// scripts then attack again. This does it for ships without a script.</summary>
    void KeepAttacking()
    {
        if (attackOrder is { Alive: true } t && State == ShipState.Idle && !SystemsOff && World.IsEnemy(TeamId, t.TeamId)) Engage(t);
    }

    /// <summary>0x40ac70.</summary>
    void Stop()
    {
        attackOrder = null;
        SetSpeed = 0;
        DesiredSpeed = 0;
        Target = null;
        GuardObject = 0;
        State = ShipState.Idle;
        Path = PathMode.None;
        desiredYaw = Yaw;
    }

    void ClearTactics()
    {
        attackOrder = null;
        Target = null;
        GuardObject = 0;
        if (Tactic == Tactic.Ranged) return;
        Tactic = Tactic.Ranged;
        FireRule = FireRule.AtWill;
    }

    /// <summary>Marks (or, with Idle, unmarks) crew of this team, a passenger (the Founder) or a device: 0x495800, 0x495640, 0x496180, 0x495870.</summary>
    bool Select(Ship on, TransportState mark, Order o)
    {
        if (o.A != 0)
        {
            if (on.Devices.ElementAtOrDefault((int)o.B) is not { } d) return false;
            d.Selected = mark;
            return true;
        }
        int left = o.C == 0 && mark == TransportState.Retrieving || o.C < 0 ? int.MaxValue : Math.Max(1, (int)o.C);
        bool any = false;
        foreach (var c in on.Components)
        {
            if (left == 0) break;
            if (!c.Def.IsCrew && c.Def.Type != CompType.Passenger || c.Def.IsCrew && (on == this ? c.Team != TeamId : !MayFetch(c)) || (int)c.Def.Type != (int)o.B || (c.Selected == TransportState.Idle) == (mark == TransportState.Idle)) continue;
            c.Selected = mark;
            any = true;
            left--;
        }
        return any;
    }

    /// <summary>0x484fe0. Bombs used at home are armed on the ship itself.</summary>
    void Use(int index)
    {
        if (Devices.ElementAtOrDefault(index) is not { } d) return;
        if (IsBomb(d.Def.Type)) { d.Fuse = (int)(d.Def.FuseSeconds * 60); Raise(SimEventType.DevicePlanted, this, d.Fuse, d); return; }
        if (!Apply(d.Def)) return;
        Detach(d);
        Raise(SimEventType.DeviceUsed, c: d);
    }

    /// <summary>In the same space: both at warp or both not; a pursuer sees its target while changing over, 0x499800.</summary>
    internal bool SameSpace(Ship t) => AtWarp == t.AtWarp || Target == t && (t.AtWarp ? EnteringWarp : LeavingWarp);
}
