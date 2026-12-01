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
/// 비샤모스 › 설정 하위 탭(명세 07): 상태와 설정 보기·변경, 보정, Body 수신 통계, 최근 알림.
/// 연결 상태는 서버가 알려 주는 기기 연결 표로 정한다(§2.3). 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// </summary>
public sealed class VishamosSettingsTab : UserControl
{
    const decimal MinSec = 0.1m;
    const decimal MaxSec = 60m;
    const int GroupMinWidth = 260;  // 보정 그룹(버튼 3개) 폭에 맞춘 그룹 최소 폭

    readonly Label _statusLabel;
    readonly Button _refresh;
    readonly Button _recenterBody;
    readonly Button _recenterHead;
    readonly Button _recenterRoot;
    readonly CheckBox _rootLocked;
    readonly NumericUpDown _reconnect;
    readonly NumericUpDown _registerTimeout;
    readonly Button _apply;
    readonly CheckBox _bodyStats;
    readonly Label _statsLine;
    readonly Label _alertLine;

    VishamosLink _link = VishamosLink.NotLinked;
    bool _configLoaded;      // 지금 연결에서 config.get 답을 받았는지. 연결이 없어지면 false(§1.8)
    bool _hasCharacter;      // 답에 root_locked가 있었는지(없으면 캐릭터 없음)
    bool _applying;   // 받은 값으로 칸을 맞추는 중이면 보내지 않는다(명세 07 §1.4)
    decimal? _reconnectLoaded;       // 받은 값. 못 받았거나 범위 밖이면 null(칸 비활성)
    decimal? _registerTimeoutLoaded;
    bool _rootLockedValid;
    bool _bodyStatsValid;

    /// <summary>config.get을 보내 달라는 요청(설정 탭이 보일 때, 등록될 때, [새로 고침])</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    public VishamosSettingsTab()
    {
        _statusLabel = new Label { AutoSize = true, Margin = new Padding(3, 8, 12, 3) };
        _refresh = new Button { Text = "새로 고침", AutoSize = true };
        _refresh.Click += (_, _) => Reload();
        var top = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        top.Controls.Add(_statusLabel);
        top.Controls.Add(_refresh);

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

        _reconnect = SecondsBox();
        _registerTimeout = SecondsBox();
        _apply = new Button { Text = "적용", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
        _apply.Click += (_, _) => Apply();
        var settingsTable = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3 };
        settingsTable.Controls.Add(Caption("재접속 간격(초)"), 0, 0);
        settingsTable.Controls.Add(_reconnect, 1, 0);
        settingsTable.Controls.Add(Caption("등록 대기(초)"), 0, 1);
        settingsTable.Controls.Add(_registerTimeout, 1, 1);
        settingsTable.Controls.Add(_apply, 2, 1);
        var header = Column(top, settingsTable);   // 연결 설정은 상태 줄과 한 덩어리로 둔다(그룹 상자 없음)

        _statsLine = WrapLabel();
        _bodyStats = new CheckBox { Text = "Body 수신 통계", AutoSize = true };
        _bodyStats.CheckedChanged += (_, _) =>
        {
            if (_applying) return;
            if (!_bodyStats.Checked) _statsLine.Text = "";
            Send(MessageParser.BodyStatsKey, _bodyStats.Checked);
        };
        var diagGroup = Group("진단", Column(_bodyStats, _statsLine));

        _alertLine = WrapLabel();
        var alertGroup = Group("최근 알림", _alertLine);

        var root = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(6),
        };
        root.Controls.Add(header);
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
    /// 연결이 없어지면 받은 답은 잊고(칸·체크는 마지막 값을 둠) 버튼을 막는다(§1.8).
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

    /// <summary>11 연결이 하나라도 있다(연결됨 또는 지연).</summary>
    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    /// <summary>Vishamos의 config.get 답. 칸과 체크를 모두 받은 값으로 맞춘다(§2.2).</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _applying = true;
        try
        {
            _reconnectLoaded = ShowLoaded(_reconnect, config.ReconnectSec);
            _registerTimeoutLoaded = ShowLoaded(_registerTimeout, config.RegisterTimeoutSec);

            _rootLockedValid = config.RootLocked != null;
            if (config.RootLocked is bool locked) _rootLocked.Checked = locked;

            _bodyStatsValid = config.BodyStats != null;
            if (config.BodyStats is bool stats)
            {
                _bodyStats.Checked = stats;
                if (!stats) _statsLine.Text = "";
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

    /// <summary>최근 알림 한 줄을 바꾼다(§1.7). text는 "[등급] message".</summary>
    public void SetLastAlert(DateTime time, string text) => _alertLine.Text = $"{time:HH:mm:ss} {text}";

    // ── 보내기 ──────────────────────────────────────────────

    /// <summary>11 연결이 없으면 보내지 않는다(§2.5).</summary>
    void Reload()
    {
        if (IsConnected) GetRequested?.Invoke();
    }

    void Send(string key, object value) => SendData(new Dictionary<string, object> { [key] = value });

    void SendData(Dictionary<string, object> data)
    {
        if (IsConnected) SetRequested?.Invoke(JsonSerializer.Serialize(data));
    }

    void Apply()
    {
        var data = new Dictionary<string, object>();
        if (Changed(_reconnect, _reconnectLoaded)) data[MessageParser.ReconnectSecKey] = _reconnect.Value;
        if (Changed(_registerTimeout, _registerTimeoutLoaded)) data[MessageParser.RegisterTimeoutSecKey] = _registerTimeout.Value;
        if (data.Count > 0) SendData(data);
    }

    // ── 화면 ────────────────────────────────────────────────

    static bool Changed(NumericUpDown box, decimal? loaded) => box.Enabled && loaded is decimal l && box.Value != l;

    /// <summary>받은 값이 범위 안이면 칸에 넣고 그 값을 돌려준다. 아니면 null(칸 비활성).</summary>
    static decimal? ShowLoaded(NumericUpDown box, double? value)
    {
        if (value is not double d || d < (double)MinSec || d > (double)MaxSec) return null;
        var rounded = Math.Round((decimal)d, 1);   // 칸은 소수 한 자리라, 받은 값도 그 자리로 맞춰 비교한다
        box.Value = rounded;
        return rounded;
    }

    void UpdateView()
    {
        _statusLabel.Text = "상태: " + _link switch
        {
            VishamosLink.NotLinked => "시냅스 미연결",
            VishamosLink.Checking => "확인 중",
            VishamosLink.Connected => "연결됨",
            VishamosLink.Delay => "지연",
            _ => "연결 안 됨",
        };

        // §1.8: 연결이 없으면 모두 비활성, 연결돼도 답을 받기 전이면 ⟳만, 답에 root_locked가 없으면 보정·위치 고정만 비활성
        bool linked = IsConnected && _configLoaded;
        bool hasCharacter = linked && _hasCharacter;
        _refresh.Enabled = IsConnected;
        _recenterBody.Enabled = _recenterHead.Enabled = _recenterRoot.Enabled = hasCharacter;
        _rootLocked.Enabled = hasCharacter && _rootLockedValid;
        _reconnect.Enabled = linked && _reconnectLoaded != null;
        _registerTimeout.Enabled = linked && _registerTimeoutLoaded != null;
        _bodyStats.Enabled = linked && _bodyStatsValid;
        UpdateApply();
    }

    void UpdateApply() =>
        _apply.Enabled = Changed(_reconnect, _reconnectLoaded) || Changed(_registerTimeout, _registerTimeoutLoaded);

    Button RecenterButton(string text, string value)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => Send(MessageParser.RecenterKey, value);   // 성공은 표시하지 않는다(§1.3)
        return button;
    }

    NumericUpDown SecondsBox()
    {
        var box = new NumericUpDown { DecimalPlaces = 1, Increment = 0.5m, Minimum = MinSec, Maximum = MaxSec, Value = 3m, Width = 80 };
        box.ValueChanged += (_, _) => UpdateApply();
        return box;
    }

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 12, 3) };

    // 받은 문장을 그대로 보이는 칸이라 &를 단축키 표시로 해석하지 않는다
    static Label WrapLabel() => new() { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(640, 0), Margin = new Padding(3, 6, 3, 3) };

    /// <summary>
    /// 내용을 제목 아래 영역에 채우는 그룹 상자. 자동 크기는 제목 글자 폭을 계산하지 않아서,
    /// 내용이 빈 줄이어도 제목이 잘리지 않고 그룹끼리 폭이 맞도록 최소 폭을 둔다.
    /// </summary>
    static GroupBox Group(string text, Control content)
    {
        var group = new GroupBox
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(GroupMinWidth, 0),
            Padding = new Padding(6, 3, 6, 6),
            Margin = new Padding(3, 6, 3, 3),
        };
        content.Dock = DockStyle.Fill;   // Dock이 없으면 (0,0), 곧 제목 자리에 놓인다
        group.Controls.Add(content);
        return group;
    }

    static FlowLayoutPanel Column(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        panel.Controls.AddRange(controls);
        return panel;
    }
}
