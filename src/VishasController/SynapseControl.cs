using VishasController.Net;
using VishasController.UI;
using LinkState = VishasController.Net.LinkState;   // WinForms에도 같은 이름이 있다

namespace VishasController;

/// <summary>
/// 시냅스(서버) 모듈: 서버 연결 단계, 기기 연결 표, 서버 실행·종료 코드, 서버 명령, 서버 로그·설정 답(명세 01·03).
/// 클라이언트 만들기·다시 접속과 다른 모듈 조율은 TrayContext가 맡는다. 모든 메서드는 UI 스레드에서 부른다.
/// </summary>
public sealed class SynapseControl : IModuleControl
{
    static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(5);  // 이 시간 안에 RestartLimit번 꺼지면 다시 켜지 않는다(명세 03 §3.2)
    const int RestartLimit = 3;
    static readonly long NotFoundWindowMs = 3000;

    readonly MainForm _mainForm;
    readonly AppSettings _settings;
    readonly ServerProcess _server;
    readonly Queue<DateTime> _crashTimes = new();   // 다시 켜는 종료 코드(1 등)로 끝난 시각
    readonly Action<string, string, ToolTipIcon, bool, bool> _showBalloon;   // (제목, 내용, 아이콘, 상태 알림인지, 인증 풍선인지)
    readonly Action _refresh;          // 화면 전체를 다시 맞춘다
    readonly Action _onRegistered;     // 등록될 때마다(감지 확정 값을 다시 보낸다, 명세 08 §6.3)
    readonly Func<long> _lastDeviceSend;   // 마지막으로 11·31에 보낸 시각(Environment.TickCount64). 직후의 404를 로그에 남기지 않으려는 것(명세 07 §2.4)
    readonly Dictionary<int, DeviceConn> _devices = new();   // 기기 연결 표: 연결 번호 → 연결(명세 01 §3.6·§3.7). 서버와 끊기면 비운다

    SynapseClient? _client;     // 이벤트를 단 클라이언트
    LinkState _link = LinkState.Stopped;
    string _linkDetail = "";
    bool _everRegistered;
    LinkState _settledLink = LinkState.Stopped;   // 접속 중·등록 중을 뺀 마지막 단계(409 재시도마다 풍선이 반복되지 않게)
    bool _shutdownSent;                   // server.shutdown을 보냈고 아직 끊기지 않음
    string? _phaseText;                   // 등록 전 시냅스 줄에 연결 글자 대신 보일 서버 상태(예: "서버 꺼짐", 명세 03 §2.9)
    Health _phaseHealth;
    bool _autoRunPending;                 // "컨트롤러가 켜지면 자동 실행": 첫 접속 결과를 기다리는 중(명세 03 §2.7)
    bool _deviceListReceived;             // 등록 뒤 client.list를 받았는지(전에는 기기 점이 노랑, 명세 03 §2.8)

    public SynapseControl(MainForm mainForm, AppSettings settings, SynchronizationContext ui,
        Action<string, string, ToolTipIcon, bool, bool> showBalloon, Action refresh, Action onRegistered, Func<long> lastDeviceSend)
    {
        _mainForm = mainForm;
        _settings = settings;
        _showBalloon = showBalloon;
        _refresh = refresh;
        _onRegistered = onRegistered;
        _lastDeviceSend = lastDeviceSend;
        _server = new ServerProcess(ui);
        _server.Exited += OnServerExited;
        _autoRunPending = settings.Synapse.AutoRun;
    }

    /// <summary>열려 있는 시냅스 ⚙️ 창(서버 설정 답을 넣을 곳)</summary>
    public ModuleSettingsForm? SettingsDialog { get; set; }

    /// <summary>서버 연결 단계</summary>
    public LinkState Link => _link;

    /// <summary>시냅스에 등록돼 있는지</summary>
    public bool Registered => _link == LinkState.Registered;

    /// <summary>등록 뒤 client.list를 받았는지</summary>
    public bool DeviceListReceived => _deviceListReceived;

    /// <summary>시냅스 점 색. 트레이 아이콘 색도 이것 그대로다(명세 02 §2.4·§2.7, 명세 03 §2.9)</summary>
    public Health Health => _link != LinkState.Registered && _phaseText != null ? _phaseHealth : _link switch
    {
        LinkState.Registered => Health.Ok,
        LinkState.Unsupported or LinkState.Forbidden or LinkState.Conflict => Health.Error,
        LinkState.Stopped => _client == null ? Health.Error : Health.Warning,   // 클라이언트 없음 = 주소 형식 오류, 있으면 시작 전
        LinkState.Waiting => Health.Error,   // 재접속 대기
        _ => Health.Warning,
    };

    public void Attach(SynapseClient client)
    {
        _client = client;
        client.ServerLogReceived += OnServerLog;
        client.ServerConfigReceived += OnServerConfig;
        client.ServerError += OnServerError;
    }

    public void Detach(SynapseClient client)
    {
        client.ServerLogReceived -= OnServerLog;
        client.ServerConfigReceived -= OnServerConfig;
        client.ServerError -= OnServerError;
        if (_client == client) _client = null;
    }

    /// <summary>기기 연결 표를 비운다. 다시 등록하면 client.list로 받는다(명세 01 §3.4)</summary>
    public void Clear()
    {
        _devices.Clear();
        _deviceListReceived = false;
    }

    public string? UpdateView()
    {
        // ⏻ 실행: 등록되지 않았고 띄운 서버가 살아 있지 않을 때만. 끄기: 등록됐고 끄기를 아직 보내지 않았을 때만(명세 05 §2.6)
        bool runEnabled = _link == LinkState.Registered
            ? !_shutdownSent
            : _link is not (LinkState.Forbidden or LinkState.Conflict) && !_server.IsRunning;
        _mainForm.SetSynapse(Health, SynapseText(), _link == LinkState.Registered, runEnabled);
        return $"서버: {ServerText()}";
    }

    /// <summary>앱 종료: 서버는 끄지 않고 놓아준다(명세 03 §4.3)</summary>
    public void ReleaseServer() => _server.Detach();

    // ── 연결 단계 ───────────────────────────────────────────

    /// <summary>서버 주소가 올바르지 않아 클라이언트를 만들지 못했을 때</summary>
    public void OnInvalidUrl()
    {
        _link = LinkState.Stopped;
        _linkDetail = "서버 주소가 올바르지 않음";
        _mainForm.AddLog(Module.Synapse, _linkDetail);
    }

    /// <summary>일부러 다시 접속할 때: 끊는 동안 🟢가 남지 않게 먼저 "접속 중"으로 두고, 끊김·재연결 풍선이 뜨지 않게 한다(명세 01 §2.9b)</summary>
    public void ResetLink()
    {
        _link = LinkState.Connecting;   // 새 클라이언트의 첫 "접속 중"이 등록됨→끊김으로 보이지 않게 한다
        _linkDetail = "";
        _everRegistered = false;
        _settledLink = LinkState.Stopped;
    }

    /// <summary>연결 단계가 바뀌었을 때. 다른 모듈의 상태 비우기와 화면 갱신은 TrayContext가 한다</summary>
    public void OnLinkStateChanged(LinkState state, string detail)
    {
        var prev = _link;
        _link = state;
        _linkDetail = detail;

        bool shutDown = prev == LinkState.Registered && state != LinkState.Registered && _shutdownSent;
        if (shutDown)
        {
            // 서버 끄기를 보낸 뒤 끊긴 것은 의도한 종료라 끊김 풍선을 띄우지 않는다(명세 03 §4.2).
            // _shutdownSent는 남겨 두어, 띄운 서버가 끝나도 다시 켜지 않게 한다(다음 등록·실행 때 지움)
            SetPhase("서버 꺼짐", Health.Error);
        }
        else if (prev == LinkState.Registered && state != LinkState.Registered && state != LinkState.Stopped)
            _showBalloon("서버 연결 끊김", "다시 접속하는 동안 채팅을 받지 못합니다.", ToolTipIcon.Warning, true, false);
        else if (state == LinkState.Registered && _everRegistered)
            _showBalloon("서버 다시 연결됨", "끊긴 동안의 채팅은 받지 못했습니다.", ToolTipIcon.Info, true, false);
        else if (state == LinkState.Unsupported && prev != LinkState.Unsupported)
            _showBalloon("서버가 컨트롤러를 지원하지 않음", "서버에 시그니처 41이 아직 없습니다. 1분마다 다시 시도합니다.", ToolTipIcon.Error, true, false);

        // 등록 거부(403·409)는 이 상태로 바뀌는 순간 한 번만 알린다(명세 03 §1.6)
        if (state is LinkState.Forbidden or LinkState.Conflict && _settledLink != state)
            _showBalloon("서버 등록 거부", ServerText(), ToolTipIcon.Error, true, false);
        if (state is not (LinkState.Connecting or LinkState.Registering)) _settledLink = state;

        if (state == LinkState.Registered)
        {
            _everRegistered = true;
            _phaseText = null;
            _shutdownSent = false;
            _onRegistered();
        }
        // 403·409는 재시도 예정("· 60초 후 다시 시도")까지 로그에 남긴다(명세 01 §2.7·§2.8, 03 §4). 이 설명은 고정 글자라 주소가 섞이지 않는다
        _mainForm.AddLog(Module.Synapse, state is LinkState.Forbidden or LinkState.Conflict ? detail : LinkText());
        // 자동 실행: 먼저 접속해 보고 첫 접속이 실패했을 때만 서버를 띄운다(명세 03 §2.7). 거부(403·409·404)는 실패로 보지 않는다
        if (_autoRunPending && state is not (LinkState.Connecting or LinkState.Registering))
        {
            _autoRunPending = false;
            if (state == LinkState.Waiting) StartServer();
        }
        if (SettingsDialog != null && (prev == LinkState.Registered) != (state == LinkState.Registered))
        {
            SettingsDialog.SetDeviceLinked(state == LinkState.Registered);
            if (state == LinkState.Registered) _ = RequestServerConfigAsync();
        }
    }

    /// <summary>등록 전 시냅스 줄에 보일 서버 상태를 정하고 로그에 남긴다. 등록되면 지워진다.</summary>
    void SetPhase(string text, Health health)
    {
        if (_phaseText != text) _mainForm.AddLog(Module.Synapse, text);   // 끊김과 종료 코드가 둘 다 "서버 꺼짐"을 정할 수 있다
        _phaseText = text;
        _phaseHealth = health;
    }

    // ── 서버 실행·종료 코드 (명세 03 §2·§3) ─────────────────

    void StartServer()
    {
        if (_server.IsRunning) return;
        var folder = _settings.Synapse.Path;
        if (folder.Length == 0) return;   // 폴더가 비었으면 아무것도 하지 않는다(명세 03 §2.5)
        _shutdownSent = false;
        var failure = _server.Start(folder);
        if (failure == null) SetPhase("서버 시작 중", Health.Warning);
        else SetPhase(failure, Health.Error);
        _refresh();
    }

    void OnServerExited(int code)
    {
        _mainForm.AddLog(Module.Synapse, $"서버 종료 코드 {code}");   // 명세 03 §3.4

        // 0, 또는 서버 끄기를 보낸 뒤: 다시 켜지 않는다(명세 03 §3.1·§4.2)
        if (code == 0 || _shutdownSent)
        {
            SetPhase("서버 꺼짐", Health.Error);
        }
        else if (code is >= 2 and <= 5)
        {
            var text = code switch
            {
                2 => "서버 시작 실패: .env 로드 실패",
                3 => "서버 시작 실패: 설정 파일 읽기 실패",
                4 => "서버 시작 실패: 포트 사용 중(이미 실행 중일 수 있음)",   // 접속 시도는 계속한다
                _ => "서버 시작 실패",
            };
            SetPhase(text, Health.Error);
            _showBalloon("서버 시작 실패", text, ToolTipIcon.Error, true, false);
        }
        else
        {
            // 1과 그 밖의 코드: 다시 켠다. 5분 안에 3번 끝나면 멈춘다(명세 03 §3.2)
            var now = DateTime.UtcNow;
            _crashTimes.Enqueue(now);
            while (_crashTimes.Peek() < now - RestartWindow) _crashTimes.Dequeue();
            if (_crashTimes.Count >= RestartLimit)
            {
                _crashTimes.Clear();
                SetPhase("서버가 계속 꺼짐", Health.Error);
                _showBalloon("서버가 계속 꺼짐", "5분 안에 3번 꺼져 다시 켜지 않습니다. 시냅스 로그를 확인해 주세요.", ToolTipIcon.Error, true, false);
            }
            else
            {
                StartServer();
                return;   // StartServer가 화면을 맞춘다
            }
        }
        _refresh();
    }

    // ── 서버 명령 (명세 03 §4) ──────────────────────────────

    /// <summary>시냅스 ⏻: 등록 전에는 서버 실행, 등록 뒤에는 확인 창을 거쳐 서버 끄기(명세 05 §1.1·§4.1).</summary>
    public void OnRunClicked()
    {
        if (_link != LinkState.Registered) { StartServer(); return; }
        // 방송 중 잘못 누르면 채팅이 끊기므로 확인 창을 거친다
        var answer = MessageBox.Show(_mainForm, "서버를 끕니다. 방송 중이면 채팅을 받지 못하게 됩니다.\n서버를 끌까요?", "서버 끄기",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes) _ = ShutdownServerAsync();
    }

    async Task ShutdownServerAsync()
    {
        if (_client == null || _link != LinkState.Registered) return;
        _shutdownSent = true;
        _refresh();   // 끊길 때까지 ⏻ 비활성
        bool sent = await _client.SendShutdownAsync();
        if (!sent) _shutdownSent = false;
        _mainForm.AddLog(Module.Synapse, sent ? "서버 끄기 요청 보냄" : "서버 끄기 요청을 보내지 못함");
        if (!sent) _refresh();
    }

    /// <summary>서버 config.get을 보낸다. 답은 OnServerConfig가 받는다</summary>
    public async Task RequestServerConfigAsync()
    {
        if (_client == null) return;
        if (!await _client.RequestConfigAsync()) _mainForm.AddLog(Module.Synapse, "서버 설정 요청을 보내지 못함");
    }

    void OnServerLog(ServerLog log) => _mainForm.AddLog(Module.Synapse, log.Text, log.Level, log.Time.LocalDateTime);   // 풍선은 띄우지 않는다(명세 03 §5.4)

    void OnServerError(int code, string msg)
    {
        if (code == 404 && Environment.TickCount64 - _lastDeviceSend() < NotFoundWindowMs) return;   // 11로 보낸 직후의 404는 남기지 않는다(명세 07 §2.4). 연결 상태는 이것으로 판단하지 않는다
        _mainForm.AddLog(Module.Synapse, $"에러 {code} {msg}");   // 등록 뒤 서버 에러는 로그 탭에만(명세 01 §2.9)
    }

    /// <summary>서버 config.get 답. config.set 뒤에도 이 답이 최종 값이다(명세 03 §4.4).</summary>
    void OnServerConfig(int minutes)
    {
        _mainForm.AddLog(Module.Synapse, $"서버 자동 종료 시간: {minutes}분");
        SettingsDialog?.SetDeviceValue(ModuleSettingsForm.ShutdownKey, minutes);
    }

    // ── 기기 연결 상태 (명세 01 §3.6∼§3.8, 명세 03 §2.6∼§2.8) ──

    /// <summary>client.list: 표를 통째로 바꾼다.</summary>
    public void SetDeviceList(IReadOnlyList<DeviceConn> conns)
    {
        _devices.Clear();
        foreach (var c in conns) _devices[c.Index] = c;
        _deviceListReceived = true;
    }

    /// <summary>client.status: connected·delay면 넣거나 바꾸고, disconnected면 뺀다. reason은 쓰지 않는다.</summary>
    public void SetDeviceStatus(DeviceConn conn)
    {
        if (conn.State == DeviceLinkState.Disconnected) _devices.Remove(conn.Index);
        else _devices[conn.Index] = conn;
    }

    /// <summary>한 시그니처의 연결을 합친다: 하나라도 connected면 Connected, 아니고 delay가 있으면 Delay, 없으면 null(명세 03 §2.7).</summary>
    public DeviceLinkState? DeviceState(int signature)
    {
        DeviceLinkState? result = null;
        foreach (var d in _devices.Values)
        {
            if (d.Signature != signature) continue;
            if (d.State == DeviceLinkState.Connected) return DeviceLinkState.Connected;
            result = DeviceLinkState.Delay;
        }
        return result;
    }

    /// <summary>한 시그니처의 연결 수</summary>
    public int DeviceCount(int signature) => _devices.Values.Count(d => d.Signature == signature);

    /// <summary>기기 점 색(명세 03 §2.8): 시냅스 미등록 🔴, 등록 뒤 client.list 전 🟡, 그 뒤 연결됨 🟢 / 지연 🟡 / 없음 🔴.</summary>
    public Health DeviceHealth(int signature) =>
        _link != LinkState.Registered ? Health.Error
        : !_deviceListReceived ? Health.Warning
        : DeviceState(signature) switch
        {
            DeviceLinkState.Connected => Health.Ok,
            DeviceLinkState.Delay => Health.Warning,
            _ => Health.Error,
        };

    /// <summary>시냅스에 등록돼 있고 그 기기가 연결돼 있으면 클라이언트, 아니면 null. 기기로 보내기 전에 쓴다(명세 07 §2.5, 05 §6.1)</summary>
    public SynapseClient? LinkedClient(int signature) =>
        _client != null && _link == LinkState.Registered && DeviceState(signature) != null ? _client : null;

    // ── 글자 ────────────────────────────────────────────────

    /// <summary>트레이 툴팁·등록 거부 풍선에 쓰는 서버 상태 글자</summary>
    string ServerText() => _link switch
    {
        LinkState.Stopped => string.IsNullOrEmpty(_linkDetail) ? "중지" : _linkDetail,
        LinkState.Connecting => "접속 중",
        LinkState.Registering => "등록 중",
        LinkState.Registered => "연결됨",
        LinkState.Waiting => WaitingText(),
        LinkState.Unsupported => "41 미지원(서버 업데이트 필요)",
        LinkState.Forbidden => "같은 PC 주소(localhost)로 접속해야 함",
        LinkState.Conflict => "다른 컨트롤러가 이미 연결됨",
        _ => "",
    };

    /// <summary>시냅스 줄 글자. 등록 전에는 서버 상태(서버 꺼짐 등)가 있으면 그것을, 없으면 연결 단계 글자를 쓴다.</summary>
    string SynapseText() => _link != LinkState.Registered && _phaseText != null ? _phaseText : LinkText();

    /// <summary>
    /// 시냅스 줄·로그에 쓰는 연결 단계 글자. 접속 중 설명(주소)과 끊긴 이유(예외 문구에 호스트가 섞일 수 있음)는 넣지 않는다.
    /// </summary>
    string LinkText()
    {
        switch (_link)
        {
            case LinkState.Registered:
                return "연결됨";
            case LinkState.Connecting:
                return "접속 중";
            default:
                return ServerText();
        }
    }

    /// <summary>
    /// 재접속 대기 글자. 설명은 "{이유} · N초 후 다시 접속" 형식인데, 이유(예외 문구)에 서버 호스트가 섞일 수 있어
    /// 트레이 툴팁·시냅스 줄·로그 어디에도 이유는 쓰지 않는다(CLAUDE.md 안전 규칙 1).
    /// </summary>
    string WaitingText()
    {
        int i = _linkDetail.LastIndexOf(" · ", StringComparison.Ordinal);
        return i >= 0 ? "연결 끊김" + _linkDetail[i..] : "연결 끊김";
    }
}
