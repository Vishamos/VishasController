namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 탭: 하위 탭 "캐릭터"(명세 11), "공간"(명세 12), "설정"(명세 07).
/// </summary>
public sealed class VishamosTab : UserControl
{
    /// <summary>"공간" 하위 탭</summary>
    public VishamosSpaceTab Space { get; } = new() { Dock = DockStyle.Fill };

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
        space.Controls.Add(Space);

        var settings = new TabPage("설정") { UseVisualStyleBackColor = true };
        settings.Controls.Add(Settings);

        sub.TabPages.Add(characters);
        sub.TabPages.Add(space);
        sub.TabPages.Add(settings);
        Controls.Add(sub);
    }
}
