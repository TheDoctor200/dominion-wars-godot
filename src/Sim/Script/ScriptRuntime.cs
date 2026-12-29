using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;

namespace DW.Sim.Script;

/// <summary>Message of RADIO / LISTEN; 16 bit values as in the original.</summary>
public readonly record struct ScriptMessage(short From, short Type, short Value1, short Value2, short Value3);

/// <summary>Entry of a team's contact list. Type CT_*: 0 ship seen, 2 energy, 3 warp, 4 sweep, 6 none.</summary>
public readonly record struct ScriptContact(int Object, int Type, int Target);

/// <summary>Random numbers of the scripts, ds9dw.exe 0x476d40 / 0x476d80.</summary>
public sealed class ScriptRandom(uint seed)
{
    uint _x = seed;
    internal uint State => _x;

    /// <summary>Evenly distributed 0..n-1.</summary>
    public int Next(int n)
    {
        if ((uint)n < 2) return 0;
        uint mask = (uint)n, r;
        for (uint m = mask; m != 0; mask |= m) m >>= 1;
        do
        {
            _x = _x * 0x4471 + 1;
            r = _x >> 8 & mask & 0xffff;
        } while (r >= n);
        return (int)r;
    }

    /// <summary>0x476e30: 0 to below 1 in steps of 1/65536.</summary>
    public float NextSingle() => ((_x = _x * 0x4471 + 1) >> 8 & 0xffff) / 65536f;
}

/// <summary>
/// The mission script and the brains of all ships: loading, scheduling, shared memory and intrinsics (handler 0x410530).
/// Order per game tick (0x4020f0): player orders, visibility, <see cref="UpdateContacts"/>, <see cref="TickMission"/>, then per
/// ship <see cref="TickShip"/> followed by its physics and autopilot.
/// </summary>
public sealed class ScriptRuntime(IScriptHost host, IReadOnlyDictionary<string, Pod> pods, uint seed)
{
    public const int MissionBudget = 75, ShipBudget = 200, SyscallCost = 20, MaxContacts = 81;
    const float Deg = 57.2957795f, MapCentre = 500000;

    sealed class Ship(ScriptInstance vm)
    {
        public ScriptInstance Vm = vm;
        public int Target = -1; // +0x434
        public readonly Queue<ScriptMessage> Messages = new();
    }

    readonly Dictionary<int, Ship> _ships = [];
    readonly List<ScriptContact>[] _contacts = [.. Enumerable.Range(0, 8).Select(_ => new List<ScriptContact>())];

    public ScriptRandom Random { get; } = new(seed);
    public ScriptInstance? Mission { get; private set; }
    /// <summary>Result of the last run that failed, for logging. The engine only restarts the brain or stops the mission.</summary>
    public string? LastError { get; private set; }

    public ScriptInstance? Brain(int ship) => _ships.TryGetValue(ship, out var s) ? s.Vm : null;
    public ScriptCells Cells(int ship) => new(_ships[ship].Vm.Cells);
    public IReadOnlyList<ScriptContact> Contacts(int team) => _contacts[team];

    static string FileName(string name) => name.Contains('.') ? name : name + ".pod";

    /// <summary>0x45a9a0: [MISSION NAME] of the layout. False when the script does not exist (default.lay); the mission then has none.</summary>
    public bool LoadMission(string name)
    {
        Mission = pods.TryGetValue(FileName(name), out var pod) ? new ScriptInstance(pod) : null;
        return Mission != null;
    }

    /// <summary>
    /// 0x413100: gives the ship a fresh brain; unknown names become "psb", which is also the brain of player ships.
    /// Also used on capture (0x424db0, not for bases: name of the capturing ship's brain) and when a player leaves ("fight").
    /// Call <see cref="Start"/> or <see cref="InitShip"/> afterwards.
    /// </summary>
    public void AttachBrain(int ship, string name)
    {
        var vm = new ScriptInstance(pods.TryGetValue(FileName(name), out var pod) ? pod : pods["psb.pod"]);
        if (_ships.TryGetValue(ship, out var s)) s.Vm = vm;
        else _ships[ship] = new Ship(vm);
    }

    public void RemoveBrain(int ship) => _ships.Remove(ship);

    /// <summary>0x414b40, once after loading the layout.</summary>
    public void Start()
    {
        foreach (int id in _ships.Keys) InitShip(id);
    }

    /// <summary>0x414ae0: engine-set cells of a fresh brain.</summary>
    public void InitShip(int ship)
    {
        var c = _ships[ship].Vm.Cells;
        WriteTeams(c);
        c[Cell.AimAtSystem] = 0;
        c[Cell.PursuitRange] = 0;
        c[Cell.MaxImpulseSpd] = host.GetShip(ship).MaxImpulse;
        if (host.TryGetObject(ship, out var o) && (o.State & ObjectState.Hidden) != 0) c[Cell.ShipStatus] = 2;
        var traits = host.CaptainTraits(ship);
        for (int i = 0; i < 10; i++) c[Cell.CaptainTraits + i] = traits[i];
    }

    /// <summary>0x486720: the ship came back into the game.</summary>
    public void Respawn(int ship)
    {
        _ships[ship].Vm.Reset();
        InitShip(ship);
    }

    /// <summary>0x414a20: after ships were created or changed team, brains get the new lists. The mission reads them every tick.</summary>
    public void TeamsChanged()
    {
        foreach (var s in _ships.Values) WriteTeams(s.Vm.Cells);
    }

    void WriteTeams(float[] c)
    {
        var size = new int[8];
        c.AsSpan(Cell.TeamIds, 8 * 32).Fill(-1);
        foreach (int id in host.Objects)
            if (host.TryGetObject(id, out var o) && o.Class == ObjectClass.Ship && size[o.Team] < 32)
                c[Cell.TeamIds + o.Team * 32 + size[o.Team]++] = id;
        for (int t = 0; t < 8; t++)
        {
            c[Cell.TeamSize + t] = size[t];
            for (int e = 0; e < 8; e++) c[Cell.TeamSides + t * 8 + e] = host.IsEnemy(t, e) ? 1 : 0;
        }
    }

    /// <summary>0x414500: rebuilds the contact list of every team; at most 256 each.</summary>
    public void UpdateContacts()
    {
        foreach (var list in _contacts) list.Clear();
        foreach (int id in host.Objects)
        {
            if (!host.TryGetObject(id, out var o) || o.State == 0 || (o.State & ObjectState.Removed) != 0
                || o.Class is not (ObjectClass.Ship or ObjectClass.Planet)) continue;
            for (int team = 0; team < 8; team++)
            {
                var v = host.GetVisibility(team, id);
                int type;
                if (o.Class == ObjectClass.Planet)
                {
                    if ((v & Visibility.Charted) != 0) type = 6;
                    else if ((v & Visibility.Energy) != 0) type = 2;
                    else continue;
                }
                else if (Gone(o) || !host.IsEnemy(o.Team, team)) type = 6;
                else if ((v & (Visibility.Visual | Visibility.Visual2)) != 0) type = 0;
                else if ((v & Visibility.Sweep) != 0) type = 4;
                else if ((v & Visibility.Warp) != 0) type = 3;
                else type = (v & Visibility.Energy) != 0 ? 2 : 6;
                if (_contacts[team].Count < 256)
                    _contacts[team].Add(new ScriptContact(id, type, type == 0 && _ships.TryGetValue(id, out var s) ? (int)s.Vm.Cells[Cell.TargetId] : -1));
            }
        }
    }

    static bool Gone(in ScriptObject o) => (o.State & (ObjectState.DeadMask | ObjectState.Hidden)) != 0;

    /// <summary>0x45aa50. An error ends the script for good.</summary>
    public void TickMission()
    {
        if (Mission is not { } vm) return;
        RefreshCommon(vm.Cells);
        WriteTeams(vm.Cells);
        if (vm.Halted) return;
        if (Run(vm, MissionBudget, n => Call(n, vm.Cells, -1, null)) < 0) vm.Halted = true;
    }

    /// <summary>
    /// Script part of 0x480a60. Runs when the ship is alive and hidden, or operational and not disabled; a quarter of the
    /// instructions without bridge crew. An error restarts the brain with initial memory.
    /// </summary>
    public void TickShip(int ship)
    {
        if (!_ships.TryGetValue(ship, out var s) || !host.TryGetObject(ship, out var o) || (o.State & ObjectState.DeadMask) != 0) return;
        var d = host.GetShip(ship);
        if ((o.State & ObjectState.Hidden) == 0 && ((host.GetVisibility(o.Team, ship) & Visibility.Operational) == 0 || d.DisabledTicks != 0)) return;
        var c = s.Vm.Cells;
        RefreshShip(c, ship, o, d);
        if (Run(s.Vm, d.BridgeCrewed ? ShipBudget : ShipBudget / 4, n => Call(n, c, ship, s)) < 0) s.Vm.Reset();
    }

    int Run(ScriptInstance vm, int budget, Func<int, int> syscall)
    {
        var r = ScriptVm.Run(vm, budget, syscall);
        if (r < 0) LastError = $"{r} in {vm.Pod.FunctionAt(vm.Pc)}, line {vm.Pod.Lines[Math.Clamp(vm.Pc - 1, 0, vm.Pod.Lines.Length - 1)]}";
        return (int)r;
    }

    void RefreshCommon(float[] c) // 0x412f00
    {
        c[Cell.StarDate] = c[Cell.GameTime] = host.Tick;
        c[Cell.NumPlayerControl] = host.PlayerControlledShips;
    }

    void RefreshShip(float[] c, int id, in ScriptObject o, in ScriptShip d) // 0x412f50
    {
        RefreshCommon(c);
        c[Cell.TeamId] = o.Team;
        c[Cell.ShipId] = id;
        c[Cell.AmDockingWithShipId] = d.DockingWith;
        c[Cell.AmCloaked] = d.Cloak;
        c[Cell.MaxWorkingWeaponRange] = d.MaxWeaponRange;
        c[Cell.BestWeaponRange] = d.BestWeaponRange;
        c[Cell.CurrentVisualRange] = d.VisualRange;
        c[Cell.CurrentSensorRange] = d.SensorRange;
        c[Cell.Yaw] = o.Heading;
        c[Cell.ShieldsLevel] = (d.ShieldAft + d.ShieldFore) / d.ShieldMax * 100; // NaN without shields, as in the original
        c[Cell.HullIntegrity] = d.Hull / d.HullMax * 100;
        (c[Cell.ShipX], c[Cell.ShipX + 1], c[Cell.ShipX + 2]) = (o.X, o.Y, o.Z);
        (c[Cell.ShipXVel], c[Cell.ShipXVel + 1], c[Cell.ShipXVel + 2]) = (d.VelocityX, d.VelocityY, d.VelocityZ);
        c[Cell.AbsoluteSpeed] = d.AbsoluteSpeed;
        c[Cell.FacingSpeed] = d.FacingSpeed;
        c[Cell.ShieldActiveStat] = d.ShieldsUp ? 1 : 0;
        c[Cell.BrakeActiveStat] = d.Brake;
        c[Cell.TimeLastHit] = d.TimeLastHit;
        c[Cell.LastHitBy] = d.LastHitBy;
    }

    /// <summary>RADIO 7 (0x481090): queue of 10 per ship, the oldest message is dropped. Also for the simulation itself.</summary>
    public void Send(int to, ScriptMessage m)
    {
        if (!_ships.TryGetValue(to, out var s)) return;
        if (s.Messages.Count == 10) s.Messages.Dequeue();
        s.Messages.Enqueue(m);
    }

    // ---------------------------------------------------------------- intrinsics

    /// <returns>Cost in instructions; -1 = powered-off ship, call skipped and tick over.</returns>
    int Call(int n, float[] c, int ship, Ship? self)
    {
        bool off = false, targetFound = false;
        if (self != null)
        {
            CheckTarget(c, ship, self);
            var d = host.GetShip(ship);
            off = d.Alert == 3;
            if (off && d.PowerLocked && n is 3 or 37 or 38 or 47 or 63 or 68 or 70 or 77) return -1;
        }
        else if (IsShipOnly(n))
            throw new InvalidOperationException($"intrinsic {n} in a mission script"); // the original would crash

        if (!Execute(n, c, ship, self, ref targetFound)) return 0;

        // these orders wake a ship that is still powered off (0x412b95)
        if (off && host.GetShip(ship) is { Alert: 3 } now && !now.PowerLocked && n switch
            {
                3 => now.ShieldsUp, 37 or 38 or 47 => true, 68 => now.SweepActive, 70 => targetFound,
                77 => now.Cloak != 0, 89 => c[Cell.ReturnVal] != 0, _ => false,
            })
        {
            c[Cell.AlertStage] = 0;
            host.PowerUp(ship);
        }
        return SyscallCost;
    }

    static bool IsShipOnly(int n) => n is 3 or 7 or 8 or 9 or 21 or 29 or 30 or 37 or 38 or 46 or 47 or 51 or 54 or 57 or 62 or 63 or 68 or 70 or 72 or 80 or 85 or 99;

    /// <summary>Start of 0x410530: the target is looked up again at every intrinsic.</summary>
    void CheckTarget(float[] c, int ship, Ship self)
    {
        int id = (int)c[Cell.TargetId], found = -1;
        if (id >= 0 && Find(id, out var t) && !Gone(t))
        {
            if (host.TryGetObject(ship, out var me) && (host.GetVisibility(me.Team, id) & Visibility.Targetable) != 0) found = id;
            else // 0x481380
            {
                c[Cell.TargetId] = -1;
                c[Cell.State] = 1;
                c[Cell.CurrentOrder] = -1;
                host.StopShip(ship);
            }
        }
        if (found == self.Target) return;
        self.Target = found;
        host.SetTarget(ship, found);
    }

    bool Find(int id, out ScriptObject o)
    {
        o = default;
        return id is >= 0 and <= 2000 && host.TryGetObject(id, out o);
    }

    bool FindShip(int id, out ScriptObject o) => Find(id, out o) && o.Class == ObjectClass.Ship;

    /// <summary>False when the call costs nothing (failed NEW_MARKER). ReturnVal stays unchanged where the original does not write it.</summary>
    bool Execute(int n, float[] c, int ship, Ship? self, ref bool targetFound)
    {
        float p1 = c[Cell.Param1], p2 = c[Cell.Param1 + 1], p3 = c[Cell.Param1 + 2], p4 = c[Cell.Param1 + 3], p5 = c[Cell.Param1 + 4], p6 = c[Cell.Param1 + 5];
        int i1 = (int)p1, i2 = (int)p2, i3 = (int)p3, i4 = (int)p4, i5 = (int)p5, i6 = (int)p6;
        ref float ret = ref c[Cell.ReturnVal];
        ScriptObject a, b;

        switch (n)
        {
            // ----- arithmetic
            case 10: ret = Random.Next(i1); break; // RANDOM 0x4109b4
            case 17: ret = MathF.Sqrt((p1 - p4) * (p1 - p4) + (p2 - p5) * (p2 - p5) + (p3 - p6) * (p3 - p6)); break; // DISTANCE 0x4107b3
            case 18: ret = MathF.Sqrt(p1); break; // SQRT
            case 61: ret = MathF.Atan(p1) * Deg; break; // ATAN 0x41080d
            case 65: ret = i2 == 0 ? p1 : i1 % i2; break; // GET_MOD 0x4109e5
            case 69: ret = i1; break; // GET_INTEGER
            case 59: // GET_PT_OFFSET_FROM_PT 0x411c0e
                (c[Cell.OutputX], c[Cell.OutputZ]) = Offset(c[Cell.InputX], c[Cell.InputZ], c[Cell.ParamAngle], c[Cell.ParamDist]);
                ret = 1;
                break;

            // ----- messages
            case 7: Send(i1, new((short)ship, (short)i2, (short)i3, (short)i4, (short)i5)); break; // RADIO 0x4108e4
            case 8: // RADIOTEAM 0x41088d: every living ship that does not have the team as enemy, except the sender
                foreach (int id in host.Objects)
                    if (id != ship && FindShip(id, out a) && a.State != 0 && ((int)a.State & 0x60000) == 0 && !host.IsEnemy(a.Team, i1))
                        Send(id, new((short)ship, (short)i2, (short)i3, (short)i4, (short)i5));
                break;
            case 9: // LISTEN 0x41093b
                ret = 0;
                if (self!.Messages.TryDequeue(out var m))
                {
                    c[Cell.RecvMessageType] = m.Type;
                    c[Cell.RecvMessageFrom] = m.From;
                    c[Cell.RecvMessageVal1] = m.Value1;
                    c[Cell.RecvMessageVal1 + 1] = m.Value2;
                    c[Cell.RecvMessageVal1 + 2] = m.Value3;
                    ret = 1;
                }
                break;

            // ----- questions about objects
            case 39: // GET_STATUS 0x4112af
                ret = i1 <= 0 || !Find(i1, out a) || (a.State & ObjectState.DeadMask) != 0 ? -4
                    : a.Class == ObjectClass.Ship ? Brain(i1)?.Cells[Cell.ShipStatus] ?? 0
                    : (a.State & ObjectState.Hidden) != 0 ? 2 : 0;
                break;
            case 40: ret = FindShip(i1, out a) && FindShip(i2, out b) ? Flat(a.X - b.X, a.Z - b.Z) : 0; break; // GET_OBJ_TO_OBJ_DIST 0x411506
            case 42: ret = FindShip(i1, out _) ? host.GetShip(i1).BattleValue : 0; break; // GET_BATTLE_VAL 0x411649
            case 43: ret = FindShip(i1, out a) && FindShip(i2, out b) ? RelativeBearing(a, b.X, b.Z) : 360; break; // GET_OBJ_ANGLE_TO_OBJ 0x41157b
            case 44: ret = FindShip(i1, out a) ? RelativeBearing(a, p2, p3) : 360; break; // GET_OBJ_ANGLE_TO_PT 0x4115d2
            case 48: // GET_COORD 0x4116e5
                ret = Find(i1, out a) ? 1 : 0;
                (c[Cell.Param1 + 4], c[Cell.Param1 + 5]) = ret == 1 ? (a.X, a.Z) : (-99999, -99999);
                break;
            case 58: // GET_OBJ_INFO 0x411760
                if (!Find(i1, out a) || a.State == 0) { ret = 0; break; }
                float shield = 0;
                if (a.Class == ObjectClass.Ship && host.GetShip(i1) is { ShieldMax: not 0 } d) shield = MathF.Max(d.ShieldFore, d.ShieldAft) / d.ShieldMax;
                (c[Cell.Param1 + 1], c[Cell.Param1 + 2], c[Cell.Param1 + 3]) = (shield, a.ScreenX, a.ScreenY);
                (c[Cell.Param1 + 4], c[Cell.Param1 + 5]) = (a.X, a.Z);
                ret = (int)a.Size;
                break;
            case 66: ret = FindShip(i1, out _) && Brain(i1) is { } brain ? (int)brain.Cells[Cell.TargetId] : -1; break; // GET_TARGET 0x410a58
            case 71: ret = Find(i1, out a) ? a.Class is ObjectClass.Ship or ObjectClass.Planet ? host.CrewCount(i1, i2, i3) : 0 : -1; break; // GET_CREW_COUNT
            case 81: // GET_SHIP_SPEED 0x411b82
                if (!FindShip(i1, out _)) { ret = -1; break; }
                ret = host.ShipSpeed(i1, out c[Cell.Param1 + 1], out c[Cell.Param1 + 2], out bool warp);
                c[Cell.Param1 + 3] = warp ? 1 : 0;
                break;
            case 93: ret = Find(i1, out a) && a.Class == ObjectClass.Planet ? a.Team : -2; break; // GET_PLANET_TEAM 0x41262f
            case 95: ret = Find(i1, out a) && a.Class is ObjectClass.Ship or ObjectClass.Planet ? host.ComponentCount(i1, i2 == 1, i3) : 0; break; // GET_COMPONENT_COUNT
            case 96: ret = Find(i1, out a) && a.Class is ObjectClass.Ship or ObjectClass.Planet ? a.Team : -1; break; // GET_OBJECT_TEAM 0x412667
            case 98: ret = FindShip(i1, out _) ? host.WeaponValue(i1) : 0; break; // GET_BATTLEVALUE; 0 for no ship, the original reads address 0x2b0
            case 100: ret = p1 >= 0 && Find(i1, out a) ? Category(a.Type) : -1; break; // GET_OBJCATEGORY 0x41285c
            case 106: ret = FindWithComponent(i1); break; // FIND_OBJECT_WITH_COMP 0x41297b
            case 112: // GET_NTH_TEAM_OBJECT 0x4126d6
                ret = -1;
                foreach (int id in host.Objects)
                    if (Find(id, out a) && a.Class is ObjectClass.Ship or ObjectClass.Planet && a.Team == i2 && --i1 == 0) { ret = id; break; }
                break;

            // ----- contacts
            case 72: SortContacts(c, ship, p1, i2 == 1, p3, p4); break; // RANGE_SORT_MY_CONTACTS 0x411686
            case 46: ret = ContactInfo(c, ship, i1); break; // GET_CONTACT_INFO 0x4116b9

            // ----- calling ship
            case 3: SetShields(ship, p1 != 0); break; // SHIELD 0x41065a
            case 85: // ADJUST_SHIELDS 0x4106a5
                SetShields(ship, i1 != 0);
                if (i2 == 1) host.SplitShields(ship, 0.5f);
                else if (i3 == 1) host.SplitShields(ship, 0.75f);
                else if (i3 == 2) host.SplitShields(ship, 0.25f);
                if (i4 == 1) host.ReinforceShields(ship);
                break;
            case 21: host.SelfDestruct(ship); break;
            case 29: ret = host.NextOrder(ship); break;
            case 30: host.DoOrder(ship); break;
            case 38: // ATTACK_INIT 0x411051
                if (self!.Target < 0) c[Cell.TargetId] = -1;
                else host.AttackInit(ship, self.Target, c[Cell.AttackRangeInit], c[Cell.AttackSpeed]);
                break;
            case 47: // MOVE_TO_OFFBORE_PT 0x411165, goes on as MOVE_TO_COORD
                if (!FindShip(i1, out a)) { ret = 0; break; }
                (c[Cell.TargetX], c[Cell.TargetX + 2]) = Offset(a.X, a.Z, p2 + a.Heading, p3);
                goto case 37;
            case 37: // MOVE_TO_COORD 0x411204
                float speed = c[Cell.GetToSpeed];
                ret = speed == 0 ? 0 : 1;
                if (speed == 0) break;
                float impulse = host.GetShip(ship).MaxImpulse;
                host.MoveTo(ship, c[Cell.TargetX], c[Cell.TargetX + 2],
                    speed == 6900 ? impulse : speed == 6901 ? host.WarpSpeed(ship) : MathF.Min(speed, impulse));
                break;
            case 51: if (c[Cell.FireRule] is > -1 and < 5) host.SetFireRule(ship, (int)c[Cell.FireRule]); break;
            case 54: c[Cell.State] = 1; host.Halt(ship); break;
            case 57: ret = host.ForeWeaponsReady(ship) ? 1 : 0; break;
            case 62: ret = host.GetShip(ship).Alert; break;
            case 63: // SET_ALERT_STATUS 0x411c7e: only switching the power off or on does something
                bool isOff = host.GetShip(ship).Alert == 3, wantOff = (int)c[Cell.AlertStage] == 3;
                if (isOff && !wantOff) host.SetAlert(ship, (int)c[Cell.AlertStage]);
                else if (!isOff && wantOff) host.PowerDown(ship);
                break;
            case 68: // SENSOR_SWEEP 0x411e0f
                host.TryGetObject(ship, out a);
                ret = (host.GetVisibility(a.Team, ship) & Visibility.CanSweep) != 0 ? 1 : 0;
                if (ret == 1) host.SensorSweep(ship);
                break;
            case 70: // TRANSPORT_TO 0x411e40
            case 99: // TRANSPORT_FROM 0x411efa
                targetFound = Find(i2, out _);
                if (!targetFound) { host.CancelTransport(ship); ret = 0; }
                else ret = (n == 70 ? host.TransportTo(ship, i2, i1, i3) : host.TransportFrom(ship, i2, i1, i3)) ? 1 : 0;
                break;
            case 80: host.Mark(ship); break;

            // ----- changes to objects by id
            case 52: if (FindShip(i1, out _)) host.DamageShip(i1, i2, p3); break;
            case 67: // SET_STATUS 0x41133a
                if (i1 <= 0 || !Find(i1, out a) || (a.State & ObjectState.DeadMask) != 0) { ret = -4; break; }
                if (a.Class == ObjectClass.Ship && Brain(i1) is { } other) other.Cells[Cell.ShipStatus] = i2;
                host.SetHidden(i1, i2 is 2 or -2);
                ret = i2;
                break;
            case 73: // HIDE_OBJECT 0x4113d5
                ret = Changeable(i1) ? 1 : 0;
                if (ret == 1) host.SetHidden(i1, i2 != 0);
                break;
            case 74: // MOVE_OBJECT 0x41146b
                ret = Changeable(i1) ? 1 : 0;
                if (ret == 1) host.MoveObject(i1, p2, p3, p4);
                break;
            case 76: // REMOVE_COMPONENT_ON_SHIP 0x4121b0
                if (FindShip(i1, out a)) host.RemoveComponent(i1, i2, i4 == 1, i3, i5 is >= 0 and < 8 ? i5 : a.Team);
                break;
            case 82: if (Find(i1, out _)) host.AddComponent(i1, i2, i3 == 1, i4, i5, i6 != 0); break; // ADD_COMPONENT_TO_OBJECT 0x4122a5
            case 77: ret = FindShip(i1, out _) && host.Cloak(i1) ? 1 : 0; break;
            case 78: ret = FindShip(i1, out _) && host.Decloak(i1) ? 1 : 0; break;
            case 83: ret = FindShip(i1, out _) && host.HasLineOfFire(i1) ? 1 : 0; break;
            case 89: ret = FindShip(i1, out _) && host.Dock(i1, i2) ? 1 : 0; break;
            case 90: ret = FindShip(i1, out a) && !Gone(a) ? host.DockStatus(i1) : 0; break;
            case 86: // NEW_MARKER 0x411ce0
                if (host.NewMarker(i1, i2, i3, i4) is not { } marker) return false;
                ret = marker;
                break;
            case 87: if (Find(i1, out a) && a.Class == ObjectClass.Marker) host.ChangeMarker(i1, i2); break;
            case 94: ret = host.SpawnMinefield(p1, p2, p3, i4, i5, i6); break;

            // ----- mission and user interface
            case 28: host.Print(p1, i2, i3); break;
            case 50: host.PlayAudio([i1, i2, i3, i4, i5, i6]); break;
            case 110: host.PlayRandomAudio([i1, i2, i3, i4, i5, i6]); break;
            case 53: if (i1 is > 0 and < 4) host.SetMissionStatus(i1); break;
            case 55: if (i1 is >= 0 and < 10) host.SetObjective(i1, i2, i3, i4, i5); break;
            case 56: host.DisplayMessage(i1, i2, i3, i4); break;
            case 92: host.DisplayTime(i1 == 1 ? i2 : null); break;
            case 97: host.SetRespawnOptions(i1, p2 != 0); break;
            case 114: host.SetSelfDestructOptions(i1, p2 != 0); break;
            case 115: host.SetCombatSpeedup(p1 != 0); break;
            case 101: host.ActivateScore(); break;
            case 102: host.SetScore(i1, i2); break;
            case 107: ret = i1 is >= 0 and < 8 ? host.PlayerKills(i1) : -1; break;
            case 108: ret = host.VictoryPoints; break;
            case 109: ret = host.PlayerStatus(i1); break;
            case 113: ret = host.LocalTeam; break;

            // in the table of the exe but in no POD: 2, 4, 13, 14, 22-27, 34, 35, 64, 75, 79, 88, 91, 111, 116 (docs/SCRIPTS.md);
            // all others are empty there as well
            default: throw new NotSupportedException($"intrinsic {n}");
        }
        return true;
    }

    void SetShields(int ship, bool up)
    {
        if (!up || host.GetShip(ship).Cloak == 0) host.SetShields(ship, up);
    }

    bool Changeable(int id) => Find(id, out var o) && o.State != 0 && ((int)o.State & 0x60008) == 0;

    static float Flat(float dx, float dz) => MathF.Sqrt(dx * dx + dz * dz);

    /// <summary>0x40be60: -180..180, positive = right of the ship's heading. Heading 0 looks along +Z, 90 along +X.</summary>
    static float RelativeBearing(in ScriptObject o, float x, float z)
    {
        double bearing = 90.0 - Math.Atan2(z - o.Z, x - o.X) * Deg;
        if (bearing < 0) bearing += 360;
        double left = o.Heading - bearing;
        if (left > 0) return (float)(left < 180 ? -left : 360 - left);
        return (float)(-left >= 180 ? -left - 360 : -left);
    }

    /// <summary>Point at a bearing and distance, pulled back onto the map circle (0x426d10).</summary>
    (float, float) Offset(float x, float z, float angle, float distance)
    {
        double r = (90.0 - angle) / Deg;
        float dx = (float)(Math.Cos(r) * distance) + x - MapCentre, dz = (float)(Math.Sin(r) * distance) + z - MapCentre;
        float d = Flat(dx, dz);
        if (d > host.MapRadius) { dx *= host.MapRadius / d; dz *= host.MapRadius / d; }
        return (dx + MapCentre, dz + MapCentre);
    }

    /// <summary>Jump table 0x412e54: 0 ship, 1 star base, 2 space dock, 3 orbital weapon platform, 4 sensor array.</summary>
    static int Category(int type) => type switch
    {
        0x16 or 0x35 => 1,
        0x2d or 0x36 => 2,
        0x2b or 0x2c or 0x2e => 3,
        >= 0x37 and <= 0x39 => 4,
        >= 0x12 and <= 0x15 or >= 0x17 and <= 0x20 or >= 0x22 and <= 0x2a or >= 0x2f and <= 0x34 or >= 0x3a and <= 0x43 => 0,
        _ => -1,
    };

    int FindWithComponent(int index)
    {
        int ship = -1, planet = -1; // the last one wins, ships before planets
        foreach (int id in host.Objects)
            if (Find(id, out var o) && o.Class is ObjectClass.Ship or ObjectClass.Planet && host.ComponentCount(id, true, index) != 0)
                if (o.Class == ObjectClass.Ship) ship = id; else planet = id;
        return ship != -1 ? ship : planet;
    }

    void SortContacts(float[] c, int ship, float range, bool fromPoint, float x, float z) // 0x4146b0
    {
        if (!host.TryGetObject(ship, out var me)) return;
        if (!fromPoint) (x, z) = (me.X, me.Z);
        var found = new List<(float Range, int Index)>();
        var list = _contacts[me.Team];
        for (int i = 0; i < list.Count && found.Count < MaxContacts; i++)
        {
            if (list[i].Type == 6 || !host.TryGetObject(list[i].Object, out var o) || !CanEngage(ship, me, list[i].Object, o)) continue;
            float d = Flat(o.X - x, o.Z - z);
            if (d <= range) found.Add((d, i));
        }
        int n = 0;
        foreach (var f in found.OrderBy(f => f.Range)) c[Cell.ContactOrder + n++] = f.Index; // stable like the original's insertion sort
        c[Cell.ContactedNum] = n;
    }

    /// <summary>0x499800 with the retail option word 0x4eb8b4 = 0x27f. Flag 2 = at warp, 4 = entering, 8 = leaving it (0x499870).</summary>
    bool CanEngage(int ship, in ScriptObject me, int id, in ScriptObject o)
    {
        if (o.Class == ObjectClass.Planet || ((o.Flags ^ me.Flags) & 2) == 0) return true;
        return _ships[ship].Target == id && (me.Flags & ((o.Flags & 2) != 0 ? 4 : 8)) != 0;
    }

    float ContactInfo(float[] c, int ship, int index) // 0x4148b0
    {
        if (!host.TryGetObject(ship, out var me)) return -1;
        var list = _contacts[me.Team];
        // a stale index reads old memory in the original
        if ((uint)index >= list.Count) { c[Cell.ContactType] = 6; return -1; }
        c[Cell.ContactType] = list[index].Type;
        int n = Math.Clamp((int)c[Cell.ContactedNum], 0, Math.Min(MaxContacts, list.Count));
        if (c.AsSpan(Cell.ContactOrder, n).IndexOf(index) < 0) return -1;
        c[Cell.ContactId] = list[index].Object;
        c[Cell.ContactTargetId] = list[index].Target;
        host.TryGetObject(list[index].Object, out var o);
        c[Cell.ContactRange] = Flat(o.X - me.X, o.Z - me.Z);
        return index;
    }
}
