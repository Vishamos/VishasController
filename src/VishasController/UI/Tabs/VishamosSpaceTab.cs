using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 › 공간 하위 탭(명세 12 §2): 공간 목록(줄마다 ▶ 전환)과 지금 공간 안 캐릭터 위치(x·y·z·yaw) 조정.
/// 연결 상태·config.get 답은 다른 하위 탭과 같은 값을 받아 각자 자기 칸을 맞춘다. 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// </summary>
public sealed class VishamosSpaceTab : UserControl
{
    static readonly Color CurrentBack = Color.FromArgb(214, 232, 252);   // 지금 Vishamos 공간 줄 배경(캐릭터 탭과 같은 색)
    const int SquareSize = 28;   // 프리셋 탭 ▶·⚙ 버튼과 같은 크기

    // Dock이 Fill이면 탭의 남는 높이를 받아 마지막 줄이 늘어난다
    readonly TableLayoutPanel _list = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(9, 3, 9, 3) };
    readonly Font _rowFont = new(FontFamily.GenericMonospace, Control.DefaultFont.SizeInPoints);
    readonly Button _refresh;
    readonly ToolTip _tip = new();

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null(§2.7)
    IReadOnlyList<VishamosSpace>? _spaces;
    string? _listKey;   // 지금 그려진 목록의 내용 요약. 같으면 다시 그리지 않는다(§2.2a)
    SpacePoseForm? _poseForm;   // 열려 있는 위치 창(모달)
    PoseRangeSettings _poseRange = new();   // 위치 창 슬라이더 범위. 설정의 객체를 그대로 받아 창이 고친다

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    /// <summary>공간 목록에서 지금과 다른 줄의 ▶를 눌렀을 때. 인자는 공간 id</summary>
    public event Action<string>? SpaceChosen;

    /// <summary>위치 창에서 슬라이더 범위를 고치고 닫았을 때(설정 저장 요청, §2.4b)</summary>
    public event Action? PoseRangeChanged;

    public VishamosSpaceTab()
    {
        // ⟳는 명세 07 §1.2a와 같은 정사각형 아이콘 버튼
        var iconFont = new Font(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = iconFont, Enabled = false, Anchor = AnchorStyles.Right };
        var side = _refresh.GetPreferredSize(Size.Empty).Height;
        _refresh.Size = new Size(side, side);
        new ToolTip().SetToolTip(_refresh, "새로 고침");
        _refresh.Click += (_, _) => Reload();

        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "공간", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, 0);
        top.Controls.Add(_refresh, 1, 0);

        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(6) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(top);
        root.Controls.Add(_list);
        Controls.Add(root);

        VisibleChanged += (_, _) => { if (Visible) Reload(); };   // 공간 하위 탭이 보이게 될 때(§2.8 ①)
        UpdateView();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>위치 창이 쓰고 고칠 슬라이더 범위(설정 객체)를 정한다(§2.4b)</summary>
    public void SetPoseRange(PoseRangeSettings range) => _poseRange = range;

    /// <summary>서버가 알려 준 11의 연결 상태. 연결이 없다가 생기면 보이는 동안 다시 읽고(§2.8 ②), 없어지면 받은 답을 잊는다(§2.7)</summary>
    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected)
        {
            _config = null;
            _poseForm?.CloseWithoutSending();   // 연결이 끊기면 위치 창을 닫고 보내지 않는다(§2.4a)
        }
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>Vishamos의 config.get 답(config.set 뒤의 답 포함). 목록 강조와 열려 있는 위치 창의 칸을 맞춘다(§2.6)</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _config = config;
        UpdateView();
        _poseForm?.ApplyConfig(config);
    }

    /// <summary>spaces.get 답(연결이 없어 비웠으면 null). 공간 목록을 맞춘다(§2.2)</summary>
    public void SetSpaces(IReadOnlyList<VishamosSpace>? spaces)
    {
        _spaces = spaces;
        UpdateView();
    }

    // ── 화면 ────────────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    void Reload()
    {
        if (!IsConnected) return;
        GetRequested?.Invoke();
    }

    /// <summary>§2.2 공간 목록. 줄마다 ▶ 전환 버튼, 지금 Vishamos 공간 줄은 배경을 바꾸고 ⚙ 위치 버튼을 둔다.
    /// enabled가 false면 ▶ 모두 비활성(§2.7). 보이는 것이 전과 같으면 다시 그리지 않는다(§2.2a)</summary>
    void UpdateList(VishamosConfig? config, bool enabled)
    {
        var ids = _spaces?.Select(s => s.Id).ToList();
        bool poseEnabled = config?.SpacePose != null;
        var key = $"{enabled}|{poseEnabled}|{config?.Space}|{(ids == null ? "-" : string.Join("\n", ids))}";
        if (key == _listKey) return;
        _listKey = key;

        _list.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        _list.RowStyles.Clear();
        if (ids != null)
        {
            foreach (var id in ids) AddRow(id, id, config, enabled);
        }
        else if (config?.Space is { } only) AddRow(only, only, config, enabled);
        else AddRow(null, "공간 목록을 받지 못했습니다", config, enabled);
        _list.ResumeLayout();
    }

    void AddRow(string? id, string text, VishamosConfig? config, bool enabled)
    {
        bool current = id != null && id == config?.Space;
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1,
            BackColor = current ? CurrentBack : Color.Transparent,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        var go = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize), Enabled = enabled && id != null && !current };
        go.Click += (_, _) =>   // 줄 자체를 누르는 것은 아무것도 보내지 않는다(§2.3)
        {
            if (id != null) SpaceChosen?.Invoke(id);
        };
        row.Controls.Add(go, 0, 0);
        row.Controls.Add(new Label { Text = text, Font = _rowFont, UseMnemonic = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }, 1, 0);
        if (current && config?.SpacePose != null)
        {
            // 지금 공간 줄에만 ⚙ 위치 창(§2.4a). 프리셋 탭 ⚙ 버튼과 같은 글자·크기
            var pose = new Button { Text = "⚙️", Size = new Size(SquareSize, SquareSize) };
            _tip.SetToolTip(pose, "위치");
            pose.Click += (_, _) => OpenPoseForm(id!);
            row.Controls.Add(pose, 2, 0);
        }
        _list.Controls.Add(row);
    }

    /// <summary>위치 창을 모달로 연다(§2.4a). 열려 있는 동안 답이 와서 줄이 다시 그려져 이 ⚙ 버튼이 Dispose될 수 있으므로,
    /// 창이 닫힌 뒤에는 버튼·줄을 만지지 않는다(여기서는 id와 이 탭의 필드만 쓴다)</summary>
    void OpenPoseForm(string spaceId)
    {
        if (_poseForm != null || _config?.SpacePose == null || !IsConnected) return;
        var owner = FindForm();
        using var form = new SpacePoseForm(spaceId, _config, _poseRange, json => SetRequested?.Invoke(json), () => PoseRangeChanged?.Invoke());
        _poseForm = form;
        try { form.ShowDialog(owner); }
        finally { _poseForm = null; }
    }

    void UpdateView()
    {
        var config = _config;
        bool linked = IsConnected && config != null;
        UpdateList(config, linked && _spaces != null);

        // §2.7: 연결이 없으면 모두 비활성, 답을 받기 전이면 ⟳만
        _refresh.Enabled = IsConnected;
    }
}
