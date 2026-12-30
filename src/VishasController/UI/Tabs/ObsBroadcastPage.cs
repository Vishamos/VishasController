using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 방송 탭 › 방송 하위 탭의 오른쪽(명세 14 §1.1a). 위쪽에 방송 정보(§2: 플랫폼 상태, 지금 제목·카테고리, 제목·종류·게임 검색, 적용), 아래에 마이크(§3).
/// 값은 BroadcastControl·ObsMicControl이 갖고, 이 화면은 SetBroadcast·SetMic으로 받아 그리기만 한다.
/// </summary>
public sealed class ObsBroadcastPage : UserControl
{
    sealed record Choice(string Uuid, string Name, string Text)
    {
        public override string ToString() => Text;
    }

    const string FallbackKey = "fallback";   // 검색 목록 맨 끝 "종합 게임" 줄의 표시

    readonly FlowLayoutPanel _root;
    readonly Label _titleLabel = new() { Text = "제목", AutoSize = true, Margin = new Padding(3, 7, 0, 3) };
    readonly Label _micLabel = new() { Text = "마이크 입력", AutoSize = true, Margin = new Padding(3, 7, 0, 3) };

    // 방송 정보
    readonly Label _chzzkDot = new() { Text = "●", AutoSize = true, Margin = new Padding(3, 6, 0, 3), ForeColor = SystemColors.GrayText };
    readonly Label _chzzkText = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    readonly FlowLayoutPanel _youtubeRow = new() { AutoSize = true };
    readonly Label _youtubeDot = new() { Text = "●", AutoSize = true, Margin = new Padding(3, 6, 0, 3), ForeColor = SystemColors.GrayText };
    readonly Label _youtubeText = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 3), ForeColor = SystemColors.GrayText };
    // 인증 URL이 있을 때만 누를 수 있다. 자동으로 브라우저를 열지 않는다(방송 화면 노출)
    readonly Button _youtubeAuth = new() { Text = "유튜브 연동", AutoSize = true, Enabled = false, Margin = new Padding(9, 0, 3, 0) };
    bool _youtubeAuthRequired;
    readonly Label _nowYoutubeTitle = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 0, 3, 0) };
    readonly Label _nowTitle = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 3, 3, 0) };
    readonly Label _nowCategory = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 0, 3, 3) };
    readonly HalfWidthTextBox _title = new() { Width = 420, PlaceholderText = "제목(비우면 바꾸지 않음)" };
    readonly CheckBox _talk = new() { Text = "대화", Appearance = Appearance.Button, AutoSize = true };
    readonly CheckBox _art = new() { Text = "그림", Appearance = Appearance.Button, AutoSize = true };
    readonly CheckBox _game = new() { Text = "게임", Appearance = Appearance.Button, AutoSize = true };
    readonly Label _hint = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 3),
        Text = "대화·그림은 카테고리를 지정해야 켜집니다. 게임을 눌러 검색한 뒤 결과를 오른쪽 클릭하세요." };
    readonly FlowLayoutPanel _gameRow = new() { AutoSize = true, Visible = false };
    readonly HalfWidthTextBox _query = new() { Width = 300, PlaceholderText = "게임 이름" };
    readonly Button _search = new() { Text = "검색", AutoSize = true, Enabled = false };
    readonly ListView _results = new()
    {
        Width = 420, Height = 110, View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, Visible = false,
    };
    readonly ContextMenuStrip _menu = new();
    readonly Button _apply = new() { Text = "적용", AutoSize = true, Enabled = false };
    readonly Label _applyResult = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 3, 3, 3) };

    // 마이크
    readonly ComboBox _mic = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    readonly CheckBox _mute = new() { Text = "마이크 음소거", Appearance = Appearance.Button, AutoSize = true, Enabled = false };
    readonly Label _state = new() { AutoSize = true, Margin = new Padding(12, 8, 3, 3) };

    // 타임라인
    readonly Button _marker = new() { Text = "마커", AutoSize = true, Enabled = false };
    readonly Label _lastMarker = new() { AutoSize = true, Margin = new Padding(9, 8, 3, 3) };

    IReadOnlyList<ObsInputInfo>? _inputs;   // null = 아직 받지 않음(드롭다운을 열 때 받는다)
    bool _micUnknown = true;
    string _uuid = "";
    string _name = "";
    bool _muted;
    bool _updating;   // 코드가 콤보 상자·목록을 채우는 동안 선택 이벤트를 무시한다

    BroadcastControl? _info;
    BroadcastKind _kind;
    BroadcastCategory? _menuTarget;   // 오른쪽 클릭한 검색 결과
    IReadOnlyList<BroadcastCategory>? _shownItems;   // 목록에 그려 둔 것(바뀐 때만 다시 그린다)
    string _shownText = "";
    BroadcastCategory? _shownFallback;

    /// <summary>마이크 입력 드롭다운을 열 때(목록을 새로 받는다, 명세 14 §3.1)</summary>
    public event Action? MicListRequested;

    /// <summary>마이크 입력을 골랐을 때(inputUuid, 이름). 고르지 않음은 ("", "")</summary>
    public event Action<string, string>? MicChosen;

    /// <summary>"마이크 음소거"를 눌렀을 때</summary>
    public event Action? MicToggleRequested;

    /// <summary>"마커"를 눌렀을 때(명세 17 §4.1)</summary>
    public event Action? MarkerRequested;

    /// <summary>"타임라인 폴더"를 눌렀을 때(명세 17 §4.3)</summary>
    public event Action? TimelineFolderRequested;

    /// <summary>"유튜브 연동"을 눌렀을 때</summary>
    public event Action? YoutubeAuthClicked;

    /// <summary>카테고리 "검색"(Enter 포함)을 눌렀을 때(검색어)</summary>
    public event Action<string>? BroadcastSearchRequested;

    /// <summary>"적용"을 눌렀을 때(제목, 종류, 게임일 때 목록에서 고른 카테고리)</summary>
    public event Action<string, BroadcastKind, BroadcastCategory?>? BroadcastApplyRequested;

    /// <summary>검색 결과를 오른쪽 클릭해 지정했을 때(Game = 종합 게임)</summary>
    public event Action<BroadcastKind, BroadcastCategory>? BroadcastCategoryAssigned;

    public ObsBroadcastPage()
    {
        // 폭은 창에 맞춰 FitWidth가 정하고, 높이가 모자라면 세로 스크롤한다(명세 14 §1.1a). Dock을 쓰면 AutoScroll이 높이를 못 잰다
        AutoScroll = true;
        _root = new FlowLayoutPanel { Location = Point.Empty, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var root = _root;
        ClientSizeChanged += (_, _) => FitWidth();

        // ── 방송 정보(§2) ──
        var chzzkRow = new FlowLayoutPanel { AutoSize = true };
        chzzkRow.Controls.Add(new Label { Text = "치지직", AutoSize = true, Margin = new Padding(3, 6, 12, 3) });
        chzzkRow.Controls.Add(_chzzkDot);
        chzzkRow.Controls.Add(_chzzkText);
        // 키가 없으면 회색 "연동 안 됨"(§2.1), 로그인이 필요하면 "연동 필요"(§6.4)
        _youtubeRow.Controls.Add(new Label { Text = "유튜브", AutoSize = true, Margin = new Padding(3, 6, 12, 3) });
        _youtubeRow.Controls.Add(_youtubeDot);
        _youtubeRow.Controls.Add(_youtubeText);
        _youtubeRow.Controls.Add(_youtubeAuth);
        _youtubeAuth.Click += (_, _) => YoutubeAuthClicked?.Invoke();
        var titleRow = new FlowLayoutPanel { AutoSize = true };
        titleRow.Controls.Add(_titleLabel);
        titleRow.Controls.Add(_title);
        var kindRow = new FlowLayoutPanel { AutoSize = true };
        kindRow.Controls.Add(new Label { Text = "종류", AutoSize = true, Margin = new Padding(3, 7, 0, 3) });
        kindRow.Controls.AddRange([_talk, _art, _game]);
        _gameRow.Controls.Add(_query);
        _gameRow.Controls.Add(_search);
        var applyRow = new FlowLayoutPanel { AutoSize = true };
        applyRow.Controls.Add(_apply);
        applyRow.Controls.Add(_applyResult);
        _results.Columns.Add("", 400);
        _results.Resize += (_, _) => _results.Columns[0].Width = Math.Max(50, _results.ClientSize.Width - 4);
        foreach (var (text, kind) in new[] { ("대화로 지정", BroadcastKind.Talk), ("그림으로 지정", BroadcastKind.Art), ("종합 게임으로 지정", BroadcastKind.Game) })
            _menu.Items.Add(text, null, (_, _) => { if (_menuTarget != null) BroadcastCategoryAssigned?.Invoke(kind, _menuTarget); });

        root.Controls.AddRange([chzzkRow, _youtubeRow, _nowTitle, _nowYoutubeTitle, _nowCategory, titleRow, kindRow, _hint, _gameRow, _results, applyRow]);

        _talk.Click += (_, _) => OnKindClick(BroadcastKind.Talk, _talk);
        _art.Click += (_, _) => OnKindClick(BroadcastKind.Art, _art);
        _game.Click += (_, _) => OnKindClick(BroadcastKind.Game, _game);
        _title.TextChanged += (_, _) => UpdateEnabled();
        _query.TextChanged += (_, _) => UpdateEnabled();
        _query.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (_search.Enabled) RequestSearch();
        };
        _search.Click += (_, _) => RequestSearch();
        _results.SelectedIndexChanged += (_, _) =>
        {
            if (_updating) return;
            if (_results.SelectedItems.Count > 0 && _results.SelectedItems[0].Tag == null) _results.SelectedItems[0].Selected = false;   // 글자 줄·비어 있는 종합 게임은 고를 수 없다
            UpdateEnabled();
        };
        _results.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var item = _results.GetItemAt(e.X, e.Y);
            if (item?.Tag is not BroadcastCategory c || item.Name == FallbackKey) return;   // 검색 결과 줄만 지정할 수 있다(§2.4b)
            item.Selected = true;
            _menuTarget = c;
            _menu.Show(_results, e.Location);
        };
        _apply.Click += (_, _) =>
        {
            if (_info == null || !_apply.Enabled) return;
            BroadcastApplyRequested?.Invoke(_title.Text, _kind, SelectedGame);
        };

        // ── 마이크(§3) ──
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        row.Controls.Add(_micLabel);
        row.Controls.Add(_mic);
        row.SetFlowBreak(_mic, true);
        row.Controls.Add(_mute);
        row.Controls.Add(_state);
        root.Controls.Add(row);

        // ── 타임라인(명세 17 §4) ──
        var timelineRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        var folder = new Button { Text = "타임라인 폴더", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
        timelineRow.Controls.AddRange([_marker, _lastMarker, folder]);
        _marker.Click += (_, _) => MarkerRequested?.Invoke();
        folder.Click += (_, _) => TimelineFolderRequested?.Invoke();
        root.Controls.Add(timelineRow);
        Controls.Add(root);

        _mic.DropDown += (_, _) => MicListRequested?.Invoke();
        _mic.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || _mic.SelectedItem is not Choice c) return;
            MicChosen?.Invoke(c.Uuid, c.Name);
        };
        // 눌러도 모양은 OBS 이벤트가 올 때까지 그대로 둔다(§3.7)
        _mute.Click += (_, _) =>
        {
            _mute.Checked = _muted;
            MicToggleRequested?.Invoke();
        };
        Rebuild();
        SetMic(MicState.Unknown, "", "");
        FitWidth();
    }

    // 입력칸·목록·긴 글자 줄의 폭을 지금 폭에 맞춘다(명세 14 §1.1a). 방송 정보 최소 폭 280(논리 px)에서도 들어가는 크기까지 줄어든다
    void FitWidth()
    {
        int inner = Math.Max(150, ClientSize.Width - 6);   // 각 줄의 좌우 바깥 여백 3px씩
        static int Used(Control c) => c.Width + c.Margin.Horizontal;
        var wrap = new Size(inner - 6, 0);
        _youtubeRow.MaximumSize = wrap;   // 좁으면 버튼이 다음 줄로 내려간다
        _nowTitle.MaximumSize = wrap;
        _nowYoutubeTitle.MaximumSize = wrap;
        _nowCategory.MaximumSize = wrap;
        _hint.MaximumSize = wrap;
        _title.Width = Math.Max(60, inner - Used(_titleLabel) - _title.Margin.Horizontal);
        _query.Width = Math.Max(60, inner - Used(_search) - _query.Margin.Horizontal);
        _results.Width = Math.Max(100, inner - _results.Margin.Horizontal);
        _applyResult.MaximumSize = new Size(Math.Max(60, inner - Used(_apply) - _applyResult.Margin.Horizontal), 0);
        _mic.Width = Math.Max(60, inner - Used(_micLabel) - _mic.Margin.Horizontal);
    }

    BroadcastCategory? SelectedGame =>
        _results.SelectedItems.Count > 0 ? _results.SelectedItems[0].Tag as BroadcastCategory : null;

    // ── 방송 정보 ───────────────────────────────────────────

    /// <summary>방송 상태·검색 결과·결과 줄·단추 상태를 BroadcastControl의 지금 값에 맞춘다(명세 14 §2)</summary>
    public void SetBroadcast(BroadcastControl info)
    {
        _info = info;
        var status = info.Registered ? info.Status : null;   // 미등록이면 받은 값이 있어도 모름(§2.9)
        var b = status?.Chzzk;
        _chzzkDot.ForeColor = b?.State == BroadcastLive.Live ? TrayIcons.ColorOf(Health.Ok) : SystemColors.GrayText;
        _chzzkText.Text = LiveText(b?.State, b?.Viewers);
        var y = status?.Youtube;
        _youtubeDot.ForeColor = y?.State == BroadcastLive.Live ? TrayIcons.ColorOf(Health.Ok) : SystemColors.GrayText;
        var youtubeOff = status != null && y == null && !_youtubeAuthRequired;
        _youtubeText.Text = _youtubeAuthRequired ? "연동 필요" : youtubeOff ? "연동 안 됨" : LiveText(y?.State, y?.Viewers);
        _youtubeText.ForeColor = youtubeOff ? SystemColors.GrayText : SystemColors.ControlText;
        _nowTitle.Text = "지금 제목(치지직): " + (b?.Title is { Length: > 0 } t ? t : "—");
        _nowYoutubeTitle.Text = "지금 제목(유튜브): " + (y?.Title is { Length: > 0 } yt ? yt : "—");
        _nowCategory.Text = "지금 카테고리: " + (b == null || !b.CategoryKnown ? "—" : b.Category?.Name ?? "없음");
        _applyResult.Text = info.ApplyText;
        _hint.Visible = info.TalkCategory == null || info.ArtCategory == null;
        RebuildResults(info);
        UpdateEnabled();
    }

    /// <summary>유튜브 로그인이 필요한지와 인증 URL이 있는지를 유튜브 줄에 맞춘다(명세 14 §6.3·§6.4)</summary>
    public void SetYoutubeAuth(bool required, bool available)
    {
        _youtubeAuth.Enabled = available;
        if (required == _youtubeAuthRequired) return;
        _youtubeAuthRequired = required;
        if (_info != null) SetBroadcast(_info);
    }

    static string LiveText(BroadcastLive? state, int? viewers)
    {
        var text = state switch { BroadcastLive.Live => "방송 중", BroadcastLive.Off => "꺼짐", _ => "모름" };
        var count = state == BroadcastLive.Live && viewers is { } n ? n.ToString("N0") : "—";
        return $"{text} · 시청자 {count}";
    }

    void OnKindClick(BroadcastKind kind, CheckBox box)
    {
        _kind = box.Checked ? kind : BroadcastKind.None;   // 누른 것을 다시 누르면 고르지 않음으로 돌아간다
        _talk.Checked = _kind == BroadcastKind.Talk;
        _art.Checked = _kind == BroadcastKind.Art;
        _game.Checked = _kind == BroadcastKind.Game;
        _gameRow.Visible = _results.Visible = _kind == BroadcastKind.Game;
        UpdateEnabled();
    }

    void RequestSearch() => BroadcastSearchRequested?.Invoke(_query.Text);

    void UpdateEnabled()
    {
        if (_info == null) return;
        var registered = _info.Registered;
        _talk.Enabled = _info.TalkCategory != null;
        _art.Enabled = _info.ArtCategory != null;
        _search.Enabled = registered && !_info.SearchPending && _query.Text.Trim().Length > 0;
        var category = _kind switch
        {
            BroadcastKind.Talk => _info.TalkCategory,
            BroadcastKind.Art => _info.ArtCategory,
            BroadcastKind.Game => SelectedGame,
            _ => null,
        };
        // 종류를 골랐는데 카테고리가 없으면(게임인데 목록에서 안 고름) 적용하지 않는다. 제목만 바꾸려면 종류를 다시 눌러 끈다
        var kindReady = _kind == BroadcastKind.None || category != null;
        _apply.Enabled = registered && !_info.ApplyPending && kindReady && (_title.Text.Trim().Length > 0 || category != null);
    }

    // 검색 결과 목록: 결과 줄들, 끝에 "종합 게임". 값이 바뀐 때만 다시 그리고, 고른 줄은 id로 이어 간다
    void RebuildResults(BroadcastControl info)
    {
        var fallback = info.GameFallbackCategory;
        if (ReferenceEquals(info.SearchItems, _shownItems) && info.SearchText == _shownText && fallback == _shownFallback) return;
        _shownItems = info.SearchItems;
        _shownText = info.SearchText;
        _shownFallback = fallback;
        var selectedId = SelectedGame?.Id;
        _updating = true;
        try
        {
            _results.BeginUpdate();
            _results.Items.Clear();
            if (info.SearchText.Length > 0)
                _results.Items.Add(new ListViewItem(info.SearchText) { ForeColor = SystemColors.GrayText });   // Tag 없음 = 고를 수 없는 줄
            foreach (var c in info.SearchItems)
                _results.Items.Add(new ListViewItem(c.Name) { Tag = c, Selected = c.Id == selectedId });
            var last = new ListViewItem("종합 게임") { Name = FallbackKey, Tag = fallback };
            if (fallback == null)
            {
                last.ForeColor = SystemColors.GrayText;
                last.ToolTipText = "카테고리를 먼저 지정하세요. 검색 결과를 오른쪽 클릭 > 종합 게임으로 지정";
            }
            else last.Selected = fallback.Id == selectedId && info.SearchItems.All(c => c.Id != selectedId);
            _results.Items.Add(last);
            _results.EndUpdate();
        }
        finally { _updating = false; }
    }

    // ── 타임라인 ────────────────────────────────────────────

    /// <summary>마커 버튼은 방송 중에만 켠다. 마지막 마커 글자를 옆에 보인다(명세 17 §4.1·§4.2)</summary>
    public void SetTimeline(bool broadcasting, string lastMarker)
    {
        _marker.Enabled = broadcasting;
        _lastMarker.Text = lastMarker;
    }

    // ── 마이크 ──────────────────────────────────────────────

    /// <summary>마이크 상태와 대상 입력을 화면에 맞춘다</summary>
    public void SetMic(MicState state, string uuid, string name)
    {
        _muted = state == MicState.Off;
        _mute.Checked = _muted;
        _mute.Enabled = state != MicState.Unknown;
        _state.Text = state switch { MicState.On => "켜짐", MicState.Off => "꺼짐 (음소거)", _ => "모름" };
        var unknown = state == MicState.Unknown;
        if (uuid == _uuid && name == _name && unknown == _micUnknown) return;
        _micUnknown = unknown;
        _uuid = uuid;
        _name = name;
        Rebuild();
    }

    /// <summary>드롭다운 목록을 새로 받은 것으로 바꾼다</summary>
    public void SetMicInputs(IReadOnlyList<ObsInputInfo> inputs)
    {
        _inputs = inputs;
        Rebuild();
    }

    void Rebuild()
    {
        _updating = true;
        try
        {
            _mic.Items.Clear();
            _mic.Items.Add(new Choice("", "", "(고르지 않음)"));
            foreach (var i in _inputs ?? []) _mic.Items.Add(new Choice(i.Uuid, i.Name, i.Name));
            var index = 0;
            for (var n = 1; n < _mic.Items.Count; n++)
                if (((Choice)_mic.Items[n]!).Uuid == _uuid) index = n;
            if (_uuid != "" && index == 0)
            {
                // 저장된 대상이 목록에 없을 때도 보이게. 목록을 아직 안 받았거나 상태가 읽히면 없는 것이 아니다
                var missing = _inputs != null && _micUnknown;
                index = _mic.Items.Add(new Choice(_uuid, _name, missing ? $"{_name} (찾을 수 없음)" : _name));
            }
            _mic.SelectedIndex = index;
        }
        finally { _updating = false; }
    }
}
