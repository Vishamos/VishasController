namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 탭: 하위 탭 "캐릭터"(명세 11), "의상"(명세 13), "공간"(명세 12), "UI"(명세 18), "설정"(명세 07).
/// </summary>
public sealed class VishamosTab : UserControl
{
    /// <summary>"공간" 하위 탭</summary>
    public VishamosSpaceTab Space { get; } = new() { Dock = DockStyle.Fill };

    /// <summary>"캐릭터" 하위 탭</summary>
    public VishamosCharacterTab Character { get; } = new() { Dock = DockStyle.Fill };

    /// <summary>"의상" 하위 탭</summary>
    public VishamosOutfitTab Outfit { get; } = new() { Dock = DockStyle.Fill };

    /// <summary>"UI" 하위 탭</summary>
    public VishamosUiTab Ui { get; } = new() { Dock = DockStyle.Fill };

    /// <summary>"설정" 하위 탭</summary>
    public VishamosSettingsTab Settings { get; } = new() { Dock = DockStyle.Fill };

    readonly Label _notice = new()
    {
        Dock = DockStyle.Top, AutoSize = true, Visible = false, Padding = new Padding(6, 4, 6, 4),
        BackColor = Color.FromArgb(255, 244, 206),
    };

    /// <summary>Vishamos(11) 연결 수. 둘 이상이면 하위 탭 위에 한 줄을 보이고 아니면 숨긴다(명세 07 §1.9)</summary>
    public void SetConnections(int count)
    {
        _notice.Text = $"Vishamos {count}개 연결됨: 값이 섞여 보일 수 있습니다";
        _notice.Visible = count >= 2;
    }

    readonly TabControl _sub = new() { Dock = DockStyle.Fill };

    /// <summary>그 화면이 있는 하위 탭을 고른다(덱의 ⚙)</summary>
    public void ShowSub(UserControl content)
    {
        if (content.Parent is TabPage page) _sub.SelectedTab = page;
    }

    public VishamosTab()
    {
        var sub = _sub;
        ListTimer.Watch(sub);

        var characters = new TabPage("캐릭터") { UseVisualStyleBackColor = true };
        characters.Controls.Add(Character);

        var outfit = new TabPage("의상") { UseVisualStyleBackColor = true };
        outfit.Controls.Add(Outfit);

        var space = new TabPage("공간") { UseVisualStyleBackColor = true };
        space.Controls.Add(Space);

        var ui = new TabPage("UI") { UseVisualStyleBackColor = true };
        ui.Controls.Add(Ui);

        var settings = new TabPage("설정") { UseVisualStyleBackColor = true };
        settings.Controls.Add(Settings);

        sub.TabPages.Add(characters);
        sub.TabPages.Add(outfit);
        sub.TabPages.Add(space);
        sub.TabPages.Add(ui);
        sub.TabPages.Add(settings);
        Controls.Add(sub);
        Controls.Add(_notice);   // 위쪽 도킹은 나중에 넣은 것이 먼저 자리를 잡는다(하위 탭 위에 놓임)
    }
}
