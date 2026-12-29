using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DW.Formats;

/// <summary>The player's own Dominion Wars installation. Only ever opened for reading.</summary>
public sealed class GameData
{
    public string Root { get; }
    /// <summary>The game's program, usually ds9dw.exe.</summary>
    public string Program { get; }
    public Strings Strings { get; }
    public Bolt Art { get; }       // ds9blt: pictures, models, UI, sounds
    public Bolt Missions { get; }  // ds9dat: PODs, layouts, briefings
    public Bolt? Media { get; }    // ds9media: music, briefing voices; null: not there or damaged
    /// <summary>What the game does without: music, voices and films a small installation leaves on the CD.</summary>
    public IReadOnlyList<string> Missing { get; }

    const string Exe = "ds9dw.exe", ArtFile = "rs/Bolts/ds9blt.blt", MissionFile = "rs/Bolts/ds9dat.blt", MediaFile = "rs/Bolts/ds9media.blt", ShipFile = "rs/Missions/shipcapt.mis";
    static readonly string[] Required = [ArtFile, MissionFile, ShipFile];

    /// <exception cref="InvalidDataException">not usable; the message is for the player</exception>
    public GameData(string root)
    {
        Root = Path.GetFullPath(root);
        if (Problem(Root) is { } p) throw new InvalidDataException(p);
        (Program, Strings) = ReadTexts(Root);
        Art = Bolt.Open(PathOf(ArtFile));
        Missions = Bolt.Open(PathOf(MissionFile));
        // the demo and mixed-up versions: better a word now than an error in the middle of the game
        var maps = Strings.Campaigns.SelectMany(c => c).Select(m => m.LayoutEntry).Concat(MissionTable.Multiplayer.SelectMany(m => Enumerable.Range(m.First, m.Count))).ToArray();
        int noMap = maps.Count(e => !Missions.Has(2, e)), noShip = ModelCatalog.ShipModels.Count(m => !Art.Has(m >> 8, m & 0xff));
        if (noMap + noShip > 0)
            throw new InvalidDataException($"{Root} is not the full game (the demo?) or its files are of different versions: {noMap} of {maps.Length} maps and {noShip} ship models are missing.");
        try { _ = new ShipData(File.ReadAllBytes(PathOf(ShipFile)), Strings); }
        catch (Exception e) when (e is EndOfStreamException or ArgumentException or IndexOutOfRangeException) { throw new InvalidDataException($"{PathOf(ShipFile)} is damaged or incomplete", e); }

        var missing = SoundTable.Films.Select(f => $"rs/Video/{f}.bik").Where(f => !File.Exists(PathOf(f))).ToList();
        try { Media = Bolt.Open(PathOf(MediaFile)); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { missing.Insert(0, MediaFile + (File.Exists(PathOf(MediaFile)) ? " (damaged)" : "")); }
        Missing = missing;
    }

    public string PathOf(string relative) => Path.Combine(Root, relative);

    /// <summary>The installation the player means: see <see cref="Find"/>.</summary>
    /// <exception cref="InvalidDataException">none, several or an unusable one; the message is for the player</exception>
    public static GameData Open(string picked) => Find(picked) switch
    {
        [var one] => new GameData(one),
        [] => throw new InvalidDataException($"No Dominion Wars installation found in {picked} or in the folders below it. Choose the folder with {Exe} and rs."),
        var all => throw new InvalidDataException("There are several Dominion Wars installations. Choose one of these folders:\n\n" + string.Join('\n', all)),
    };

    /// <summary>Installations for a folder or a file in it: the one the folder belongs to (rs, rs/Bolts ..), else those up to two folders below.
    /// Incomplete ones only if there is no complete one.</summary>
    public static string[] Find(string picked)
    {
        if (File.Exists(picked)) picked = Path.GetDirectoryName(Path.GetFullPath(picked))!;
        if (!Directory.Exists(picked)) return [];
        var above = new List<string>();
        for (var d = new DirectoryInfo(picked); d != null && above.Count < 3; d = d.Parent) above.Add(d.FullName);
        if (above.Find(d => Problem(d) == null) is { } home) return [home];
        // shortcut: looks at 5000 folders at most. The top two levels of a drive have fewer; all of C:/Windows would take 10 s
        var all = above.Concat(Directory.EnumerateDirectories(above[0], "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true }).Take(5000))
            .Where(d => File.Exists(Path.Combine(d, Exe)) || Directory.Exists(Path.Combine(d, "rs/Bolts"))).ToArray();
        return all.Where(d => Problem(d) == null).ToArray() is { Length: > 0 } complete ? complete : all;
    }

    /// <summary>Null when the files the game cannot do without are there.</summary>
    static string? Problem(string root)
    {
        var missing = Required.Where(f => !File.Exists(Path.Combine(root, f))).ToArray();
        return missing.Length == 0 ? null : $"{root} is not a complete Dominion Wars installation. Missing: {string.Join(", ", missing)}";
    }

    /// <summary>The program may have another name: the first one with the game's texts is taken, ds9dw.exe before all others.</summary>
    static (string, Strings) ReadTexts(string root)
    {
        string? problem = null;
        foreach (string file in Directory.GetFiles(root, "*.exe").OrderByDescending(f => Path.GetFileName(f).Equals(Exe, StringComparison.OrdinalIgnoreCase)))
            try { if (new FileInfo(file).Length < 1 << 24) return (file, new Strings(File.ReadAllBytes(file))); }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { if (Path.GetFileName(file).Equals(Exe, StringComparison.OrdinalIgnoreCase)) problem = $"{file}: {e.Message}"; }
        throw new InvalidDataException(problem ?? $"{root} has no {Exe}, and no other program there is the game. Its texts are read from it.");
    }
}
