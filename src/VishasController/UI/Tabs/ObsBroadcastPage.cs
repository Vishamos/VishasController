using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 방송 탭 › 방송 하위 탭의 오른쪽(명세 14 §1.1a). 위쪽에 방송 정보(§2: 플랫폼 상태, 지금 제목·카테고리), 아래에 마이크 입력(§3)과 타임라인(명세 17 §4).
/// 제목·종류·적용과 음소거는 덱의 방송 줄(DeckBroadcastBar)에 있다.
/// 값은 BroadcastControl·ObsMicControl이 갖고, 이 화면은 SetBroadcast·SetMic으로 받아 그리기만 한다.
/// </summary>
public sealed class ObsBroadcastPage : UserControl
{
    sealed record Choice(string Uuid, string Name, string Text)
    {
        public override string ToString() => Text;
    }

    readonly FlowLayoutPanel _root;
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

    // 마이크
    readonly ComboBox _mic = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    readonly Label _state = new() { AutoSize = true, Margin = new Padding(12, 8, 3, 3) };

    // 타임라인
    readonly Button _marker = new() { Text = "마커", AutoSize = true, Enabled = false };
    readonly Label _lastMarker = new() { AutoSize = true, Margin = new Padding(9, 8, 3, 3) };

    IReadOnlyList<ObsInputInfo>? _inputs;   // null = 아직 받지 않음(드롭다운을 열 때 받는다)
    bool _micUnknown = true;
    string _uuid = "";
    string _name = "";
    bool _updating;   // 코드가 콤보 상자를 채우는 동안 선택 이벤트를 무시한다

    BroadcastControl? _info;

    /// <summary>마이크 입력 드롭다운을 열 때(목록을 새로 받는다, 명세 14 §3.1)</summary>
    public event Action? MicListRequested;

    /// <summary>마이크 입력을 골랐을 때(inputUuid, 이름). 고르지 않음은 ("", "")</summary>
    public event Action<string, string>? MicChosen;

    /// <summary>"마커"를 눌렀을 때(명세 17 §4.1)</summary>
    public event Action? MarkerRequested;

    /// <summary>"타임라인 폴더"를 눌렀을 때(명세 17 §4.3)</summary>
    public event Action? TimelineFolderRequested;

    /// <summary>"유튜브 연동"을 눌렀을 때</summary>
    public event Action? YoutubeAuthClicked;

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

        root.Controls.AddRange([chzzkRow, _youtubeRow, _nowTitle, _nowYoutubeTitle, _nowCategory]);

        // ── 마이크(§3) ──
        var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        row.Controls.Add(_micLabel);
        row.Controls.Add(_mic);
        row.SetFlowBreak(_mic, true);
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
        Rebuild();
        SetMic(MicState.Unknown, "", "");
        FitWidth();
    }

    // 드롭다운과 긴 글자 줄의 폭을 지금 폭에 맞춘다(명세 14 §1.1a). 방송 정보 최소 폭 280(논리 px)에서도 들어가는 크기까지 줄어든다
    void FitWidth()
    {
        int inner = Math.Max(150, ClientSize.Width - 6);   // 각 줄의 좌우 바깥 여백 3px씩
        static int Used(Control c) => c.Width + c.Margin.Horizontal;
        var wrap = new Size(inner - 6, 0);
        _youtubeRow.MaximumSize = wrap;   // 좁으면 버튼이 다음 줄로 내려간다
        _nowTitle.MaximumSize = wrap;
        _nowYoutubeTitle.MaximumSize = wrap;
        _nowCategory.MaximumSize = wrap;
        _mic.Width = Math.Max(60, inner - Used(_micLabel) - _mic.Margin.Horizontal);
    }

    // ── 방송 정보 ───────────────────────────────────────────

    /// <summary>방송 상태와 지금 제목·카테고리를 BroadcastControl의 지금 값에 맞춘다(명세 14 §2)</summary>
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

    // ── 타임라인 ────────────────────────────────────────────

    /// <summary>마커 버튼은 방송 중에만 켠다. 마지막 마커 글자를 옆에 보인다(명세 17 §4.1·§4.2)</summary>
    public void SetTimeline(bool broadcasting, string lastMarker)
    {
        _marker.Enabled = broadcasting;
        _lastMarker.Text = lastMarker;
    }

    // ── 마이크 ──────────────────────────────────────────────

    /// <summary>마이크 상태 글자(명세 14 §3.5). 덱의 방송 줄도 쓴다</summary>
    internal static string MicText(MicState state) => state switch { MicState.On => "켜짐", MicState.Off => "꺼짐 (음소거)", _ => "모름" };

    /// <summary>마이크 상태와 대상 입력을 화면에 맞춘다</summary>
    public void SetMic(MicState state, string uuid, string name)
    {
        _state.Text = MicText(state);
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
