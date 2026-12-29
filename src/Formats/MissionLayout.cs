using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DW.Formats;

/// <summary>Start situation of a mission (*.lay, text). Loader: ds9dw.exe 0x48bce0.</summary>
public sealed class MissionLayout
{
    /// <summary>EnemyOf[i]: this team attacks team i (0-based). Race and Color -1 = unset.</summary>
    public sealed record Team(int Number, int Race, int Color, bool[] EnemyOf, int Credits);
    public sealed record GameType(int Id, string Name, string Script);

    /// <summary>Fields of every object. Positions in world units (map centre 500000), rotations in degrees, X pitch, Y heading.</summary>
    public abstract record Item
    {
        public int Number, Flags, NameId, Type, MeshId, VisibleRules, ReferenceId, State, Id, Icon;
        /// <summary>Layout tool constant, no display text; see <see cref="NameTextId"/>.</summary>
        public string Name = "";
        public float X, Y, Z, RotationX, RotationY, RotationZ, Size;
        /// <summary>State 0x4000: not in the game until the mission script shows it.</summary>
        public bool Hidden => (State & 0x4000) != 0;
        protected abstract int NameBase { get; }
        /// <summary>String table id of the display name, 0 = none.</summary>
        public int NameTextId => NameId > 0 ? NameId + NameBase : 0;
    }

    public sealed record Ship : Item
    {
        /// <summary>POD without extension.</summary>
        public string Brain = "";
        public int UnusedBrainId, Team;
        /// <summary>Index into shipcapt.mis; the engine turns negative numbers into 0.</summary>
        public int Captain;
        protected override int NameBase => 0xed;
    }

    public sealed record Planet : Item
    {
        /// <summary>Bit 1: orbits OrbitParent. Bit 3: asteroid field.</summary>
        public int PlanetFlags;
        public float Scale, RotationSpeed, Radius;
        /// <summary>Asteroid fields: number of asteroids and random seed.</summary>
        public int Count, Seed;
        public int AtmosphereColor, Subtype;
        public float OrbitRadius, OrbitSpeed;
        public int OrbitParent;
        public bool Orbits => (PlanetFlags & 2) != 0;
        public bool IsAsteroidField => (PlanetFlags & 8) != 0;
        protected override int NameBase => 0x1aa;
    }

    public sealed record Light : Item
    {
        /// <summary>D3DLIGHT7 values; angles in radians.</summary>
        public int D3DType, D3DFlags;
        public float Red, Green, Blue, Alpha, Range, Falloff, Attenuation0, Attenuation1, Attenuation2, Theta, Phi, DirectionX, DirectionY, DirectionZ;
        protected override int NameBase => 0x210;
    }

    public sealed record Marker : Item
    {
        /// <summary>MT_*: 1 primary, 2 secondary, 3 special, 4 completed objective, 5 navigation point, 6 exit.</summary>
        public int MarkerType;
        protected override int NameBase => 0x210;
    }

    /// <summary>Radius of the round map in world units.</summary>
    public float Radius { get; private set; }
    public int AssetNumber { get; private set; }
    public uint AmbientArgb { get; private set; }
    /// <summary>Playable teams; 0 in the one file without multiplayer section (default.lay).</summary>
    public int TeamCount { get; private set; }
    public GameType[] GameTypes { get; private set; } = [];
    public Team[] Teams { get; private set; } = [];
    public string MissionScript { get; private set; } = "";
    public string LayoutName { get; private set; } = "";
    /// <summary>Background sphere and parallax star set.</summary>
    public int UniBall { get; private set; }
    public int UniParallax { get; private set; }
    public List<Item> Objects { get; } = [];

    public static MissionLayout Parse(string text)
    {
        var lines = text.Split('\n');
        int at = 0;
        var m = new MissionLayout();

        bool Section(string name)
        {
            int i = Array.FindIndex(lines, l => l.StartsWith(name, StringComparison.Ordinal));
            if (i >= 0) at = i + 1;
            return i >= 0;
        }
        void Need(string name) { if (!Section(name)) throw new InvalidDataException($"layout: {name} missing"); }
        // "value <tabs> ! label"; the label is checked so that a shifted file cannot be misread
        string Value(string label)
        {
            if (at >= lines.Length) throw new InvalidDataException($"layout: end of file, expected {label}");
            string line = lines[at++];
            int bang = line.IndexOf('!');
            if (bang < 0 || !line[bang..].Contains(label, StringComparison.Ordinal)) throw new InvalidDataException($"layout line {at}: expected {label}");
            return line[..bang].Trim();
        }
        int Int(string label) => int.Parse(Value(label), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        float Float(string label) => float.Parse(Value(label), NumberStyles.Float, CultureInfo.InvariantCulture);

        Need("[HEADER]");
        Value("Number of Objects"); // wrong in some files, the engine does not use it either
        m.Radius = Float("Layout Bounds") * 1000;
        m.AssetNumber = Int("Asset Number");
        m.AmbientArgb = Convert.ToUInt32(Value("Ambient Light"), 16);

        if (Section("[MP PARAMETERS]"))
        {
            m.TeamCount = Int("team Count");
            m.GameTypes = new GameType[Int("Game Type Count")];
            for (int i = 0; i < m.GameTypes.Length; i++)
            {
                int id = Int("Game Type");
                var names = lines[at++].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                m.GameTypes[i] = new GameType(id, names.ElementAtOrDefault(0) ?? "", names.ElementAtOrDefault(1) ?? "");
            }
        }

        Need("[TEAMS]");
        m.Teams = new Team[Int("Number of Teams")];
        for (int i = 0; i < m.Teams.Length; i++)
        {
            int number = Int("Team Number"), race = Int("Race"), color = Int("Color");
            var enemies = Value("Enemies").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => s != "0").ToArray();
            m.Teams[i] = new Team(number, race, color, enemies, Int("Credits"));
        }
        Need("[MISSION NAME]");
        m.MissionScript = Value("Mission Name");
        Need("[LAYOUT NAME]");
        m.LayoutName = Value("Layout Name");
        Need("[LAYOUT DATA]");
        m.UniBall = Int("Uni-ball");
        m.UniParallax = Int("Uni-parallax");

        Need("[OBJECTS START]");
        for (; ; at++)
        {
            if (at >= lines.Length) throw new InvalidDataException("layout: [OBJECTS END] missing");
            if (lines[at].StartsWith("[OBJECTS END]", StringComparison.Ordinal)) break;
            if (!lines[at].StartsWith("[START]", StringComparison.Ordinal)) continue;
            at++;
            int number = Int("Object Number"), type = Int("Object Class");
            Item o = type switch
            {
                1 => new Planet(), 2 => new Ship(), 12 => new Light(), 14 => new Marker(),
                _ => throw new InvalidDataException($"layout line {at}: object class {type}"),
            };
            o.Number = number;
            o.Flags = Int("Object Flags");
            o.NameId = Int("Object Name String ID");
            o.Name = Value("Object Name (constant)");
            o.X = Float("Location X"); o.Y = Float("Location Y"); o.Z = Float("Location Z");
            o.RotationX = Float("Rotation X"); o.RotationY = Float("Rotation Y"); o.RotationZ = Float("Rotation Z");
            o.Size = Float("Object Size");
            o.Type = Int("Object Type");
            o.MeshId = Int("Mesh ID");
            o.VisibleRules = Int("Visible Rules");
            o.ReferenceId = Int("Layout reference ID");
            o.State = Int("Object State");
            o.Id = Int("Object ID");
            o.Icon = Math.Max(0, Int("MM Icon")); // -1 is stored as 0
            for (int i = 0; i < 4; i++) Value("pad");
            switch (o)
            {
                case Ship s:
                    s.Brain = Value("Brainname");
                    s.UnusedBrainId = Int("Brain ID");
                    s.Team = Int("Team ID");
                    s.Captain = Math.Max(0, Int("Captain ID"));
                    break;
                case Planet p:
                    p.PlanetFlags = Int("Planet Object Flags");
                    p.Scale = Float("Scale");
                    p.RotationSpeed = Float("Rotational Speed");
                    p.Radius = Float("Radius");
                    p.Count = Int("Number");
                    p.Seed = Int("Seed");
                    p.AtmosphereColor = Int("Atmosphere Color");
                    p.Subtype = Int("Subtype");
                    if (!p.Orbits) break;
                    p.OrbitRadius = Float("Orbit Radius");
                    p.OrbitSpeed = Float("Orbit Speed");
                    p.OrbitParent = Int("Orbit Parent ID");
                    break;
                case Light l:
                    l.D3DType = Int("D3DType"); l.D3DFlags = Int("D3DFlags");
                    l.Red = Float("Red"); l.Green = Float("Green"); l.Blue = Float("Blue"); l.Alpha = Float("Alpha");
                    l.Range = Float("Range"); l.Falloff = Float("Falloff");
                    l.Attenuation0 = Float("Attenuation 0"); l.Attenuation1 = Float("Attenuation 1"); l.Attenuation2 = Float("Attenuation 2");
                    l.Theta = Float("Theta"); l.Phi = Float("Phi");
                    var d = Value("Direction VEC").Split(' ').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    (l.DirectionX, l.DirectionY, l.DirectionZ) = (d[0], d[1], d[2]);
                    break;
                case Marker k: k.MarkerType = Int("Marker Type"); break;
            }
            if (!lines[at].StartsWith("[END]", StringComparison.Ordinal)) throw new InvalidDataException($"layout line {at + 1}: expected [END]");
            m.Objects.Add(o);
        }
        return m;
    }
}

/// <summary>Where the maps of the multiplayer modes are in ds9dat.blt; the campaigns are in <see cref="Strings.Campaigns"/>.</summary>
public static class MissionTable
{
    /// <summary>Layout entries of group 2 per multiplayer mode (table index 10..14).</summary>
    public static readonly (string Mode, int First, int Count)[] Multiplayer =
        [("Free for all", 20, 4), ("Conquest", 24, 5), ("Domination", 29, 5), ("Founder", 34, 5), ("Orbital platforms, Deep Space Nine", 39, 2)];
}
