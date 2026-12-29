using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DW.Formats;
using DW.Sim.Script;

static class ScriptTests
{
    /// <summary>Toy world: objects of a layout, straight flight, everything within 40 km is seen, weapons do nothing.</summary>
    sealed class StubHost(MissionLayout map) : IScriptHost
    {
        public sealed class Thing
        {
            public ScriptObject O;
            public int Alert = 0, Target = -1, FireRule = -1;
            public float GoalX, GoalZ, Speed;
            public bool Shields = true;
            public int Cloak, Crew = 5;
        }

        public readonly Dictionary<int, Thing> Things = [];
        public readonly List<string> Log = [];
        readonly List<int> _ids = [];
        public int Tick { get; set; }
        public int MissionStatus;
        public ScriptRuntime? Runtime;

        public void Add(MissionLayout.Item o)
        {
            var c = o switch { MissionLayout.Ship => ObjectClass.Ship, MissionLayout.Planet => ObjectClass.Planet, MissionLayout.Marker => ObjectClass.Marker, _ => ObjectClass.Light };
            if (!Things.ContainsKey(o.Id)) _ids.Add(o.Id);
            Things[o.Id] = new Thing { O = new ScriptObject(c, (ObjectState)o.State, 0, o is MissionLayout.Ship s ? s.Team : 10, o.Type, o.X, o.Y, o.Z, o.RotationY, o.Size) };
        }

        public void Move()
        {
            foreach (var t in Things.Values)
            {
                float dx = t.GoalX - t.O.X, dz = t.GoalZ - t.O.Z, d = MathF.Sqrt(dx * dx + dz * dz);
                if (t.Speed == 0 || d < 1) continue;
                float k = MathF.Min(1, t.Speed / d);
                t.O = t.O with { X = t.O.X + dx * k, Z = t.O.Z + dz * k, Heading = (float)((90 - Math.Atan2(dz, dx) * 180 / Math.PI + 360) % 360) };
            }
        }

        public int PlayerControlledShips => Things.Values.Count(t => t.O.Class == ObjectClass.Ship && t.O.Team == 0 && (t.O.State & ObjectState.DeadMask) == 0);
        public int LocalTeam => 0;
        public float MapRadius => map.Radius;
        public IReadOnlyList<int> Objects => _ids;
        public bool TryGetObject(int id, out ScriptObject o)
        {
            bool ok = Things.TryGetValue(id, out var t);
            o = ok ? t!.O : default;
            return ok;
        }
        public ScriptShip GetShip(int id)
        {
            var t = Things[id];
            return new ScriptShip
            {
                ShieldFore = 50, ShieldAft = 50, ShieldMax = 100, Hull = 100, HullMax = 100, ShieldsUp = t.Shields, Cloak = t.Cloak, LastHitBy = 0,
                MaxWeaponRange = 15000, BestWeaponRange = 10000, VisualRange = 20000, SensorRange = 40000, MaxImpulse = 10, BattleValue = 100,
                Alert = t.Alert, BridgeCrewed = true, AbsoluteSpeed = t.Speed, FacingSpeed = t.Speed,
            };
        }
        public Visibility GetVisibility(int team, int id)
        {
            var o = Things[id].O;
            if (o.Class == ObjectClass.Ship && o.Team == team) return Visibility.Visual | Visibility.Targetable | Visibility.Operational | Visibility.CanSweep;
            bool seen = Things.Values.Any(t => t.O.Class == ObjectClass.Ship && t.O.Team == team && MathF.Abs(t.O.X - o.X) < 40000 && MathF.Abs(t.O.Z - o.Z) < 40000);
            return seen ? Visibility.Visual | Visibility.Targetable : Visibility.None;
        }
        public bool IsEnemy(int team, int other) => team < map.Teams.Length && other < map.Teams.Length && team >= 0 && other >= 0 && map.Teams[team].EnemyOf[other];
        public IReadOnlyList<float> CaptainTraits(int ship) => new float[10];
        public void SetTarget(int ship, int target) => Things[ship].Target = target;
        public void StopShip(int ship) => Things[ship].Speed = 0;
        public void PowerUp(int ship) => Things[ship].Alert = 0;
        public void SetShields(int ship, bool up) => Things[ship].Shields = up;
        public void SplitShields(int ship, float foreShare) { }
        public void ReinforceShields(int ship) { }
        public void SelfDestruct(int ship) { Log.Add($"{Tick} self destruct {ship}"); Kill(ship); }
        public void MoveTo(int ship, float x, float z, float speed)
        {
            Check.That(float.IsFinite(x) && float.IsFinite(z) && MathF.Abs(speed) < 7000, $"ship {ship} moves to {x} {z} at {speed}");
            (Things[ship].GoalX, Things[ship].GoalZ, Things[ship].Speed) = (x, z, speed);
        }
        public float WarpSpeed(int ship) => 100;
        public void AttackInit(int ship, int target, float attackRange, float attackSpeed)
        {
            var o = Things[target].O;
            MoveTo(ship, o.X, o.Z, attackSpeed);
            Log.Add($"{Tick} {ship} attacks {target} range {attackRange} speed {attackSpeed}");
        }
        public void Halt(int ship) => Things[ship].Speed = 0;
        public void SetFireRule(int ship, int rule) => Things[ship].FireRule = rule;
        public void Mark(int ship) { }
        public bool ForeWeaponsReady(int ship) => Tick % 60 == 0;
        public void SetAlert(int ship, int alert) => Things[ship].Alert = alert;
        public void PowerDown(int ship) => Things[ship].Alert = 3;
        public void SensorSweep(int ship) { }
        public bool TransportTo(int ship, int target, int crewType, int count) => false;
        public bool TransportFrom(int ship, int target, int crewType, int count) => false;
        public void CancelTransport(int ship) { }
        public int NextOrder(int ship) => 0;
        public void DoOrder(int ship) { }
        public void SetHidden(int id, bool hidden)
        {
            var t = Things[id];
            t.O = t.O with { State = hidden ? t.O.State | ObjectState.Hidden : t.O.State & ~ObjectState.Hidden };
            Log.Add($"{Tick} {(hidden ? "hide" : "show")} {id}");
        }
        public void MoveObject(int id, float x, float y, float z) => Things[id].O = Things[id].O with { X = x, Y = y, Z = z };
        public int CrewCount(int id, int crewType, int team) => Things[id].Crew;
        public int ComponentCount(int id, bool byIndex, int value) => 1;
        public void AddComponent(int id, int component, bool byIndex, int team, int count, bool checkSpace) => Log.Add($"{Tick} add {count}x{component} team {team} to {id}");
        public void RemoveComponent(int ship, int component, bool byIndex, int count, int team) => Log.Add($"{Tick} remove {count}x{component} of team {team} from {ship}");
        public bool Cloak(int ship) { Things[ship].Cloak = 1; return true; }
        public bool Decloak(int ship) { Things[ship].Cloak = 0; return true; }
        public bool HasLineOfFire(int ship) => Things[ship].Target >= 0;
        public float ShipSpeed(int ship, out float desired, out float value39c, out bool canWarp) { desired = value39c = Things[ship].Speed; canWarp = true; return desired; }
        public bool Dock(int ship, int target) => false;
        public int DockStatus(int ship) => 0;
        public void DamageShip(int ship, int section, float damage) { }
        public float WeaponValue(int ship) => 100;
        public int? NewMarker(int type, int x, int y, int z)
        {
            int id = Enumerable.Range(101, 1900).First(i => !Things.ContainsKey(i));
            _ids.Add(id);
            Things[id] = new Thing { O = new ScriptObject(ObjectClass.Marker, ObjectState.Exists, 0, 10, 80, x, y, z, 0, 1) };
            return id;
        }
        public void ChangeMarker(int id, int type) => Log.Add($"{Tick} marker {id} type {type}");
        public int SpawnMinefield(float x, float y, float z, int count, int radius, int param6) => -1;
        public void SetMissionStatus(int status) { MissionStatus = status; Log.Add($"{Tick} mission status {status}"); }
        public void SetObjective(int slot, int textId, int status, int credits, int type) => Log.Add($"{Tick} objective {slot} text {textId} status {status} credits {credits} type {type}");
        public void DisplayMessage(int textId, int x, int y, int font) => Log.Add($"{Tick} message {textId} at {x},{y} font {font}");
        public void DisplayTime(int? limit) { }
        public void PlayAudio(ReadOnlySpan<int> ids) => Log.Add($"{Tick} audio {string.Join(' ', ids.ToArray().Where(i => i > 0))}");
        public void PlayRandomAudio(ReadOnlySpan<int> ids) { }
        public void Print(float value, int x, int y) { }
        public void SetRespawnOptions(int bits, bool on) { }
        public void SetSelfDestructOptions(int bits, bool on) { }
        public void SetCombatSpeedup(bool on) { }
        public void ActivateScore() { }
        public void SetScore(int team, int score) { }
        public int PlayerKills(int team) => 0;
        public int VictoryPoints => 10;
        public int PlayerStatus(int team) => 3;

        public void Kill(int id)
        {
            Things[id].O = Things[id].O with { State = Things[id].O.State | (ObjectState)0x20000 };
            Runtime!.Cells(id).ShipStatus = -4;
        }
    }

    static MissionLayout Layout(GameData d, int entry) => MissionLayout.Parse(Encoding.Latin1.GetString(d.Missions.Read(2, entry)));

    static (StubHost, ScriptRuntime) Start(MissionLayout map, Dictionary<string, Pod> pods, Func<MissionLayout.Ship, string>? brain = null)
    {
        var host = new StubHost(map);
        foreach (var o in map.Objects) host.Add(o);
        var rt = host.Runtime = new ScriptRuntime(host, pods, 1);
        rt.LoadMission(map.MissionScript);
        foreach (var s in map.Objects.OfType<MissionLayout.Ship>()) rt.AttachBrain(s.Id, brain?.Invoke(s) ?? s.Brain);
        rt.Start();
        return (host, rt);
    }

    static void Step(StubHost host, ScriptRuntime rt, string what)
    {
        host.Tick++;
        if (host.Tick % 10 == 1) rt.UpdateContacts(); // every tick in the game; the stub's visibility is slow
        rt.TickMission();
        foreach (int id in host.Objects.ToArray()) rt.TickShip(id);
        host.Move();
        Check.That(rt.LastError == null, $"{what} tick {host.Tick}: {rt.LastError}");
    }

    public static void EveryPodDisassembles(GameData d)
    {
        var pods = Pod.LoadAll(d.Missions);
        Check.That(pods.Count == 201, $"{pods.Count} PODs");
        Check.That(pods.Values.Count(p => p.Module == "MakeItSo") == 146 && pods.Values.Count(p => p.Module == "Control") == 55, "module names");
        foreach (var (name, p) in pods)
        {
            Check.That(p.Disassemble().Count() > 100, name);
            Check.That(p.FunctionAt(p.Entry) == p.Module, $"{name} entry");
            foreach (var (cell, n) in new[] { ("ReturnVal", Cell.ReturnVal), ("State", Cell.State), ("MyContactedNum", Cell.ContactedNum), ("TeamSides", Cell.TeamSides), ("TargetZ", Cell.TargetX + 2), ("AmCloaked", Cell.AmCloaked) })
                Check.That(p.Symbols.Any(s => s.Kind == PodSymbolKind.Variable && s.Name == cell && s.Value == n), $"{name}: cell {cell}");
        }
    }

    public static void VmArithmeticAndCalls(GameData d)
    {
        // main: cell0 = f(7, 2); f(a, b) = a / b + 1; then loops forever through the restart of main
        ushort[] code =
        [
            24, 0, 23, 0, 24, 7, 24, 2, 20, 16, 1, 17, 0, 18, 0, 0,
            24, 2, 28, 0x8000, 28, 0x8001, 5, 24, 1, 2, 18, 2,
        ];
        // "ret n" leaves the value where the first argument was
        var pod = (Pod)typeof(Pod).GetConstructors()[0].Invoke(null);
        typeof(Pod).GetProperty("Code")!.SetValue(pod, code);
        typeof(Pod).GetProperty("Cells")!.SetValue(pod, new float[1]);
        var vm = new ScriptInstance(pod);
        Check.That(ScriptVm.Run(vm, 1000, _ => 0) == VmResult.Ok && vm.Cells[0] == 4.5f, $"f(7,2) = {vm.Cells[0]}");
        code[7] = 0;
        vm.Reset();
        Check.That(ScriptVm.Run(vm, 1000, _ => 0) == VmResult.DivideByZero, "7/0");
    }

    public static void RandomMatchesOriginalGenerator(GameData d)
    {
        var r = new ScriptRandom(1);
        // x1 = 0x4472 -> 0x44 & 7 = 4
        Check.That(r.Next(6) == 4 && r.Next(1) == 0, "first number");
        var seen = Enumerable.Range(0, 2000).Select(_ => r.Next(6)).ToHashSet();
        Check.That(seen.Count == 6 && seen.Max() == 5, "range");
    }

    /// <summary>Every layout with its mission script and all brains, two minutes of game time.</summary>
    public static void EveryMissionRuns(GameData d)
    {
        var pods = Pod.LoadAll(d.Missions);
        System.Threading.Tasks.Parallel.For(0, 42, i =>
        {
            var map = Layout(d, i);
            var (host, rt) = Start(map, pods);
            for (int t = 0; t < 7200; t++) Step(host, rt, map.LayoutName);
        });
    }

    /// <summary>All 201 scripts, also those no archive layout names: brains on the first ships of F1, missions on the F1 layout.</summary>
    public static void EveryPodRuns(GameData d)
    {
        var pods = Pod.LoadAll(d.Missions);
        var map = Layout(d, 0);
        System.Threading.Tasks.Parallel.ForEach(pods, p =>
        {
            var (host, rt) = Start(map, pods, s => p.Value.Module == "MakeItSo" && s.Number % 2 == 0 ? p.Key : s.Brain);
            if (p.Value.Module == "Control") rt.LoadMission(p.Key);
            for (int t = 0; t < 1200; t++) Step(host, rt, p.Key);
        });
    }

    /// <summary>Mission F1: objectives, hidden markers, then lost without player ships and won without Cardassians (0-based team 2).</summary>
    public static void F1Trace(GameData d)
    {
        var pods = Pod.LoadAll(d.Missions);
        foreach (int losers in new[] { 0, 2 })
        {
            var (host, rt) = Start(Layout(d, 0), pods);
            for (int t = 0; t < 600; t++) Step(host, rt, "F1");
            foreach (var line in new[] { "objective 0 text 637 status 1 credits 3500 type 0", "objective 1 text 638 status 1 credits 3500 type 0", "hide 99", "hide 119", "remove 5x5 of team 1 from 10" })
                Check.That(host.Log.Any(l => l.EndsWith(" " + line)), line);
            Check.That(host.MissionStatus == 0, "still running");
            foreach (var (id, t) in host.Things)
                if (t.O.Class == ObjectClass.Ship && t.O.Team == losers) host.Kill(id);
            // freighters 7 and 8 leave
            if (losers == 2) foreach (int id in new[] { 7, 8 }) { rt.Cells(id).ShipStatus = -2; host.SetHidden(id, true); }
            int from = host.Log.Count;
            for (int t = 0; t < 3600 && host.MissionStatus == 0; t++) Step(host, rt, "F1");
            Console.WriteLine("     " + string.Join(" | ", host.Log.Skip(from).Where(l => !l.Contains("attacks")).Take(12)));
            Check.That(host.MissionStatus == (losers == 0 ? 1 : 3), $"team {losers} dead: status {host.MissionStatus}");
        }
    }
}
