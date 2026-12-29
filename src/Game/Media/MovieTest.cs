using Godot;

namespace DW.Game;

/// <summary>Development: --screen=MovieTest --movie=IntroDS9</summary>
public partial class MovieTest : Control
{
    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var p = new MoviePlayer();
        AddChild(p);
        p.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        p.Finished += () =>
        {
            GD.Print($"film finished at {p.Elapsed:f2} s, worst drift {p.WorstDrift * 1000:f0} ms");
            GetTree().Quit();
        };
        p.Play(Main.Arg("movie") ?? "IntroDS9");
    }
}
