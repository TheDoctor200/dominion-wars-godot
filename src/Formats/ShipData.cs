using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace DW.Formats;

/// <summary>Component types (CT_* in the PODs). Values are the original's.</summary>
public enum CompType
{
    Ammo = 0, Cloak = 1, ImpulseDrive = 2, Passenger = 3, Reactor = 4, BridgeCrew = 5, RepairCrew = 6, SecurityCrew = 7,
    Shields = 8, Tractor = 9, Transporter = 10, WarpCore = 11, WarpNacelle = 12, LongSensor = 13, ShortSensor = 14,
    BigKlingonDisruptor = 15, BigPolaronBeam = 16, BigSpiralWave = 17, BigWaveCannon = 18, DisableBeam = 19,
    JemHadarTorpedo = 20, KlingonDisruptor = 21, KlingonDisruptorCannon = 22, KlingonPhoton = 23, Phaser = 24,
    Phaser9 = 25, Phaser8 = 26, Photon = 27, PolaronBeam = 28, PulsePhaser = 29, Quantum = 30, MiniQuantum = 31,
    MicroTorpedo = 32, RomulanDisruptor = 33, SpiralWave = 34, WaveCannon = 35, DeviceMod = 36, PlanetAttack = 37,
    Probe = 38, Tracking = 39, WarpExplosive = 40, Mines = 41, Nanotech = 42, QuantumUpgrade = 43, BreenDisabler = 44,
    DockingRing = 45, DockingEntry = 46, DockingExit = 47, PlanetStructure = 48, Cargo = 49, ShieldEnforcer = 50,
    TransportShieldBypass = 51, Antimatter = 52, AntiPersonnel = 53, Tricobalt = 54, BreenUpgrade = 55,
}

public enum Race { Federation, Klingon, Cardassian, JemHadar, Bajoran, Maquis, Romulan, Ferengi, Breen, Other, Any }

/// <summary>One 0x74-byte component record. Param0..Param4 mean different things per type; the named accessors give the meaning.</summary>
public sealed class ComponentDef
{
    public int Index;
    public CompType Type;
    public string Name = "", Description = "";
    public int Icon;              // -1: none
    public Race Race;
    public float Cost;            // -1: not for sale
    public float BattleValue;     // 0x18
    public float Hits;            // 0x1c
    public float DisabledAt;      // 0x20: works while hits > this
    public float Depth;           // 0x28: 5 absorbs first, otherwise reachable only when the section is damaged enough (0x485c50)
    public float RepairSeconds;   // 0x2c: -1 cannot be repaired
    public bool Portable;         // 0x38: crew and devices, can be beamed around
    public float Param0, Param1, Param2, Param3, Param4; // 0x3c..0x4c
    public float Damage;          // 0x50: against shields and hull
    public float ComponentDamage; // 0x54
    public float Speed;           // 0x5c: world units per second (the loader divides by 60)
    public float[] Accuracy = []; // hit chance up to 1000, 5000, 10000, 15000 and beyond

    public float Recharge => Param0;         // weapons: seconds
    public float Range => Param1;            // weapons
    public float MaxTravel => Param4;        // weapons: projectile lifetime as a distance
    public float ShieldHits => Param0;
    public float ShieldRegen => Param1;      // per second
    public float SensorRange => Param0;
    public float SweepSeconds => Param1;
    public float CombatSkill => Param0;      // crew
    public float RepairSkill => Param1;      // crew
    public float CrewSize => Param3;         // people per team
    public int ModId => (int)Param0;         // DeviceMod
    public float ModValue => Param1;         // DeviceMod
    public float FuseSeconds => Param1;      // planted devices

    public bool IsCrew => Type is CompType.BridgeCrew or CompType.RepairCrew or CompType.SecurityCrew;
    /// <summary>Beam list membership, 0x49a780.</summary>
    public bool IsBeam => (int)Type is 15 or 16 or 17 or 19 or 21 or 22 or 24 or 25 or 26 or 28 or 29 or 33 or 34;
    /// <summary>Torpedo list membership, 0x49ac70.</summary>
    public bool IsTorpedo => (int)Type is 18 or 20 or 23 or 27 or 30 or 31 or 32 or 35 or 44;
    public bool IsWeapon => IsBeam || IsTorpedo;
    public bool IsSensor => Type is CompType.LongSensor or CompType.ShortSensor;
}

/// <summary>A component fitted to a ship class. Point is ship-local (x starboard, y up, z forward).</summary>
public sealed record Mount(ComponentDef Component, int Section, int PointIndex, Vector3 Point, float ArcWidth, float Facing, float Extra);

public sealed record SectionDef(int Hits, int Armour);

public sealed class ShipClass
{
    public int Index;
    public string Name = "";
    public string DisplayName = "";
    /// <summary>The object type the engine uses for this class.</summary>
    public int ObjectType => Index + 0x11;
    public bool Selectable;       // 0x20
    public int Size;              // 1..5
    public Race Race;
    public float Mass, Deceleration, Radius, VisualRange;
    public Vector3 ShieldSize, ShieldOffset;               // ellipsoid half axes
    public float ImpulseAccel, MaxImpulse, WarpAccel, MaxWarp; // MaxImpulse/MaxWarp x 4.5 = units per tick; accel = units per tick²
    public Vector3 TurnAccel, MaxTurnRate;                 // pitch, yaw, roll in degrees per tick(²)
    public float MaxPitch, MaxBank;
    public float Cost;
    public int BridgeMin, BridgeMax, SecurityMin, SecurityMax, RepairMin, RepairMax;
    public float[] SectionHitChance = [], SectionTolerance = [];
    public bool IsDock;
    public SectionDef[] Sections = [];                     // command, hull, left engine, right engine
    public List<Mount> Mounts = [];
    public HitShape? Shape;
    public bool Mobile => MaxImpulse > 0;
}

public sealed record CaptainDef
{
    public int Index;
    public string Name = "", FullName = "";
    public int IconNameId;
    public Race Race;
    public float[] Traits = [];   // TRAIT_* order
    public int Rank;              // 1..5
    public float CommandSkill, TacticSkill, Experience;
    public int[] Commendations = [];
}

/// <summary>A decoration: up to two modifiers, and what a captain must earn to get it.</summary>
public sealed record Commendation(int Id, Race Race, int Icon, string Name, float MinXp, int Mod1, float Value1, int Mod2, float Value2,
    int XpKind1, float XpPoints1, int XpKind2, float XpPoints2);

/// <summary>Points and the maximum number of times an XP_* event counts per battle, per race (0..3, others use 3).</summary>
public sealed record XpRule(int MaxCount, float[] Points);

public sealed record ShipOffer(int Side, int Level, int ClassIndex, string Name);
public sealed record Availability(int Side, int Level, int Index);

/// <summary>rs/Missions/shipcapt.mis (loader 0x477270) with the names from the exe's string table.</summary>
public sealed class ShipData
{
    public IReadOnlyList<ComponentDef> Components { get; }
    public IReadOnlyList<ShipClass> Classes { get; }
    public IReadOnlyList<CaptainDef> Captains { get; }
    public IReadOnlyList<Commendation> Commendations { get; }
    public IReadOnlyList<Vector3> Points { get; }
    public IReadOnlyList<XpRule> Xp { get; }
    public IReadOnlyList<float> RankXp { get; }           // experience needed for rank 1..5
    public IReadOnlyList<float> RankSizeModifier { get; } // [(rank-1)*5 + size-1], negative: rank too low for the ship size
    public IReadOnlyList<ShipOffer> ShipsForSale { get; }
    public IReadOnlyList<Availability> CaptainsForHire { get; }
    public IReadOnlyList<Availability> DevicesForSale { get; }
    readonly float[] accuracyTable;
    readonly Strings strings;

    public ShipData(GameData data) : this(File.ReadAllBytes(data.PathOf("rs/Missions/shipcapt.mis")), data.Strings)
    {
        foreach (var c in Classes) c.Shape = HitShape.Load(data, c.ObjectType);
    }

    public ShipData(byte[] mis, Strings strings)
    {
        this.strings = strings;
        using var r = new BinaryReader(new MemoryStream(mis));
        if (r.ReadInt32() != 0x53494d) throw new InvalidDataException("rs/Missions/shipcapt.mis is not a file of the game");
        if (r.ReadInt32() is var version && version != 13)
            throw new InvalidDataException($"rs/Missions/shipcapt.mis has version {version}, this program knows version 13 (game 1.03). Install the latest official patch of the game.");

        Table(r);                          // a35a34, no combat reader found
        RankXp = Table(r);
        RankSizeModifier = Table(r);
        Table(r); Table(r);                // a35a44 (skill training), a35a4c
        accuracyTable = Table(r);          // a35a50
        Table(r); Table(r); Table(r);      // a35a58, a35a5c, a35a60 (shop and campaign)
        Xp = Table(r).Chunk(6).Select(x => new XpRule((int)x[1], x[2..])).ToArray();
        ShipsForSale = Table(r).Chunk(4).Select(x => new ShipOffer((int)x[0], (int)x[1], (int)x[2], Text((int)x[3]))).ToArray();
        CaptainsForHire = Table(r).Chunk(3).Select(x => new Availability((int)x[0], (int)x[1], (int)x[2])).ToArray();
        DevicesForSale = Table(r).Chunk(3).Select(x => new Availability((int)x[0], (int)x[1], (int)x[2])).ToArray();

        var components = Block(r, ReadComponent);
        Points = Block(r, (b, _) => new Vector3(b.ReadSingle(), b.ReadSingle(), b.ReadSingle()));
        Components = components;
        Classes = Block(r, ReadClass);
        Commendations = Block(r, (b, _) =>
        {
            var f = Floats(b, 14);
            return new Commendation((int)f[0], (Race)(int)f[1], (int)f[2], Text((int)f[3]), f[4],
                (int)f[6], f[7], (int)f[8], f[9], (int)f[10], f[11], (int)f[12], f[13]);
        });
        Captains = Block(r, ReadCaptain);
    }

    /// <summary>Captain accuracy bonus for a tactic skill, 0x40b840.</summary>
    public float CaptainAccuracy(float tacticSkill)
    {
        for (int i = 0; i + 3 < accuracyTable.Length; i += 2)
            if (tacticSkill < accuracyTable[i + 2]) return accuracyTable[i + 1];
        return accuracyTable[^1];
    }

    public string Text(int id) => strings[id];

    public ShipClass Class(string name) => Classes.First(c => c.Name == name);

    ComponentDef ReadComponent(BinaryReader r, int index)
    {
        var f = Floats(r, 29);
        return new ComponentDef
        {
            Index = index, Type = (CompType)(int)f[0], Name = Text((int)f[1]), Description = Text((int)f[2]), Icon = (int)f[3],
            Race = (Race)(int)f[4], Cost = f[5], BattleValue = f[6], Hits = f[7], DisabledAt = f[8], Depth = f[10], RepairSeconds = f[11],
            Portable = f[14] != 0, Param0 = f[15], Param1 = f[16], Param2 = f[17], Param3 = f[18], Param4 = f[19],
            Damage = f[20], ComponentDamage = f[21], Speed = f[23], Accuracy = f[24..29],
        };
    }

    ShipClass ReadClass(BinaryReader r, int index)
    {
        string name = Name32(r);
        var f = Floats(r, 45); // 0x20..0xd3
        float F(int offset) => f[(offset - 0x20) / 4];
        Vector3 V(int offset) => new(F(offset), F(offset + 4), F(offset + 8));
        var defs = new List<SectionDef>();
        for (int i = 0; i < 4; i++)
        {
            int hits = r.ReadInt16(), armour = r.ReadInt16();
            r.ReadInt16();
            defs.Add(new SectionDef(hits, armour));
        }
        r.ReadBytes(0x138 - 0xec);
        var mounts = new List<Mount>();
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            r.ReadInt32();
            int comp = r.ReadInt16(), section = r.ReadInt16(), point = r.ReadInt16();
            r.ReadInt16();
            mounts.Add(new Mount(Components[comp], section, point, Points[point], r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        }
        return new ShipClass
        {
            Index = index, Name = name, DisplayName = Text((int)F(0x2c)), Selectable = F(0x20) != 0, Size = (int)F(0x24), Race = (Race)(int)F(0x28),
            Mass = F(0x34), Deceleration = F(0x38), Radius = F(0x3c), VisualRange = F(0x40), ShieldSize = V(0x44), ShieldOffset = V(0x50),
            ImpulseAccel = F(0x5c), MaxImpulse = F(0x64), WarpAccel = F(0x68), MaxWarp = F(0x6c), TurnAccel = V(0x70), MaxTurnRate = V(0x7c),
            MaxPitch = F(0x88), MaxBank = F(0x8c), Cost = F(0x90), BridgeMin = (int)F(0x94), BridgeMax = (int)F(0x98),
            SecurityMin = (int)F(0x9c), SecurityMax = (int)F(0xa0), RepairMin = (int)F(0xa4), RepairMax = (int)F(0xa8),
            SectionHitChance = [F(0xac), F(0xb0), F(0xb4), F(0xb8)], SectionTolerance = [F(0xbc), F(0xc0), F(0xc4), F(0xc8)],
            IsDock = F(0xcc) != 0, Sections = [.. defs], Mounts = mounts,
        };
    }

    CaptainDef ReadCaptain(BinaryReader r, int index)
    {
        string name = Name32(r);
        int icon = r.ReadInt16(), full = r.ReadInt16();
        r.ReadInt32();
        int race = r.ReadInt16();
        r.ReadInt16();
        var f = Floats(r, 14); // 0x2c..0x63
        var awards = Floats(r, 64);
        r.ReadBytes(0x1fc - 0x164);
        // 0x477270 keeps rank and experience consistent
        float xp = f[13];
        int rank = Math.Clamp((int)f[10], 1, 5);
        if (xp < RankXp[rank - 1]) xp = RankXp[rank - 1];
        return new CaptainDef
        {
            Index = index, Name = name, FullName = Text(full), IconNameId = icon, Race = (Race)race, Traits = f[..10], Rank = rank,
            CommandSkill = f[11], TacticSkill = f[12], Experience = xp, Commendations = awards.TakeWhile(a => a >= 0).Select(a => (int)a).ToArray(),
        };
    }

    static float[] Table(BinaryReader r) => Floats(r, r.ReadInt32());

    static float[] Floats(BinaryReader r, int n)
    {
        var f = new float[n];
        for (int i = 0; i < n; i++) f[i] = r.ReadSingle();
        return f;
    }

    static List<T> Block<T>(BinaryReader r, Func<BinaryReader, int, T> read)
    {
        int n = r.ReadInt32();
        var list = new List<T>(n);
        for (int i = 0; i < n; i++) list.Add(read(r, i));
        return list;
    }

    static string Name32(BinaryReader r) => Strings.Decode(r.ReadBytes(32)).Split('\0')[0];
}
