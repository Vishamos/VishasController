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
/// 비샤모스 › 설정 하위 탭(명세 07): 모듈 줄(⟳ ⏻ ⚙), 보정, 진단(Body 수신 통계·프레임 통계), 최근 알림.
/// 연결 상태는 서버가 알려 주는 기기 연결 표로 정한다(§2.3). 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// 재접속 간격·등록 대기 같은 기기 설정 칸은 ⚙ 창에 있다(명세 05 §1.7).
/// </summary>
public sealed class VishamosSettingsTab : UserControl
{
    const int GroupMinWidth = 260;  // 보정 그룹(버튼 3개) 폭에 맞춘 그룹 최소 폭

    readonly ModuleRow _row;
    readonly Button _recenterBody;
    readonly Button _recenterHead;
    readonly Button _recenterRoot;
    readonly CheckBox _rootLocked;
    readonly CheckBox _bodyStats;
    readonly Label _statsLine;
    readonly CheckBox _frameStats;
    readonly Label _frameLine;
    readonly Label _alertLine;

    VishamosLink _link = VishamosLink.NotLinked;
    bool _configLoaded;      // 지금 연결에서 config.get 답을 받았는지. 연결이 없어지면 false(§1.8)
    bool _hasCharacter;      // 답에 root_locked가 있었는지(없으면 캐릭터 없음)
    bool _applying;   // 받은 값으로 칸을 맞추는 중이면 보내지 않는다(명세 07 §1.4)
    bool _rootLockedValid;
    bool _bodyStatsValid;
    bool _frameStatsValid;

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
        var diagGroup = Group("진단", Column(_bodyStats, _statsLine, _frameStats, _frameLine), _statsLine, _frameLine);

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
        }
        finally { _applying = false; }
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

        // §1.8: 연결이 없으면 모두 비활성, 연결돼도 답을 받기 전이면 ⟳만, 답에 root_locked가 없으면 보정·위치 고정만 비활성. ⚙는 늘 활성, ⏻는 SetRunEnabled가 정한다
        bool linked = IsConnected && _configLoaded;
        bool hasCharacter = linked && _hasCharacter;
        _row.SetRefreshEnabled(IsConnected);
        _recenterBody.Enabled = _recenterHead.Enabled = _recenterRoot.Enabled = hasCharacter;
        _rootLocked.Enabled = hasCharacter && _rootLockedValid;
        _bodyStats.Enabled = linked && _bodyStatsValid;
        _frameStats.Enabled = linked && _frameStatsValid;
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
    /// 내용을 제목 아래 영역에 채우는 그룹 상자. 폭은 탭 폭에 맞추고(양옆 맞춤), wrap으로 넘긴 긴 글 칸은 그룹 폭에서 줄바꿈한다.
    /// 자동 크기는 제목 글자 폭을 계산하지 않아서, 내용이 빈 줄이어도 제목이 잘리지 않도록 최소 폭을 둔다.
    /// </summary>
    static GroupBox Group(string text, Control content, params Label[] wrap)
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
                foreach (var label in wrap)
                    label.MaximumSize = new Size(Math.Max(1, group.ClientSize.Width - group.Padding.Horizontal - label.Margin.Horizontal), 0);
            };
        return group;
    }

    static FlowLayoutPanel Column(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        panel.Controls.AddRange(controls);
        return panel;
    }
}
