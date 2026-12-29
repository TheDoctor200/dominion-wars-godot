using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>Results of a campaign mission (screen 13, 0x4730a0 / 0x4740a0). Books the earned credits and what the captains have become.</summary>
public sealed partial class ResultsPage : Page
{
    readonly MissionResult _result;
    readonly Briefing _b = Screens.Briefing();
    readonly Roster _r = Screens.Roster;
    readonly FleetSlot[] _fleet = [.. Screens.State.Fleet.Where(f => f.Ship >= 0 && f.Captain >= 0)];
    readonly int _credits, _experience, _total;
    readonly float[] _oldSkill;
    readonly int[] _earned;
    int _medal = -1;                     // the big commendation at the left: the one under the mouse, else the last given
    int _first;

    public ResultsPage(MissionResult result)
    {
        _result = result;
        var c = Screens.State;
        for (int i = 0; i < _b.Objectives.Count; i++) if (State(i) == ObjectiveState.Done) _credits += _b.Objectives[i].Credits;
        _credits += result.Ships.Sum(s => s.Credits);
        c.Credits += _credits;
        var before = new Dictionary<int, Roster.Captain>(c.Captains);
        (_oldSkill, _earned) = (new float[_fleet.Length], new int[_fleet.Length]);
        for (int i = 0; i < _fleet.Length; i++)
        {
            int captain = _fleet[i].Captain;
            var (s, old) = (Of(i), c.Captain(captain));
            (c.Captains[captain], _earned[i], int medals) = _r.Reward(old, _r.Ships[_fleet[i].Ship], s.Survived, s.XpCount, s.XpPoints);
            _oldSkill[i] = old.Tactical;
            for (int k = 0; k < medals; k++)
            {
                int id = _medal = c.Captains[captain].Abilities[^(k + 1)];
                int picture = _r.Abilities.Find(a => a.Id == id)!.Picture;
                Add(new Widget { Id = 0x4b2 + 2 * i + k, X = 250 + 93 * i + 32 * k, Y = 475, W = 24, H = 24, Tip = " ", Draw = w =>
                {
                    Pic(0xb279 + picture, w.X, w.Y, 0xb272);
                    if (w.Hover) _medal = id;
                } });
            }
        }
        _experience = _earned.Sum();
        // the total counts what the fleet is worth, because it can be sold before the next mission
        _total = c.Credits + _fleet.Sum(f => _r.Ships[f.Ship].Cost + f.Devices.Sum(d => _r.Devices[d].Cost) + _r.CostOf(c.Captain(f.Captain)));
        Tag(0x4ac, 7, 2, 855, () => Screens.Open(new MessageDialog(S[1145] + "?", () => Screens.Goto(ScreenId.MainMenu))));
        // the original keeps credits and experience of the discarded attempt
        Tag(0x4ad, 62, 2, 1252, () => { c.Credits -= _credits; c.Captains = before; Screens.Launch(); });
        Tag(0x4ae, 117, 5, 1253, Next);
        void Tag(int id, int y, int entry, int text, Action click) =>
            Add(new Widget { Id = id, X = 3, Y = y, Pic = 0xb000 + entry, Text = S[text], Font = 6, Ty = 10, Color = Colors.Black, Click = click });
    }

    // the ships' columns get wider at both sides of what stands in them
    static readonly Band[] bands =
    [
        new(155, new(210, 2), new(550), new(640)), new(258, new(210, 2), new(550), new(760)), new(308, new(195, 2), new(550), new(740)),
        new(600, new(256), new(314), new(347), new(402), new(440), new(497), new(533), new(590), new(626), new(683), new(718), new(778)),
    ];
    protected override Band[] Bands => bands;

    ObjectiveState State(int i) => i < _result.Objectives.Count ? _result.Objectives[i] : ObjectiveState.Open;

    ShipResult Of(int i) => i < _result.Ships.Count ? _result.Ships[i] : new(true, 0, new int[17], new float[17]);

    void Next()
    {
        var c = Screens.State;
        // 0x473510: the captain of a lost ship is paid back and leaves the slot; the ship stays
        for (int i = 0; i < _fleet.Length; i++)
            if (!Of(i).Survived) { c.Credits += _r.CostOf(c.Captain(_fleet[i].Captain)); _fleet[i].Captain = -1; }
        if (++c.Mission < Screens.Strings.Campaigns[c.Side].Length) { Screens.Goto(ScreenId.Briefing); return; }
        // campaign won: its closing movie, then the credits (0x473690)
        int movie = c.Side == 1 ? 0x5cd : 0x5cb;
        if (Screens.PlayMovie != null) Screens.PlayMovie(movie, () => Screens.Goto(ScreenId.Credits)); else Screens.Goto(ScreenId.Credits);
    }

    protected override void Wheel(int lines) => _first = Math.Clamp(_first + lines, 0, Math.Max(0, _b.Objectives.Count - 3));
    public override void Key(InputEventKey e) { if (e.Keycode == Godot.Key.Escape) Widgets[0].Click!(); }

    protected override void Paint()
    {
        Back(0xb000);
        for (int n = 0; n < 3 && _first + n < _b.Objectives.Count; n++) Objective(_first + n, 51 + 68 * n);

        Text(5, "Rank", 107, 452, 0xffffff);
        Text(5, "Commendations", 107, 475, 0xffffff);
        Text(5, S[0x4f3], 107, 498, 0xffffff);
        Text(5, S[0x4f5], 107, 521, 0xffffff);
        Text(5, S[0x4f6], 107, 544, 0xffffff);
        Text(5, "Ships destroyed", 107, 567, 0xffffff);
        Text(4, S[0x4f7], 220, 517, 0x13a0a4);
        Text(4, S[0x4f8], 220, 529, 0x46dbeb);
        for (int i = 0; i < _fleet.Length; i++) Ship(i, i * 93);
        if (_r.Abilities.Find(a => a.Id == _medal) is { } m)
        {
            Pic(0xb29d + m.Picture, 102, 338, 0xb272);
            Text(6, S[m.Name], 165, 319, 0x994e1d, 1);
            Box(4, S[m.Name], 161, 346, 72, 79, 0x994e1d, 11);     // the original has no description either
        }

        Text(8, S[1115], 790, 12, 0x18b418, 2);
        Text(6, "Credits earned", 432, 132, 0x60ef59);
        Text(6, "Experience earned", 783, 132, 0xf10032, 2);
        Text(6, "Credits available", 432, 192, 0x60ef59);
        Text(9, _credits.ToString(), 432, 51, 0x18b418);
        Text(9, _experience.ToString(), 783, 50, 0xf10032, 2);
        double t = Math.Min(1, Time / 2);           // counts up in 120 ticks
        Text(7, ((int)(_total * t)).ToString(), 720, 190, 0xff0018);
        Pic(0xb00b, 585, 189);
        PicPart(0xb00c, 585, 189, new Rect2(0, 0, (float)(109 * t), 22));
    }

    void Objective(int i, int y)
    {
        var o = _b.Objectives[i];
        int k = (int)o.Kind;
        Spread(0xb010, 108, y);
        Pic(0xb00d + k, 118, y + 8);
        Fix = (Shift(165, y) + Shift(264, y)) / 2;      // middle of the text's box
        Text(5, S[0x4f9 + k], 215, y + 2, 0x8a6024, 1);
        Fix = null;
        Box(4, o.Text, 165, y + 17, 99, 42, 0x8a6024, 13);
        var (text, color) = State(i) switch
        {
            ObjectiveState.Done => (0x4ee, 0x18a818u), ObjectiveState.Failed => (0x4ef, 0xbc1818u), _ => (0x4f0, 0x8a6024u),
        };
        if (State(i) == ObjectiveState.Done) Text(7, o.Credits.ToString(), 397, y + 36, 0x646464, 2);
        Text(7, S[text], 397, y + 8, color, 2);
    }

    void Ship(int i, int x)
    {
        var f = _fleet[i];
        var c = Screens.State.Captain(f.Captain);
        var s = Of(i);
        const uint gold = 0x8a6024;
        Text(5, S[_r.Ships[f.Ship].Name], x + 240, 312, gold);
        var rank = UiArt.Get(0xb26c + c.Rank, 0xb200);
        Fix = Shift(x + 327, 450);
        Pic(0xb26c + c.Rank, x + 327 - rank.W, 450, 0xb200);
        Fix = Shift(x + 284, 450);
        Text(4, S[c.ShortName], x + 284, 390, gold, 1);
        Text(5, _earned[i].ToString(), x + 284, 498, gold, 1);
        Text(5, s.Credits.ToString(), x + 284, 543, gold, 1);
        Text(5, s.XpCount[(int)DW.Sim.Xp.ShipDestroyed].ToString(), x + 284, 567, gold, 1);
        Pic(0x901 + f.Ship, x + 246, 328, 0x900);
        if (!s.Survived) Text(5, S[1474], x + 284, 330, 0xff3232, 1);
        var p = UiArt.Get(0xb01 + c.Portrait, 0xb00);
        Pic(0xb01 + c.Portrait, x + 284 - p.W / 2, 403, 0xb00);
        PicPart(0xb01c, x + 249, 519, new Rect2(0, 0, _oldSkill[i] * 0.8f, 9));
        PicPart(0xb01d, x + 249, 528, new Rect2(0, 0, c.Tactical * 0.8f, 9));
        Fix = null;
    }
}
