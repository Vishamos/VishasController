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

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>캐릭터 목록에서 지금과 다른 줄을 골랐을 때. 인자는 캐릭터 id와 움직임(§1.2b)</summary>
    public event Action<string, string>? CharacterChosen;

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

    /// <summary>§1.2a 캐릭터 목록. 줄마다 ▶ 전환 버튼(프리셋 탭 ▶와 같은 모양), 지금 Vishamos 캐릭터 줄은 배경을 바꾸고 버튼을 막는다. enabled가 false면 버튼 모두 비활성(§1.5)</summary>
    void UpdateList(VishamosConfig? config, bool enabled)
    {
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
        _list.ResumeLayout();
    }

    void AddRow(string? id, string? motion, string text, VishamosConfig? config, bool enabled)
    {
        bool current = id != null && id == config?.Character && motion == config.Motion;   // 캐릭터와 움직임이 모두 같은 줄(§1.2a)
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1,
            BackColor = current ? CurrentBack : Color.Transparent,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var go = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize), Enabled = enabled && id != null && motion != null && !current };
        go.Click += (_, _) => { if (id != null && motion != null) CharacterChosen?.Invoke(id, motion); };   // 줄 자체를 누르는 것은 아무것도 보내지 않는다(§1.2b)
        row.Controls.Add(go, 0, 0);
        row.Controls.Add(new Label { Text = text, Font = _rowFont, UseMnemonic = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }, 1, 0);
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
