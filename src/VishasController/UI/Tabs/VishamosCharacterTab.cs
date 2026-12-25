using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 › 캐릭터 하위 탭(명세 11 §1): 캐릭터 목록과 줄마다 ▶ 전환. 키 편집은 프리셋 탭 줄에서 연다(명세 10 §3.1a).
/// 연결 상태·config.get 답은 설정 하위 탭과 같은 값을 받아 각자 자기 칸을 맞춘다. 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// </summary>
public sealed class VishamosCharacterTab : UserControl
{
    static readonly Color CurrentBack = Color.FromArgb(214, 232, 252);   // 지금 Vishamos 캐릭터 줄 배경(프리셋 탭 적용 줄과 같은 색)
    const int SquareSize = 28;   // 프리셋 탭 ▶ 버튼과 같은 크기
    // Dock이 Fill이면 탭의 남는 높이를 받아 마지막 줄이 늘어난다
    readonly TableLayoutPanel _list = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(9, 3, 9, 3) };
    readonly Font _rowFont = new(FontFamily.GenericMonospace, Control.DefaultFont.SizeInPoints);
    readonly Button _refresh;

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null(§1.5)
    IReadOnlyList<VishamosCharacter>? _characters;
    string? _listKey;   // 지금 그려진 목록의 내용 요약. 같으면 다시 그리지 않는다(§1.4a)
    DeckSettings _deck = new();   // 즐겨찾기. 설정의 객체를 그대로 받아 ☆가 고친다

    /// <summary>무기 줄의 ☆를 눌러 즐겨찾기를 바꿨을 때(명세 16 §3)</summary>
    public event Action? FavoriteChanged;

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>캐릭터 목록에서 지금과 다른 줄을 골랐을 때. 인자는 캐릭터 id와 움직임(§1.2b)</summary>
    public event Action<string, string>? CharacterChosen;

    /// <summary>무기 목록에서 ▶를 눌렀을 때. 인자는 누른 뒤의 주무기·보조무기(null은 맨손·없음)와 주무기 쪽을 눌렀는지(§1.4b)</summary>
    public event Action<string?, string?, bool>? WeaponChosen;

    public VishamosCharacterTab()
    {
        // ⟳는 명세 07 §1.2a와 같은 정사각형 아이콘 버튼
        var iconFont = new Font(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = iconFont, Enabled = false, Anchor = AnchorStyles.Right };
        var side = _refresh.GetPreferredSize(Size.Empty).Height;
        _refresh.Size = new Size(side, side);
        new ToolTip().SetToolTip(_refresh, "새로 고침");
        _refresh.Click += (_, _) => Reload();

        // 목록 머리: 왼쪽에 "캐릭터", 오른쪽 끝에 ⟳(§1.2)
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "캐릭터", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, 0);
        top.Controls.Add(_refresh, 1, 0);

        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(6) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(top);
        root.Controls.Add(_list);
        Controls.Add(root);

        VisibleChanged += (_, _) => { if (Visible) Reload(); };   // 캐릭터 하위 탭이 보이게 될 때(§1.6 ①)
        UpdateView();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>☆가 고칠 즐겨찾기(설정 객체)를 정한다(명세 16 §3.5)</summary>
    public void SetDeck(DeckSettings deck) => _deck = deck;

    /// <summary>탭 밖(MCP)에서 즐겨찾기를 바꿨을 때. 목록 요약에는 ☆가 없어 요약을 버리고 다시 그린다</summary>
    public void RefreshStars()
    {
        _listKey = null;
        UpdateView();
    }

    /// <summary>서버가 알려 준 11의 연결 상태. 연결이 없다가 생기면 보이는 동안 다시 읽고(§1.6 ②), 없어지면 받은 답을 잊는다(§1.5)</summary>
    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected) _config = null;
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>Vishamos의 config.get 답(config.set 뒤의 답 포함). 고른 줄을 맞춘다(§1.7)</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _config = config;
        UpdateView();
    }

    /// <summary>characters.get 답(연결이 없어 비웠으면 null). 캐릭터 목록을 맞춘다(§1.2a)</summary>
    public void SetCharacters(IReadOnlyList<VishamosCharacter>? characters)
    {
        _characters = characters;
        UpdateView();
    }

    // ── 화면 ────────────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    void Reload()
    {
        if (IsConnected) GetRequested?.Invoke();
    }

    /// <summary>§1.2a 캐릭터 목록, §1.4 무기 목록(의상 목록은 의상 하위 탭으로 옮겼다, §1.4e). 줄마다 ▶ 버튼(프리셋 탭 ▶와 같은 모양), 지금 Vishamos 값의 줄은 배경을 바꾼다. enabled가 false면 버튼 모두 비활성(§1.5).
    /// 보이는 것이 전과 같으면 다시 그리지 않는다(§1.4a)</summary>
    void UpdateList(VishamosConfig? config, bool enabled)
    {
        var currentChar = _characters?.FirstOrDefault(c => c.Id == config?.Character);
        var mains = WeaponCombos.MainSets(currentChar).Where(s => s.Weapon != null).ToList();   // 맨손은 맨 위에 따로 둔다
        var subs = WeaponCombos.SubSets(currentChar);
        var key = string.Join("|", enabled, config?.Character, config?.Motion, config?.WeaponPresent, config?.Weapon, config?.SubWeaponPresent, config?.SubWeapon,
            _characters == null ? "-" : string.Join("\n", _characters.Select(c => $"{c.Id}:{string.Join(",", c.Motions)}")),
            currentChar == null ? "-" : string.Join("\n", mains.Select(s => $"{s.Name}:{s.Weapon}:{s.AllowSub}")),
            currentChar == null ? "-" : string.Join("\n", subs.Select(s => $"{s.Name}:{s.Weapon}")));
        if (key == _listKey) return;
        _listKey = key;

        _list.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        _list.RowStyles.Clear();
        if (_characters is { } characters)
        {
            // (체형, 움직임) 쌍마다 한 줄. motions가 빈 캐릭터(규약 위반)는 트래킹 한 줄로 보인다
            foreach (var c in characters)
                foreach (var motion in c.Motions.Count > 0 ? c.Motions : [VishamosMotion.Tracking])
                    AddRow(c.Id, motion, $"{c.Id,-16} {VishamosMotion.Label(motion)}", config, enabled);
        }
        else if (config?.Character is { } only) AddRow(only, config.Motion, $"{only,-16} {(config.Motion == null ? "" : VishamosMotion.Label(config.Motion))}".TrimEnd(), config, enabled);
        else AddRow(null, null, "캐릭터 목록을 받지 못했습니다", config, enabled);

        if (currentChar == null)
        {
            AddItemRow("무기 목록을 받지 못했습니다", false, false, null);
        }
        else
        {
            var curMain = config?.Weapon;
            var curSub = config?.SubWeapon;
            // 강조된 주무기가 보조무기를 들 수 없으면 보조무기 ▶는 모두 비활성(§1.4b). 맨손이거나 목록에 없으면 들 수 있다고 본다
            bool subAllowed = curMain == null || (mains.FirstOrDefault(s => s.Weapon == curMain)?.AllowSub ?? true);

            AddHeader("주무기");
            var character = currentChar.Id;
            AddItemRow("맨손", config?.WeaponPresent == true && curMain == null, enabled, () => WeaponChosen?.Invoke(null, curSub, true), WeaponStar(_deck.Weapons, character, ""));
            foreach (var m in mains)
            {
                var weapon = m.Weapon;
                AddItemRow(m.Name, config?.WeaponPresent == true && curMain == weapon, enabled, () => WeaponChosen?.Invoke(weapon, m.AllowSub ? curSub : null, true), WeaponStar(_deck.Weapons, character, weapon ?? ""));
            }

            AddHeader("보조무기");
            AddItemRow("없음", config?.SubWeaponPresent == true && curSub == null, enabled && subAllowed, () => WeaponChosen?.Invoke(curMain, null, false), WeaponStar(_deck.SubWeapons, character, ""));
            foreach (var s in subs)
            {
                var weapon = s.Weapon;
                AddItemRow(s.Name, config?.SubWeaponPresent == true && curSub == weapon, enabled && subAllowed, () => WeaponChosen?.Invoke(curMain, weapon, false), WeaponStar(_deck.SubWeapons, character, weapon ?? ""));
            }
        }
        _list.ResumeLayout();
    }

    void AddHeader(string text) =>
        _list.Controls.Add(new Label { Text = text, AutoSize = true, Margin = new Padding(3, 8, 3, 3) });

    void AddRow(string? id, string? motion, string text, VishamosConfig? config, bool enabled)
    {
        bool current = id != null && id == config?.Character && motion == config.Motion;   // 캐릭터와 움직임이 모두 같은 줄(§1.2a)
        AddItemRow(text, current, enabled && id != null && motion != null && !current,
            () => { if (id != null && motion != null) CharacterChosen?.Invoke(id, motion); });   // 줄 자체를 누르는 것은 아무것도 보내지 않는다(§1.2b)
    }

    Button WeaponStar(Dictionary<string, List<string>> map, string character, string weapon) =>
        FavoriteButton.Create(DeckSettings.Has(map, character, weapon), () =>
        {
            var on = DeckSettings.Toggle(map, character, weapon);
            FavoriteChanged?.Invoke();
            return on;
        });

    /// <summary>목록 한 줄: ☆(없으면 같은 폭을 비움), ▶ 버튼과 글자. current면 배경을 바꾼다</summary>
    void AddItemRow(string text, bool current, bool buttonEnabled, Action? click, Button? star = null)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1,
            BackColor = current ? CurrentBack : Color.Transparent,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (star != null) row.Controls.Add(star, 0, 0);
        var go = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize), Enabled = buttonEnabled };
        go.Click += (_, _) => click?.Invoke();
        row.Controls.Add(go, 1, 0);
        row.Controls.Add(new Label { Text = text, Font = _rowFont, UseMnemonic = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }, 2, 0);
        _list.Controls.Add(row);
    }

    void UpdateView()
    {
        var config = _config;
        // §1.5: 연결이 없으면 모두 비활성, 답을 받기 전이면 ⟳만
        UpdateList(config, IsConnected && config != null && _characters != null);
        _refresh.Enabled = IsConnected;
    }
}
