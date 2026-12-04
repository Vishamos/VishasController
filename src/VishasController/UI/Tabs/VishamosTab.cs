namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 탭: 하위 탭 "캐릭터"(명세 11), "공간"(장면 목록 + 선택 버튼, 비활성)(명세 03 §3.6), "설정"(명세 07).
/// </summary>
public sealed class VishamosTab : UserControl
{
    /// <summary>"캐릭터" 하위 탭</summary>
    public VishamosCharacterTab Character { get; } = new() { Dock = DockStyle.Fill };

    /// <summary>"설정" 하위 탭</summary>
    public VishamosSettingsTab Settings { get; } = new() { Dock = DockStyle.Fill };

    public VishamosTab()
    {
        var sub = new TabControl { Dock = DockStyle.Fill };

        var characters = new TabPage("캐릭터") { UseVisualStyleBackColor = true };
        characters.Controls.Add(Character);

        var space = new TabPage("공간") { UseVisualStyleBackColor = true };
        var scenes = new GroupBox { Text = "장면 [Vishamos-Space]", Dock = DockStyle.Fill };
        scenes.Controls.Add(new ListBox { Dock = DockStyle.Fill, Enabled = false });
        var sceneButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        sceneButtons.Controls.Add(new Button { Text = "선택", AutoSize = true, Enabled = false });
        scenes.Controls.Add(sceneButtons);
        space.Controls.Add(scenes);

        var settings = new TabPage("설정") { UseVisualStyleBackColor = true };
        settings.Controls.Add(Settings);

        sub.TabPages.Add(characters);
        sub.TabPages.Add(space);
        sub.TabPages.Add(settings);
        Controls.Add(sub);
    }
}
