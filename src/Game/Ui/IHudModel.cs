using System;
using System.Collections.Generic;
using Godot;

namespace DW.Game.Ui;

/// <summary>What the HUD shows; read again every frame. All fractions are 0..1. Ids are the mission's object ids.</summary>
public interface IHudModel
{
    /// <summary>The player's ships, in the order of the tabs.</summary>
    IReadOnlyList<HudShip> Fleet { get; }
    /// <summary>The ship the controls act on (0xa35ac0); null hides them.</summary>
    HudShip? Active { get; }
    /// <summary>Content of the ship window: the active ship's target or, without one, itself.</summary>
    HudObject? Shown { get; }
    /// <summary>The active ship's target if it is a ship, for the enemy command ring.</summary>
    HudHull? Enemy { get; }
    /// <summary>The object the transporter works on.</summary>
    HudTransport? Transport { get; }
    IReadOnlyList<HudBlip> Blips { get; }
    /// <summary>World position (x, z) the minimap is centred on, and the camera on it. World positions count from the middle of the playing field (500000, 500000 in the engine).</summary>
    Vector2 MapCenter { get; }
    Vector2 Camera { get; }
    /// <summary>Radians clockwise from +z.</summary>
    float CameraHeading { get; }
    /// <summary>Radius of the playing field (0x5f83d8): the widest zoom. 128000 in the first missions, measured in captures.</summary>
    float MapRadius { get; }
    /// <summary>Lines at the top of the screen (objectives, their completion); the mission decides how long they stay.</summary>
    IReadOnlyList<(string Text, Color Color)> Messages { get; }
}

/// <param name="Class">ship number (index in <see cref="Formats.Roster.Ships"/>)</param>
/// <param name="Command">state of the four sections in the schematic, 0..1</param>
/// <param name="Split">share of the shield energy in front</param>
/// <param name="Arcs">number of shield generators, 0..8</param>
public record HudHull(int Class, float Command = 1, float Hull = 1, float Engine2 = 1, float Engine1 = 1,
    float Fore = 1, float Aft = 1, float Split = 0.5f, int Arcs = 8);

[Flags]
public enum HudDamage { None, Torpedoes = 1, Phasers = 2, Sweep = 4, Scan = 8, Shields = 0x10, Transporter = 0x20, Engines = 0x40, Warp = 0x80, Cloak = 0x100 }

public enum HudSpeed { Stop, Quarter, Half, ThreeQuarters, Full, Warp }

/// <summary>A ship of the player with everything its controls show. The numbers behind Stance, Attack and Target are the engine's order values.</summary>
public sealed record HudShip(int Id, HudHull Hull, string Captain, int Portrait)
{
    public bool Selected { get; init; }
    public HudSpeed Speed { get; init; }
    public HudSpeed OrderedSpeed { get; init; }
    /// <summary>Fastest speed the engines give now / would give undamaged.</summary>
    public HudSpeed MaxSpeed { get; init; } = HudSpeed.Warp;
    public HudSpeed ClassSpeed { get; init; } = HudSpeed.Warp;
    public HudDamage Damaged { get; init; }
    /// <summary>Hold fire, at will, on mark, alpha strike: 0..3.</summary>
    public int Stance { get; init; } = 1;
    /// <summary>Order 0x19: 1 joust, 2 port, 3 starboard, 4 circle, 5 behind, 6 hit and run, 8 in front; 0 none.</summary>
    public int Attack { get; init; }
    /// <summary>Order 0x1b: 1 shields, 2 weapons, 3 engines, 4 transporters; 0 none.</summary>
    public int Target { get; init; }
    /// <summary>Order 0x1a: 5000, 10000, 15000; 0 none.</summary>
    public int Range { get; init; }
    public bool PoweredDown { get; init; }
    public bool Guarding { get; init; }
    public bool CanCloak { get; init; }
    public bool Cloaked { get; init; }
    public bool CanBoostShields { get; init; }
    public bool ShieldsBoosted { get; init; }
    public bool CanSweep { get; init; } = true;
    public bool TorpedoesArmed { get; init; } = true;
    public bool PhasersArmed { get; init; } = true;
    /// <summary>Charge of the two torpedo rows (fore, aft) and of up to six phaser banks; null: the ship has none.</summary>
    public float[]? Torpedoes { get; init; }
    public float[]? Phasers { get; init; }
    /// <summary>Command, engineering, security on board / away.</summary>
    public int[] Crew { get; init; } = [0, 0, 0];
    public int[] CrewAway { get; init; } = [0, 0, 0];
    public int Race { get; init; }
    /// <summary>A boarding fight on this ship; Theirs 0 when there is none.</summary>
    public (int Ours, int Theirs, Color Our, Color Their) Fight { get; init; }
    public IReadOnlyList<HudCargo> Cargo { get; init; } = [];
}

/// <param name="Icon"><see cref="Formats.Roster.Device.Icon"/></param>
/// <param name="Seconds">time left while it is in use</param>
/// <param name="Away">sent to the target</param>
public readonly record struct HudCargo(string Name, int Icon, int Seconds = 0, bool Away = false);

/// <param name="Value">of the largest value in the game, like <paramref name="Max"/></param>
public readonly record struct HudBar(float Value, float Max);

/// <param name="Bars">weapons, shields, engines, hull, crew, transporter; empty for anything but ships</param>
/// <param name="Level">class number behind the name, 0 none</param>
/// <param name="Habitable">planet with an atmosphere</param>
public sealed record HudObject(string Name, int Level, IReadOnlyList<HudBar> Bars, bool Habitable = false);

/// <param name="Color">of its owner</param>
/// <param name="Problems">string ids 0x495..0x49c why beaming is impossible, empty: ready</param>
/// <param name="Crew">-1 unknown</param>
public sealed record HudTransport(Color Color, IReadOnlyList<int> Problems, int Crew = -1)
{
    public int Race { get; init; }
    public bool Foe { get; init; }
    /// <summary>The target's shields keep everything out.</summary>
    public bool Shielded { get; init; }
    /// <summary>Own people on the target by kind, not yet marked for fetching.</summary>
    public int[] Own { get; init; } = [0, 0, 0];
    /// <summary>A boarding fight on the target: people of the player's side and of the other, 0 0 when there is none.</summary>
    public (int Ours, int Theirs, Color Our, Color Their) Fight { get; init; }
    public IReadOnlyList<HudCargo> Cargo { get; init; } = [];
}

/// <summary>Order of the pictures from 0xbf14, three entries each.</summary>
public enum HudIcon { Ship, Nebula, Planet, Star, Unknown, UnknownPulse, Dot, Camera, Objective1, Objective2, Objective3, Objective4, Nav, Exit }

/// <param name="Position">world x, z</param>
/// <param name="Size">radius in world units; nebulae and planets scale with it</param>
/// <param name="Heading">radians clockwise from +z</param>
/// <param name="Range">sensor or weapon range, drawn as a circle; 0 none</param>
public readonly record struct HudBlip(int Id, HudIcon Icon, Vector2 Position, Color Color, float Size = 0, float Heading = 0, float Range = 0, bool Selected = false);

/// <summary>An order to the selected ships: code and values of the engine's 0x4824e0.</summary>
public readonly record struct HudOrder(int Code, float A = 0, float B = 0, float C = 0)
{
    public override string ToString() => $"{Code:x}({A}, {B}, {C})";
}

/// <summary>The player has to click a target next (0x438e40).</summary>
public enum HudPick { None, Scan = 1, Transport = 2, Guard = 4 }
