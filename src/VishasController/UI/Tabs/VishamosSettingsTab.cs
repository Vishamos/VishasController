using System.Text.Json;
using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>비샤모스(11)의 연결 상태(명세 07 §1.2). 서버가 알려 주는 기기 연결 표로 정한다.</summary>
public enum VishamosLink
{
    NotLinked,  // 시냅스 미연결
    Checking,   // 등록 뒤 client.list를 받기 전(확인 중)
    Connected,  // 연결됨
    Delay,      // 지연
    Offline,    // 연결 안 됨
}

/// <summary>
/// 비샤모스 › 설정 하위 탭(명세 07): 모듈 줄(⟳ ⏻ ⚙), 보정, 전환 연출, 진단(Body 수신 통계·프레임 통계·Face 기록), 최근 알림.
/// 연결 상태는 서버가 알려 주는 기기 연결 표로 정한다(§2.3). 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// 재접속 간격·등록 대기 같은 기기 설정 칸은 ⚙ 창에 있다(명세 05 §1.7).
/// </summary>
public sealed class VishamosSettingsTab : UserControl
{
    const int GroupMinWidth = 260;  // 보정 그룹(버튼 3개) 폭에 맞춘 그룹 최소 폭

    const string NoTransition = "none";

    // 종류마다 (키, 이름, 규약 기본값, 고를 수 있는 연출). 목록은 코드에 고정한다(명세 07 §1.4b)
    static readonly (string Kind, string Name, string Default, (string Id, string Name)[] Choices)[] Transitions =
    [
        (MessageParser.TransitionSpace, "공간", "fade", [(NoTransition, "없음"), ("fade", "서서히"), ("dissolve", "얼룩"), ("iris", "원")]),
        (MessageParser.TransitionCharacter, "캐릭터", "scan", [(NoTransition, "없음"), ("fade", "서서히"), ("dissolve", "얼룩"), ("scan", "스캔")]),
        (MessageParser.TransitionObject, "오브젝트", "pop", [(NoTransition, "없음"), ("fade", "서서히"), ("dissolve", "얼룩"), ("pop", "튀어나오기")]),
        (MessageParser.TransitionWeapon, "무기", "flash", [(NoTransition, "없음"), ("fade", "서서히"), ("dissolve", "얼룩"), ("flash", "빛")]),
    ];

    /// <summary>고르기 칸의 항목. 화면에는 Name이 보인다</summary>
    sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    readonly ModuleRow _row;
    readonly Button _recenterBody;
    readonly Button _recenterHead;
    readonly Button _recenterRoot;
    readonly CheckBox _rootLocked;
    readonly CheckBox _bodyStats;
    readonly Label _statsLine;
    readonly CheckBox _frameStats;
    readonly Label _frameLine;
    readonly CheckBox _faceRecord;
    readonly Label _alertLine;
    readonly Dictionary<string, ComboBox> _transitionBoxes = [];
    readonly Button _transitionToggle;

    VishamosLink _link = VishamosLink.NotLinked;
    bool _configLoaded;      // 지금 연결에서 config.get 답을 받았는지. 연결이 없어지면 false(§1.8)
    bool _hasCharacter;      // 답에 root_locked가 있었는지(없으면 캐릭터 없음)
    bool _applying;   // 받은 값으로 칸을 맞추는 중이면 보내지 않는다(명세 07 §1.4)
    bool _rootLockedValid;
    bool _bodyStatsValid;
    bool _frameStatsValid;
    bool _faceRecordValid;
    IReadOnlyDictionary<string, string>? _transition;           // 마지막으로 받은 전환 연출. 답에 없으면 null
    IReadOnlyDictionary<string, string>? _transitionBeforeOff;  // "모두 끄기" 전 값. 메모리에만 둔다(명세 07 §1.4c)

    /// <summary>config.get을 보내 달라는 요청(설정 탭이 보일 때, 등록될 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    /// <summary>모듈 줄의 ⚙를 눌렀을 때</summary>
    public event Action? SettingsClicked;

    /// <summary>모듈 줄의 ⏻를 눌렀을 때(Vishamos 실행)</summary>
    public event Action? RunClicked;

    public VishamosSettingsTab()
    {
        _row = new ModuleRow(Module.Vishamos, hasToggle: false, TrayIcons.ColorOf(Health.Error), hasRefresh: true, runTip: "Vishamos 실행")
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        _row.RefreshClicked += Reload;
        _row.SettingsClicked += () => SettingsClicked?.Invoke();
        _row.RunClicked += () => RunClicked?.Invoke();

        _recenterBody = RecenterButton("몸 정면", "body");
        _recenterHead = RecenterButton("머리 정면", "head");
        _recenterRoot = RecenterButton("위치 원점", "root");
        _rootLocked = new CheckBox { Text = "위치 고정", AutoSize = true };
        _rootLocked.CheckedChanged += (_, _) => { if (!_applying) Send(MessageParser.RootLockedKey, _rootLocked.Checked); };
        var calibrate = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        calibrate.Controls.Add(_recenterBody);
        calibrate.Controls.Add(_recenterHead);
        calibrate.Controls.Add(_recenterRoot);
        var calibrateGroup = Group("보정", Column(calibrate, _rootLocked));

        var transitionRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MaximumSize = new Size(640, 0) };
        foreach (var (kind, name, _, choices) in Transitions)
            transitionRow.Controls.Add(TransitionPicker(kind, name, choices));
        _transitionToggle = new Button { Text = "모두 끄기", AutoSize = true };
        _transitionToggle.Click += (_, _) => ToggleTransitions();
        var transitionGroup = Group("전환 연출", Column(transitionRow, _transitionToggle), transitionRow);

        _statsLine = WrapLabel();
        _bodyStats = new CheckBox { Text = "Body 수신 통계", AutoSize = true };
        _bodyStats.CheckedChanged += (_, _) =>
        {
            if (_applying) return;
            if (!_bodyStats.Checked) _statsLine.Text = "";
            Send(MessageParser.BodyStatsKey, _bodyStats.Checked);
        };
        _frameLine = WrapLabel();
        _frameStats = new CheckBox { Text = "프레임 통계", AutoSize = true };
        _frameStats.CheckedChanged += (_, _) =>
        {
            if (_applying) return;
            if (!_frameStats.Checked) _frameLine.Text = "";
            Send(MessageParser.FrameStatsKey, _frameStats.Checked);
        };
        _faceRecord = new CheckBox { Text = "Face 기록", AutoSize = true };
        _faceRecord.CheckedChanged += (_, _) => { if (!_applying) Send(MessageParser.FaceRecordKey, _faceRecord.Checked); };
        var diagGroup = Group("진단", Column(_bodyStats, _statsLine, _frameStats, _frameLine, _faceRecord), _statsLine, _frameLine);

        _alertLine = WrapLabel();
        var alertGroup = Group("최근 알림", _alertLine, _alertLine);

        // 한 칸짜리 표: 줄과 그룹이 탭 폭에 맞춰 양옆으로 늘어난다(명세 07 §1.1)
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            AutoScroll = true,
            Padding = new Padding(6),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(_row);
        root.Controls.Add(calibrateGroup);
        root.Controls.Add(transitionGroup);
        root.Controls.Add(diagGroup);
        root.Controls.Add(alertGroup);
        Controls.Add(root);

        VisibleChanged += (_, _) => { if (Visible) Reload(); };   // 설정 하위 탭이 보이게 될 때(명세 07 §2.1 ①)
        UpdateView();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>
    /// 서버가 알려 준 11의 연결 상태(§2.3). 연결이 없다가 생기면 보이는 동안 다시 읽는다(§2.1 ②).
    /// 연결이 없어지면 받은 답은 잊고(체크는 마지막 값을 둠) 버튼을 막는다(§1.8).
    /// </summary>
    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected) _configLoaded = false;
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>⏻(Vishamos 실행)를 누를 수 있게 하거나 막는다(명세 05 §1.10). 조건은 TrayContext가 정한다.</summary>
    public void SetRunEnabled(bool enabled) => _row.SetRunEnabled(enabled);

    /// <summary>11 연결이 하나라도 있다(연결됨 또는 지연).</summary>
    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    /// <summary>Vishamos의 config.get 답. 체크를 받은 값으로 맞춘다(§2.2). 재접속 간격 등은 ⚙ 창이 받는다.</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _applying = true;
        try
        {
            _rootLockedValid = config.RootLocked != null;
            if (config.RootLocked is bool locked) _rootLocked.Checked = locked;

            _bodyStatsValid = config.BodyStats != null;
            if (config.BodyStats is bool stats)
            {
                _bodyStats.Checked = stats;
                if (!stats) _statsLine.Text = "";
            }

            _frameStatsValid = config.FrameStats != null;
            if (config.FrameStats is bool frame)
            {
                _frameStats.Checked = frame;
                if (!frame) _frameLine.Text = "";
            }

            _faceRecordValid = config.FaceRecord != null;
            if (config.FaceRecord is bool face) _faceRecord.Checked = face;
        }
        finally { _applying = false; }
        ApplyTransition(config.Transition);
        _configLoaded = true;
        _hasCharacter = config.RootLockedPresent;
        UpdateView();
    }

    /// <summary>Body 통계 줄을 덮어쓴다. 체크가 꺼져 있으면 버린다(§3.2). text는 "[Body 통계]"를 뺀 나머지.</summary>
    public void SetBodyStats(DateTime time, string text)
    {
        if (_bodyStats.Checked) _statsLine.Text = $"{time:HH:mm:ss} {text}";
    }

    /// <summary>프레임 통계 줄을 덮어쓴다. 체크가 꺼져 있으면 버린다(§3.2a). text는 "[프레임 통계]"를 뺀 나머지.</summary>
    public void SetFrameStats(DateTime time, string text)
    {
        if (_frameStats.Checked) _frameLine.Text = $"{time:HH:mm:ss} {text}";
    }

    /// <summary>최근 알림 한 줄을 바꾼다(§1.7). text는 "[등급] message".</summary>
    public void SetLastAlert(DateTime time, string text) => _alertLine.Text = $"{time:HH:mm:ss} {text}";

    // ── 보내기 ──────────────────────────────────────────────

    /// <summary>11 연결이 없으면 보내지 않는다(§2.5).</summary>
    void Reload()
    {
        if (IsConnected) GetRequested?.Invoke();
    }

    void Send(string key, object value)
    {
        if (IsConnected) SetRequested?.Invoke(JsonSerializer.Serialize(new Dictionary<string, object> { [key] = value }));
    }

    // ── 전환 연출 ───────────────────────────────────────────

    Control TransitionPicker(string kind, string name, (string Id, string Name)[] choices)
    {
        var box = new NoWheelComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
        foreach (var (id, text) in choices) box.Items.Add(new Choice(id, text));
        // SelectionChangeCommitted는 사용자가 고를 때만 온다. 받은 값으로 맞출 때는 보내지 않는다(명세 07 §1.4a)
        box.SelectionChangeCommitted += (_, _) =>
        {
            if (box.SelectedItem is not Choice choice) return;
            _transitionBeforeOff = null;   // 하나씩 고치면 기억한 값은 버린다. 그 뒤 "되돌리기"는 기본값(§1.4c)
            Send(MessageParser.TransitionKey, new Dictionary<string, string> { [kind] = choice.Id });
        };
        _transitionBoxes[kind] = box;

        var pair = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 0, 6, 0) };
        pair.Controls.Add(new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left });
        pair.Controls.Add(box);
        return pair;
    }

    /// <summary>
    /// 받은 값으로 칸을 맞춘다. 값이 같으면 건드리지 않는다(답이 자주 와서 펼친 목록이 닫히거나 깜빡이지 않게).
    /// 값이 없는 종류는 마지막 값을 둔 채 UpdateView가 막는다.
    /// </summary>
    void ApplyTransition(IReadOnlyDictionary<string, string>? transition)
    {
        _transition = transition;
        if (transition == null) return;
        foreach (var (kind, _, _, choices) in Transitions)
        {
            if (!transition.TryGetValue(kind, out var id)) continue;
            var box = _transitionBoxes[kind];
            if ((box.SelectedItem as Choice)?.Id == id) continue;

            while (box.Items.Count > choices.Length) box.Items.RemoveAt(choices.Length);   // 앞서 넣은 목록 밖 id
            int index = Array.FindIndex(choices, c => c.Id == id);
            box.SelectedIndex = index >= 0 ? index : box.Items.Add(new Choice(id, id));   // 목록에 없으면 id 그대로(§1.4b)
        }
    }

    /// <summary>받은 값이 모두 none(이때 버튼은 "되돌리기")</summary>
    bool TransitionsOff => _transition is { Count: > 0 } && _transition.Values.All(id => id == NoTransition);

    /// <summary>네 종류를 한 번에 보낸다: 모두 끄기, 또는 끄기 전 값(없으면 규약 기본값)으로 되돌리기(§1.4c).</summary>
    void ToggleTransitions()
    {
        bool restore = TransitionsOff;
        var values = Transitions.ToDictionary(t => t.Kind,
            t => !restore ? NoTransition : _transitionBeforeOff?.GetValueOrDefault(t.Kind) ?? t.Default);
        // 끄기 전 값은 마지막으로 받은 값. 답이 오기 전에 한 번 더 눌러도 같은 값이 남는다
        if (!restore) _transitionBeforeOff = _transition;
        Send(MessageParser.TransitionKey, values);
    }

    // ── 화면 ────────────────────────────────────────────────

    void UpdateView()
    {
        var (health, text) = _link switch
        {
            VishamosLink.NotLinked => (Health.Error, "시냅스 미연결"),
            VishamosLink.Checking => (Health.Warning, "확인 중"),
            VishamosLink.Connected => (Health.Ok, "연결됨"),
            VishamosLink.Delay => (Health.Warning, "지연"),
            _ => (Health.Error, "연결 안 됨"),
        };
        _row.SetState(health, text);

        // §1.8: 연결이 없으면 모두 비활성, 연결돼도 답을 받기 전이면 ⟳만, 답에 root_locked가 없으면 보정·위치 고정만, transition이 없으면 전환 연출만 비활성. ⚙는 늘 활성, ⏻는 SetRunEnabled가 정한다
        bool linked = IsConnected && _configLoaded;
        bool hasCharacter = linked && _hasCharacter;
        _row.SetRefreshEnabled(IsConnected);
        _recenterBody.Enabled = _recenterHead.Enabled = _recenterRoot.Enabled = hasCharacter;
        _rootLocked.Enabled = hasCharacter && _rootLockedValid;
        _bodyStats.Enabled = linked && _bodyStatsValid;
        _frameStats.Enabled = linked && _frameStatsValid;
        _faceRecord.Enabled = linked && _faceRecordValid;
        foreach (var (kind, box) in _transitionBoxes)
            box.Enabled = linked && _transition?.ContainsKey(kind) == true;
        _transitionToggle.Enabled = linked && _transition is { Count: > 0 };
        _transitionToggle.Text = TransitionsOff ? "되돌리기" : "모두 끄기";
    }

    Button RecenterButton(string text, string value)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => Send(MessageParser.RecenterKey, value);   // 성공은 표시하지 않는다(§1.3)
        return button;
    }

    // 받은 문장을 그대로 보이는 칸이라 &를 단축키 표시로 해석하지 않는다. 최대 폭은 그룹 폭에 맞춰 Group이 바꾼다
    static Label WrapLabel() => new() { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(640, 0), Margin = new Padding(3, 6, 3, 3) };

    /// <summary>
    /// 내용을 제목 아래 영역에 채우는 그룹 상자. 폭은 탭 폭에 맞추고(양옆 맞춤), wrap으로 넘긴 칸(긴 글, 전환 연출 줄)은 그룹 폭에서 줄바꿈한다.
    /// 자동 크기는 제목 글자 폭을 계산하지 않아서, 내용이 빈 줄이어도 제목이 잘리지 않도록 최소 폭을 둔다.
    /// </summary>
    static GroupBox Group(string text, Control content, params Control[] wrap)
    {
        var group = new GroupBox
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(GroupMinWidth, 0),
            Padding = new Padding(6, 3, 6, 6),
            Margin = new Padding(3, 6, 3, 3),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        content.Dock = DockStyle.Fill;   // Dock이 없으면 (0,0), 곧 제목 자리에 놓인다
        group.Controls.Add(content);
        if (wrap.Length > 0)
            group.SizeChanged += (_, _) =>
            {
                foreach (var item in wrap)
                    item.MaximumSize = new Size(Math.Max(1, group.ClientSize.Width - group.Padding.Horizontal - item.Margin.Horizontal), 0);
            };
        return group;
    }

    /// <summary>마우스 휠로 값이 바뀌지 않는 콤보(명세 07 §1.4a). 펼친 목록의 휠 스크롤은 그대로 둔다</summary>
    sealed class NoWheelComboBox : ComboBox
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // Handled면 콤보의 기본 처리(값 바꾸기)를 하지 않는다
            if (!DroppedDown && e is HandledMouseEventArgs handled) handled.Handled = true;
            else base.OnMouseWheel(e);
        }
    }

    static FlowLayoutPanel Column(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        panel.Controls.AddRange(controls);
        return panel;
    }
}
