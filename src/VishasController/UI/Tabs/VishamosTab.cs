namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 탭: 하위 탭 "캐릭터"(비어 있음)와 "공간"(장면 목록 + 선택 버튼, 비활성)(명세 02 §3.6).
/// </summary>
public sealed class VishamosTab : UserControl
{
    public VishamosTab()
    {
        var sub = new TabControl { Dock = DockStyle.Fill };

        var characters = new TabPage("캐릭터") { UseVisualStyleBackColor = true };

        var space = new TabPage("공간") { UseVisualStyleBackColor = true };
        var scenes = new GroupBox { Text = "장면 [Vishamos-Space]", Dock = DockStyle.Fill };
        scenes.Controls.Add(new ListBox { Dock = DockStyle.Fill, Enabled = false });
        var sceneButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        sceneButtons.Controls.Add(new Button { Text = "선택", AutoSize = true, Enabled = false });
        scenes.Controls.Add(sceneButtons);
        space.Controls.Add(scenes);

        sub.TabPages.Add(characters);
        sub.TabPages.Add(space);
        Controls.Add(sub);
    }
}
