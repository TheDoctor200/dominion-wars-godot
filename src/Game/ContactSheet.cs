using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game;

/// <summary>Development screen: --screen=ContactSheet --group=N shows every material of an archive group.</summary>
public partial class ContactSheet : HFlowContainer
{
    public override void _Ready()
    {
        Size = GetViewport().GetVisibleRect().Size;
        int g = int.Parse(Main.Arg("group") ?? "28");
        var group = Main.Data.Art.Groups[g];
        for (int i = 0; i < group.Length; i++)
        {
            if (group[i].Type != ResType.Material) continue;
            var m = MaterialDef.Parse(Main.Data.Art.Read(g, i));
            var box = new VBoxContainer();
            box.AddChild(new TextureRect { Texture = Textures.Get(m, mipmaps: false).Texture });
            box.AddChild(new Label { Text = $"{i} {m.Name} {m.Flags:x}" });
            AddChild(box);
        }
    }
}
