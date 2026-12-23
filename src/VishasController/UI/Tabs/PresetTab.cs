namespace VishasController.UI.Tabs;

/// <summary>
/// 시냅스 › 프리셋 하위 탭: 프리셋 목록과 "+ 프리셋 추가"(명세 10 §3.1·§3.3).
/// 줄 = ▶ 적용 버튼, 이름과 구성, 키 편집 버튼, 시작 프리셋이면 S 블록, ⚙️.
/// </summary>
public sealed class PresetTab : UserControl
{
    static readonly Color AppliedBack = Color.FromArgb(214, 232, 252);   // 마지막으로 적용한 프리셋 줄 배경(§3.3)
    const int SquareSize = 28;   // ⚙️ 버튼과 S 블록의 한 변

    /// <summary>줄의 공간 글자(`room`, `room › 왕좌의 방`, 명세 12 §5.5c)를 만든다</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<PresetSetting, string> SpaceText { get; set; } = p => p.Space;

    readonly Panel _list = new() { Dock = DockStyle.Fill, AutoScroll = true };
    IReadOnlyList<string>? _characterIds;   // 받은 Vishamos 캐릭터·공간 목록. 못 받았으면 null("매칭 안 됨"을 붙이지 않는다, 명세 10 §3.1b)
    IReadOnlyList<string>? _spaceIds;

    /// <summary>줄의 ⚙️를 눌렀을 때</summary>
    public event Action<PresetSetting>? EditClicked;

    /// <summary>줄의 키 편집 버튼을 눌렀을 때(명세 10 §3.1a)</summary>
    public event Action<PresetSetting>? KeyEditClicked;

    /// <summary>줄의 ▶를 눌렀을 때(명세 10 §2.8)</summary>
    public event Action<PresetSetting>? ApplyClicked;

    /// <summary>"+ 프리셋 추가"를 눌렀을 때</summary>
    public event Action? AddClicked;

    /// <summary>줄의 ☆를 눌러 프리셋의 Favorite를 바꿨을 때(명세 16 §3)</summary>
    public event Action? FavoriteChanged;

    public PresetTab()
    {
        var add = new Button { Text = "+ 프리셋 추가", Dock = DockStyle.Bottom, AutoSize = true };
        add.Click += (_, _) => AddClicked?.Invoke();
        Controls.Add(_list);
        Controls.Add(add);
    }

    /// <summary>받은 캐릭터 목록. 줄은 다음 SetPresets에서 다시 그린다</summary>
    public void SetCharacterIds(IReadOnlyList<string>? ids) => _characterIds = ids;

    /// <summary>받은 공간 목록. 줄은 다음 SetPresets에서 다시 그린다</summary>
    public void SetSpaceIds(IReadOnlyList<string>? ids) => _spaceIds = ids;

    /// <summary>목록을 다시 그린다. lastApplied 줄은 배경색을 바꾼다(Mod-19가 적용한 프리셋을 넘긴다).</summary>
    /// <param name="keyEditEnabled">그 프리셋의 키 편집 버튼을 켤지(캐릭터가 비었을 때만 끔, 명세 10 §3.1a)</param>
    public void SetPresets(IReadOnlyList<PresetSetting> presets, PresetSetting? lastApplied, Func<PresetSetting, bool> keyEditEnabled)
    {
        _list.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        // Dock.Top은 나중에 넣은 것이 위에 오므로 거꾸로 넣는다
        for (var i = presets.Count - 1; i >= 0; i--) _list.Controls.Add(CreateRow(presets[i], presets[i] == lastApplied, keyEditEnabled(presets[i])));
        _list.ResumeLayout();
    }

    Control CreateRow(PresetSetting p, bool applied, bool keyEditEnabled)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 6, RowCount = 1,
            BackColor = applied ? AppliedBack : Color.Transparent,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));   // ☆
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));

        row.Controls.Add(FavoriteButton.Create(p.Favorite, () =>
        {
            p.Favorite = !p.Favorite;
            FavoriteChanged?.Invoke();
            return p.Favorite;
        }), 0, 0);

        var apply = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize) };
        apply.Click += (_, _) => ApplyClicked?.Invoke(p);
        row.Controls.Add(apply, 1, 0);

        var scene = p.SceneName == "" ? PresetEditForm.NoChange : p.SceneName;
        var character = p.Character == "" ? PresetEditForm.NoChange : Matching.Label(p.Character, Matching.Unmatched(_characterIds, p.Character));
        var space = p.Space == "" ? "" : $" / Sp - {Matching.Label(SpaceText(p), Matching.Unmatched(_spaceIds, p.Space))}";
        row.Controls.Add(new Label
        {
            Text = $"{p.Name}  [OBS - {scene} / Vm - {character}{space}]",
            Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        }, 2, 0);

        var keys = new Button { Text = "K", Size = new Size(SquareSize, SquareSize), Enabled = keyEditEnabled };
        new ToolTip().SetToolTip(keys, "키 편집");
        keys.Click += (_, _) => KeyEditClicked?.Invoke(p);
        row.Controls.Add(keys, 3, 0);

        if (p.Start)
            row.Controls.Add(new Label
            {
                Text = "S", Size = new Size(SquareSize, SquareSize), TextAlign = ContentAlignment.MiddleCenter,
                BorderStyle = BorderStyle.FixedSingle,   // 표시만 하는 장식(클릭 동작 없음, §3.3)
            }, 4, 0);

        var edit = new Button { Text = "⚙️", Size = new Size(SquareSize, SquareSize) };
        edit.Click += (_, _) => EditClicked?.Invoke(p);
        row.Controls.Add(edit, 5, 0);
        return row;
    }
}
