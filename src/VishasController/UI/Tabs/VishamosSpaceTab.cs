using System.Diagnostics;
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
    string? _listKey;   // 지금 그려진 줄의 내용 요약. 같으면 줄을 다시 만들지 않는다(§2.2a)
    ListState? _state;   // 지금 보이는 강조·활성
    readonly List<Action<ListState>> _marks = [];   // 줄마다 강조와 버튼을 맞추는 일
    readonly ListTimer _timer = new("공간");
    SpacePoseForm? _poseForm;   // 열려 있는 위치 창(모달). 투명 공간
    SpaceSettingsForm? _spaceForm;   // 열려 있는 공간 설정 팝업(모달). 투명 공간이 아닌 공간(명세 12 §5.0·§5.2)
    SpaceRelinkForm? _relinkForm;   // 열려 있는 다시 연결 창(모달)
    SpacePresetBook? _book;
    IReadOnlyList<VishamosObjectKind>? _kinds;   // 소품 종류 목록(명세 12 §4.10)
    IReadOnlyList<string>? _images;   // 배경 그림 목록(명세 12 §5.3f)
    PoseRangeSettings _poseRange = new();   // 위치 창 슬라이더 범위. 설정의 객체를 그대로 받아 창이 고친다
    DeckSettings _deck = new();   // 즐겨찾기. 설정의 객체를 그대로 받아 ☆가 고친다

    /// <summary>줄이나 공간 설정 팝업의 ☆를 눌러 즐겨찾기를 바꿨을 때(명세 16 §3)</summary>
    public event Action? FavoriteChanged;

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    /// <summary>공간 목록에서 지금과 다른 줄의 ▶를 눌렀을 때. 인자는 공간 id</summary>
    public event Action<string>? SpaceChosen;

    /// <summary>위치 창에서 슬라이더 범위를 고치고 닫았을 때(설정 저장 요청, §2.4b)</summary>
    public event Action? PoseRangeChanged;

    /// <summary>공간 설정 팝업에서 프리셋을 골랐을 때. 인자는 공간 id, 공간 프리셋 id(""은 원본, §5.3a)</summary>
    public event Action<string, string>? SpacePresetChosen;

    /// <summary>공간 설정 팝업을 열 때와 ⟳를 눌렀을 때 배경 그림 목록을 요청한다(§5.3f)</summary>
    public event Action? SpaceImagesRequested;
    public event Action? SpaceObjectsRequested;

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

        VisibleChanged += (_, _) =>   // 공간 하위 탭이 보이게 될 때(§2.8 ①)
        {
            if (!Visible) return;
            UpdateView();   // 다른 탭에서 프리셋의 공간을 바꿨으면 매칭 안 된 줄도 달라진다(§7.5)
            Reload();
        };
        UpdateView();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>위치 창이나 공간 설정 팝업이 열려 있는지(명세 15 §2.11)</summary>
    public bool DialogOpen => _poseForm != null || _spaceForm != null;

    /// <summary>위치 창이 쓰고 고칠 슬라이더 범위(설정 객체)를 정한다(§2.4b)</summary>
    public void SetPoseRange(PoseRangeSettings range) => _poseRange = range;

    /// <summary>☆가 고칠 즐겨찾기(설정 객체)를 정한다(명세 16 §3.5)</summary>
    public void SetDeck(DeckSettings deck) => _deck = deck;

    /// <summary>탭 밖(MCP)에서 즐겨찾기를 바꿨을 때. 목록 요약에는 ☆가 없어 요약을 버리고 다시 그린다</summary>
    public void RefreshStars()
    {
        _listKey = null;
        UpdateView();
    }

    /// <summary>공간 프리셋 목록(§5). 줄에 지금 쓰는 프리셋 이름을 붙이고 공간 설정 팝업이 쓴다</summary>
    public void SetBook(SpacePresetBook book) => _book = book;

    /// <summary>배경 그림 목록(연결이 없어 비웠으면 null). 열려 있는 팝업에도 알린다(§5.3f)</summary>
    public void SetImages(IReadOnlyList<string>? images)
    {
        _images = images;
        if (images != null) _spaceForm?.SetImages(images);
    }

    /// <summary>소품 종류 목록(연결이 없어 비웠으면 null). 열려 있는 팝업에도 알린다(§4.10)</summary>
    public void SetObjectKinds(IReadOnlyList<VishamosObjectKind>? kinds)
    {
        _kinds = kinds;
        _spaceForm?.SetObjectKinds(kinds);
    }

    /// <summary>공간 프리셋 이름이 바뀌었을 때 목록 줄을 다시 맞춘다(§5.2b)</summary>
    public void RefreshList() => UpdateView();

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
            _spaceForm?.CloseWithoutSending();   // 공간 설정 팝업도 같다(§5.3i)
            _relinkForm?.Close();   // 목록을 모르면 다시 연결할 수 없다(§7.3)
        }
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>Vishamos의 config.get 답(config.set 뒤의 답 포함). 목록 강조와 열려 있는 위치 창의 칸을 맞춘다(§2.6)</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _timer.Answered();
        _config = config;
        UpdateView();
        _poseForm?.ApplyConfig(config);
        _spaceForm?.ApplyConfig(config);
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
        _timer.Asked();
        GetRequested?.Invoke();
    }

    /// <summary>§2.2 공간 목록. 줄마다 ▶ 전환 버튼, 지금 Vishamos 공간 줄은 배경을 바꾸고 ⚙ 위치 버튼을 둔다.
    /// enabled가 false면 ▶ 모두 비활성(§2.7). 줄이 전과 같으면 다시 만들지 않고 강조와 버튼만 맞춘다(§2.2a)</summary>
    void UpdateList(VishamosConfig? config, bool enabled)
    {
        var start = Stopwatch.GetTimestamp();
        var ids = _spaces?.Select(s => s.Id).ToList();
        var state = new ListState(enabled, config?.Space, config?.SpacePose != null);
        // 접속해 있고 목록을 받았을 때만 매칭 안 된 공간을 가린다(§7.3)
        var unmatched = IsConnected && ids != null && _book != null
            ? _book.StoredSpaces(_deck).Where(i => Matching.Unmatched(ids, i)).Select(i => (Id: i, Presets: _book.PresetsOf(i).Count())).ToList()
            : [];
        // 지금 쓰는 공간 프리셋 이름이 줄에 붙으므로 키에도 넣는다(§5.2b)
        var key = (ids == null ? $"-{config?.Space}:{(config?.Space is { } s ? _book?.Current(s)?.Name : null)}" : string.Join("\n", ids.Select(i => $"{i}:{_book?.Current(i)?.Name}")))
            + $"|{string.Join("\n", unmatched.Select(u => $"{u.Id}:{u.Presets}"))}";
        if (key == _listKey)
        {
            if (state == _state) return;
            _state = state;
            foreach (var mark in _marks) mark(state);
            _timer.Drew("강조", _marks.Count, start);
            return;
        }
        _listKey = key;
        _state = state;

        _list.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        _list.RowStyles.Clear();
        _marks.Clear();
        if (ids != null)
        {
            foreach (var id in ids) AddRow(id, id);
        }
        else if (config?.Space is { } only) AddRow(only, only);
        else AddRow(null, "공간 목록을 받지 못했습니다");
        foreach (var (id, presets) in unmatched) AddUnmatchedRow(id, presets, ids!.Count > 0);   // 맨 아래(§7.5)
        foreach (var mark in _marks) mark(state);
        _list.ResumeLayout();
        _timer.Drew("새로", _marks.Count, start);
    }

    /// <summary>줄의 강조와 버튼을 정하는 값. HasPose는 답에 위치 값이 있는지(⚙를 보일지)</summary>
    sealed record ListState(bool Enabled, string? Space, bool HasPose);

    /// <summary>§7.5 매칭 안 된 공간 한 줄: ☆·▶·⚙ 없이 흐린 글자와 [다시 연결]. canRelink는 고를 공간이 있는지(§7.6)</summary>
    void AddUnmatchedRow(string id, int presets, bool canRelink)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        // ☆·▶ 자리를 비워 글자를 다른 줄의 id와 맞춘다
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var text = $"{id} {Matching.Mark}" + (presets > 0 ? $" · 프리셋 {presets}개" : "");
        var label = new Label { Text = text, Font = _rowFont, UseMnemonic = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = SystemColors.GrayText };
        row.Controls.Add(label, 2, 0);
        var relink = new Button { Text = "다시 연결", AutoSize = true, Enabled = canRelink };
        relink.Click += (_, _) => OpenRelinkForm(id);
        row.Controls.Add(relink, 3, 0);
        _list.Controls.Add(row);
    }

    /// <summary>옮길 공간을 고르게 하고 저장된 설정을 옮긴다(§7.6). 창이 열린 동안 줄이 다시 그려질 수 있어 버튼·줄은 만지지 않는다</summary>
    void OpenRelinkForm(string from)
    {
        if (_relinkForm != null || _book == null || _spaces == null || !IsConnected) return;
        using var form = new SpaceRelinkForm(from, _spaces.Select(s => s.Id).ToList());
        DialogResult result;
        _relinkForm = form;
        try { result = form.ShowDialog(FindForm()); }
        finally { _relinkForm = null; }
        if (result != DialogResult.OK || form.Chosen is not { } to) return;
        // 창이 열린 동안 목록이 바뀌었을 수 있다: 옛 id가 여전히 없고 고른 id가 있을 때만 옮긴다
        var ids = _spaces?.Select(s => s.Id).ToList();
        if (!IsConnected || !Matching.Unmatched(ids, from) || !ids!.Contains(to)) return;
        _book.Relink(from, to, _deck);
    }

    void AddRow(string? id, string text)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));   // ☆
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        if (id != null)
            row.Controls.Add(FavoriteButton.Create(_deck.Spaces.Contains(id), () =>
            {
                var on = DeckSettings.Toggle(_deck.Spaces, id);
                FavoriteChanged?.Invoke();
                return on;
            }), 0, 0);
        var go = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize) };
        go.Click += (_, _) =>   // 줄 자체를 누르는 것은 아무것도 보내지 않는다(§2.3)
        {
            if (id == null) return;
            _timer.Asked();
            SpaceChosen?.Invoke(id);
        };
        row.Controls.Add(go, 1, 0);
        if (id != null && _book?.Current(id) is { } used)
        {
            // 지금 쓰는 것이 공간 프리셋이면 이름을 흐린 글자로 붙인다(§5.2b)
            var name = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = true };
            name.Controls.Add(new Label { Text = text, Font = _rowFont, UseMnemonic = false, AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            name.Controls.Add(new Label { Text = $" · {used.Name}", Font = _rowFont, UseMnemonic = false, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 6, 0, 0) });
            row.Controls.Add(name, 2, 0);
        }
        else row.Controls.Add(new Label { Text = text, Font = _rowFont, UseMnemonic = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }, 2, 0);
        // 지금 공간 줄에만 보이는 ⚙ 위치 창(§2.4a). 프리셋 탭 ⚙ 버튼과 같은 글자·크기
        var pose = new Button { Text = "⚙️", Size = new Size(SquareSize, SquareSize), Visible = false };
        _tip.SetToolTip(pose, "공간 설정");
        pose.Click += (_, _) => OpenPoseForm(id!);
        row.Controls.Add(pose, 3, 0);
        _marks.Add(s =>
        {
            bool current = id != null && id == s.Space;
            row.BackColor = current ? CurrentBack : Color.Transparent;
            go.Enabled = s.Enabled && id != null && !current;
            pose.Visible = current && s.HasPose;
        });
        _list.Controls.Add(row);
    }

    /// <summary>위치 창을 모달로 연다(§2.4a). 열려 있는 동안 답이 와서 줄이 다시 그려져 이 ⚙ 버튼이 Dispose될 수 있으므로,
    /// 창이 닫힌 뒤에는 버튼·줄을 만지지 않는다(여기서는 id와 이 탭의 필드만 쓴다)</summary>
    void OpenPoseForm(string spaceId)
    {
        if (_poseForm != null || _config?.SpacePose == null || !IsConnected) return;
        var owner = FindForm();
        // 면이 없는 공간도 config.get 답에 space_objects 키가 있으면(투명 공간이 아니면) 설정 팝업을 연다(§5.0a·§5.0b)
        if (_book != null && _spaces?.FirstOrDefault(s => s.Id == spaceId) is { } info && (info.Editable || _config.SpaceObjectsPresent))
        {
            OpenSpaceForm(owner, info);
            return;
        }
        using var form = new SpacePoseForm(spaceId, _config, _poseRange, json => SetRequested?.Invoke(json), () => PoseRangeChanged?.Invoke());
        _poseForm = form;
        try { form.ShowDialog(owner); }
        finally { _poseForm = null; }
    }

    /// <summary>투명 공간이 아닌 공간의 설정 팝업(§5.0·§5.2). 닫은 뒤에도 버튼·줄은 만지지 않는다</summary>
    void OpenSpaceForm(Form? owner, VishamosSpace space)
    {
        SpaceImagesRequested?.Invoke();
        SpaceObjectsRequested?.Invoke();
        using var form = new SpaceSettingsForm(space.Id, space.Faces ?? [], _config!, _poseRange, _book!, _images, _kinds, json => SetRequested?.Invoke(json),
            presetId => SpacePresetChosen?.Invoke(space.Id, presetId), () => SpaceImagesRequested?.Invoke(), () => SpaceObjectsRequested?.Invoke(),
            _deck, () => FavoriteChanged?.Invoke());
        _spaceForm = form;
        try { form.ShowDialog(owner); }
        finally { _spaceForm = null; }
        UpdateView();   // 지금 쓰는 프리셋 이름이 바뀌었을 수 있다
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
