using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>Invented state to show and try the HUD without a mission: two ships that obey the orders at once.</summary>
public sealed class DummyHudModel : IHudModel
{
    static readonly Color Federation = Page.Rgb(0x576dff), Dominion = Page.Rgb(0xb4b6b5);
    readonly List<HudShip> _fleet = [];
    readonly List<string> _names = [];
    readonly Color _color;
    int _active;

    public DummyHudModel(int side)
    {
        var roster = Screens.Roster;
        _color = side == 0 ? Federation : Dominion;
        var offer = roster.Available(side, 0);
        // Sabre and Escort, Hideki and Galor
        int[] ships = [side == 0 ? 22 : 9, side == 0 ? 1 : 2];
        for (int i = 0; i < 2; i++)
        {
            var captain = roster.Captains[offer.Captains[i]];
            _names.Add(Screens.Strings[roster.Ships[ships[i]].Name]);
            _fleet.Add(new HudShip(i + 1, new HudHull(ships[i], Engine1: 1 - 0.6f * i, Fore: 1 - 0.3f * i), Screens.Strings[captain.ShortName], captain.Portrait)
            {
                Selected = i == 0, Speed = HudSpeed.Half, OrderedSpeed = HudSpeed.Full, Torpedoes = [1, 1], Phasers = [1, 1, 0.4f],
                Crew = [5, 20, 20], CrewAway = [1, 0, 0], CanCloak = i == 1, CanBoostShields = true, Damaged = i == 1 ? HudDamage.Engines : 0,
                Cargo = [.. roster.Devices.Where(d => d.Crew is < 5 or > 7 && d.Icon >= 0 && d.Cost > 0).Take(3).Select((d, n) => new HudCargo(Screens.Strings[d.Name], d.Icon, n * 5))],
            });
        }
    }

    public IReadOnlyList<HudShip> Fleet => _fleet;
    public HudShip? Active => _fleet[_active];
    public HudObject? Shown => new(_names[_active], Screens.Roster.Ships[Active!.Hull.Class].Class, [new(0.34f, 0.34f), new(0.5f, 0.66f), new(0.3f, 0.3f), new(0.27f, 0.27f), new(0.11f, 0.11f), new(0.25f, 0.25f)]);
    public HudHull? Enemy => new(_fleet[1].Hull.Class, Command: 0.5f, Fore: 0.5f, Aft: 0.2f, Arcs: 6);
    public HudTransport? Transport => new(Page.Rgb(0xcf3637), [0x495], 60);
    public IReadOnlyList<HudBlip> Blips { get; } =
    [
        new(10, HudIcon.Nebula, new(-30000, 40000), Page.Rgb(0xffffff), 90000),
        new(11, HudIcon.Planet, new(75000, -30000), Page.Rgb(0xd67b39), 9000),
        new(1, HudIcon.Ship, new(0, -95000), Federation, Range: 40000, Selected: true),
        new(12, HudIcon.Ship, new(45000, 60000), Page.Rgb(0xcf3637), Heading: 2),
        new(13, HudIcon.Objective1, new(-65000, 10000), Colors.White),
    ];
    public Vector2 MapCenter => Vector2.Zero;
    public Vector2 Camera => new(0, -95000);
    public float CameraHeading => 0;
    public float MapRadius => 128000;
    public IReadOnlyList<(string Text, Color Color)> Messages { get; } = [("Objective one", Page.Rgb(0xdcdc00)), ("Objective two", Page.Rgb(0xdcdc00))];

    public void Select(int id)
    {
        _active = Math.Max(0, _fleet.FindIndex(s => s.Id == id));
        for (int i = 0; i < _fleet.Count; i++) _fleet[i] = _fleet[i] with { Selected = i == _active };
    }

    public void Apply(HudOrder o)
    {
        var s = _fleet[_active];
        _fleet[_active] = o.Code switch
        {
            1 => s with { OrderedSpeed = o.A switch { 0 => HudSpeed.Stop, 1.5f => HudSpeed.Quarter, 3 => HudSpeed.Half, _ => HudSpeed.ThreeQuarters } },
            2 => s with { OrderedSpeed = HudSpeed.Full },
            3 => s with { OrderedSpeed = HudSpeed.Warp },
            0x10 => s with { Stance = (int)o.A },
            0x19 => s with { Attack = (int)o.A },
            0x1a => s with { Range = (int)o.A },
            0x1b => s with { Target = (int)o.A },
            0x1c => s with { PoweredDown = o.A == 3 },
            0x1d => s with { Hull = s.Hull with { Split = o.A } },
            0x1e => s with { Cloaked = o.A == 1 },
            0x1f => s with { TorpedoesArmed = o.A == 1 },
            0x20 => s with { PhasersArmed = o.A == 1 },
            0x21 => s with { ShieldsBoosted = o.A == 1 },
            _ => s,
        };
    }
}
