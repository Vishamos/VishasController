using System.Text.Json.Nodes;
using VishasController.Net;
using VishasController.UI;

namespace VishasController;

/// <summary>
/// 바디 제어 상태(명세 05 §6): ▶️/⏹️ 토글과 기준 자세 다시 재기. ▶️/⏹️·다시 재기 표시는 만지지 않고 Changed로 알린다.
/// 바디 로그를 로그 탭에 넣고, 열려 있는 ⚙️ 창의 칸을 채우고 막는다.
/// 타이머는 UI 스레드 타이머라 모든 메서드는 UI 스레드에서 부른다. 바디 ⚙️ 창이 닫혀 있어도 상태를 이어 간다(§6.6).
/// </summary>
public sealed class BodyControl : IModuleControl, IDisposable
{
    static readonly TimeSpan ToggleTimeout = TimeSpan.FromSeconds(5);        // §6.3
    static readonly TimeSpan CalibrateTimeout = TimeSpan.FromSeconds(15);    // §6.6 (Body는 길어도 10초에 끝냄)

    /// <summary>다시 재기 진행. Ended = root_calibrate가 false로 돌아왔지만 결과 로그는 아직(§6.5)</summary>
    enum Calibration { None, Measuring, Ended, Saved, Failed, NoReply, Disconnected }

    readonly Func<string, Task<bool>> _send;   // config.set의 data JSON을 바디로 보낸다. 보내지 못하면 false
    readonly Action<string, LogLevel> _log;    // 로그 탭 "바디"에 한 줄
    readonly System.Windows.Forms.Timer _toggleTimer = new() { Interval = (int)ToggleTimeout.TotalMilliseconds };
    readonly System.Windows.Forms.Timer _calibrateTimer = new() { Interval = (int)CalibrateTimeout.TotalMilliseconds };

    BodyConfig? _config;        // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null(§6.1)
    bool _linked;
    bool _togglePending;        // ▶️/⏹️를 보내고 답을 기다리는 중
    int _toggleSeq;             // 보내는 동안 상황이 바뀌었는지 가리는 번호(늦게 끝난 보내기가 새 상태를 덮지 않게)
    int _calibrateSeq;
    Calibration _cal;

    /// <summary>화면에 보일 값이 바뀌었을 때</summary>
    public event Action? Changed;

    /// <summary>연결이 생겨 config.get을 보내야 할 때(§6.1)</summary>
    public event Action? ConfigRequested;

    readonly MainForm _mainForm;
    readonly Func<bool> _isLinked;   // 시냅스 등록 + 기기 연결 표에 31이 있음

    public BodyControl(Func<string, Task<bool>> send, Action<string, LogLevel> log, MainForm mainForm, Func<bool> isLinked)
    {
        _send = send;
        _log = log;
        _mainForm = mainForm;
        _isLinked = isLinked;
        _toggleTimer.Tick += (_, _) => OnToggleTimeout();
        _calibrateTimer.Tick += (_, _) => OnCalibrateTimeout();
    }

    // ── 모듈 공통 ───────────────────────────────────────────

    /// <summary>열려 있는 바디 ⚙️ 창(config.get 답과 다시 재기 상태를 넣을 곳)</summary>
    public ModuleSettingsForm? SettingsDialog { get; set; }

    public void Attach(SynapseClient client)
    {
        client.BodyLogReceived += OnDeviceLog;
        client.BodyConfigReceived += OnConfigReceived;
    }

    public void Detach(SynapseClient client)
    {
        client.BodyLogReceived -= OnDeviceLog;
        client.BodyConfigReceived -= OnConfigReceived;
    }

    /// <summary>서버와 끊겨도 여기서는 비우지 않는다. 연결이 없어진 것은 UpdateView의 SetLinked가 맞춘다</summary>
    public void Clear() { }

    /// <summary>바디: 연결이 생기면 값을 받고, 없어지면 받은 값을 버린다. 열려 있는 ⚙️ 창은 칸을 막는다(명세 05 §6.1, §1.7).
    /// 바디 줄 점은 페이스 줄과 함께 TrayContext가 칠한다</summary>
    public string? UpdateView()
    {
        var linked = _isLinked();
        SetLinked(linked);
        SettingsDialog?.SetDeviceLinked(linked);
        return null;
    }

    /// <summary>바디 로그(from 31)를 로그 탭 "바디"에 넣는다. 풍선은 없다(명세 05 §6.7). 결과 로그는 다시 재기 안내 글자에도 쓴다(§6.5)</summary>
    void OnDeviceLog(DeviceLog log)
    {
        _mainForm.AddLog(Module.Body, log.Text, log.Level, log.Time.LocalDateTime);
        OnLog(log.Message);
    }

    void OnConfigReceived(BodyConfig config)
    {
        OnConfig(config);
        if (SettingsDialog == null) return;
        // 답에 키가 없거나 범위 밖이면 그 칸은 비활성이 된다(명세 05 §6.2). 고치던 칸은 덮지 않는다(§1.7a)
        SettingsDialog.SetDeviceValue(MessageParser.SeatRadiusMKey, config.SeatRadiusM);
        SettingsDialog.SetDeviceValue(MessageParser.DisconnectPauseMinKey, config.DisconnectPauseMin);
        SettingsDialog.SetDeviceValue(MessageParser.ReconnectSecKey, config.ReconnectSec);
        SettingsDialog.SetDeviceValue(MessageParser.RegisterTimeoutSecKey, config.RegisterTimeoutSec);
    }

    /// <summary>▶️/⏹️ 모양: ⏹️(true)는 tracking_enabled가 true일 때뿐(§6.2)</summary>
    public bool ToggleOn => _linked && _config?.TrackingEnabled == true;

    /// <summary>연결돼 있고 값을 받았고 답을 기다리는 중이 아닐 때만 누를 수 있다(§6.2·§6.3)</summary>
    public bool ToggleEnabled => _linked && _config?.TrackingEnabled != null && !_togglePending;

    /// <summary>연결됨 + tracking_enabled true + root_calibrate false일 때만(§6.4). 재는 중에는 막는다</summary>
    public bool CalibrateEnabled => _linked && _config is { TrackingEnabled: true, RootCalibrate: false } && _cal != Calibration.Measuring;

    /// <summary>"기준 자세 다시 재기" 오른쪽 안내 글자(§6.5)</summary>
    public string CalibrateText
    {
        get
        {
            if (_cal == Calibration.Disconnected) return "연결 끊김";
            if (!_linked) return "";
            if (_cal == Calibration.Measuring) return "재는 중: 3초 동안 바르게 앉으세요";
            if (_config?.TrackingEnabled == false) return "기능이 꺼져 있어 잴 수 없음";
            return _cal switch
            {
                Calibration.Saved => "저장됨",
                Calibration.Failed => "재지 못함, 이전 값 유지",
                Calibration.Ended => "끝남",
                Calibration.NoReply => "답이 없음",
                _ => "",
            };
        }
    }

    /// <summary>바디 연결 여부(시냅스 등록 + 기기 연결 표에 31이 있음). 없어지면 받은 값을 버린다(§6.1)</summary>
    public void SetLinked(bool linked)
    {
        if (linked == _linked) return;
        _linked = linked;
        if (linked)
        {
            _cal = Calibration.None;   // "연결 끊김"은 다시 연결되면 지운다
            Changed?.Invoke();
            ConfigRequested?.Invoke();
            return;
        }
        _config = null;
        _togglePending = false;
        _toggleSeq++;
        _toggleTimer.Stop();
        _calibrateSeq++;
        _calibrateTimer.Stop();
        _cal = _cal == Calibration.Measuring ? Calibration.Disconnected : Calibration.None;   // 재는 중이던 것만 끊김을 알린다(§6.6)
        Changed?.Invoke();
    }

    /// <summary>바디 config.get 답(config.set 뒤의 답 포함). 늦게 온 답도 같게 처리한다</summary>
    public void OnConfig(BodyConfig config)
    {
        if (!_linked) return;   // 연결이 없어진 뒤 늦게 온 답은 버린다(§6.1)
        _config = config;
        if (_togglePending)
        {
            _togglePending = false;
            _toggleSeq++;
            _toggleTimer.Stop();
        }
        if (config.RootCalibrate == true)
        {
            // 누르지 않았어도(트래커가 시작하며 재는 중 등) 재는 중으로 본다. 끝나지 않는 경우에 대비해 같은 15초를 건다
            _cal = Calibration.Measuring;
            if (!_calibrateTimer.Enabled) _calibrateTimer.Start();
        }
        else if (config.RootCalibrate == false)
        {
            _calibrateTimer.Stop();
            if (_cal == Calibration.Measuring) _cal = Calibration.Ended;   // 누른 뒤의 첫 답이 false여도 끝난 것(§6.5)
        }
        Changed?.Invoke();
    }

    /// <summary>바디 로그. 재는 중이거나 끝남이면 결과 로그로 안내 글자를 바꾼다(§6.5). 로그 탭에는 호출한 쪽이 넣는다</summary>
    public void OnLog(string message)
    {
        if (_cal is not (Calibration.Measuring or Calibration.Ended)) return;
        Calibration result;
        if (message.StartsWith("[루트] 기준 자세 저장", StringComparison.Ordinal)) result = Calibration.Saved;
        else if (message.StartsWith("[루트] 기준 자세를 재지 못함", StringComparison.Ordinal)) result = Calibration.Failed;
        else return;
        _cal = result;   // root_calibrate false 답이 아직 안 왔으면 타이머는 그대로 둔다(답이 끝내 안 와도 버튼이 풀리게)
        Changed?.Invoke();
    }

    /// <summary>⚙️ 창을 열 때: 지난 결과 글자는 지우고 안내 글자는 비운 채 시작한다(§6.5). 재는 중이면 그대로</summary>
    public void ResetResult()
    {
        if (_cal is Calibration.Ended or Calibration.Saved or Calibration.Failed or Calibration.NoReply)
        {
            _cal = Calibration.None;
            Changed?.Invoke();
        }
    }

    /// <summary>▶️/⏹️ 누르기: 반대 값을 보내고 답이 올 때까지 막는다. 모양은 답으로 온 값으로 바꾼다(§6.3)</summary>
    public async Task ToggleAsync()
    {
        if (!ToggleEnabled || _config?.TrackingEnabled is not bool on) return;
        _togglePending = true;
        int seq = ++_toggleSeq;
        _toggleTimer.Start();
        Changed?.Invoke();
        var ok = await _send(new JsonObject { [MessageParser.TrackingEnabledKey] = !on }.ToJsonString());
        if (!ok && seq == _toggleSeq && _togglePending) AbortToggle("바디 기능 켜기·끄기 요청을 보내지 못함");
    }

    /// <summary>기준 자세 다시 재기 누르기. [확인]과 상관없이 바로 보낸다(§6.4)</summary>
    public async Task CalibrateAsync()
    {
        if (!CalibrateEnabled) return;
        _cal = Calibration.Measuring;
        int seq = ++_calibrateSeq;
        _calibrateTimer.Stop();
        _calibrateTimer.Start();
        Changed?.Invoke();
        var ok = await _send(new JsonObject { [MessageParser.RootCalibrateKey] = true }.ToJsonString());
        if (!ok && seq == _calibrateSeq && _cal == Calibration.Measuring)
        {
            _calibrateTimer.Stop();
            _cal = Calibration.None;
            _log("바디 기준 자세 다시 재기 요청을 보내지 못함", LogLevel.Warn);
            Changed?.Invoke();
        }
    }

    void OnToggleTimeout()
    {
        _toggleTimer.Stop();
        if (_togglePending) AbortToggle("바디 기능 켜기·끄기 답이 없음");
    }

    /// <summary>답이 없거나 보내지 못했을 때: 이전 모양으로 다시 활성으로 하고 로그에 남긴다(§6.3)</summary>
    void AbortToggle(string log)
    {
        _togglePending = false;
        _toggleSeq++;
        _toggleTimer.Stop();
        _log(log, LogLevel.Warn);
        Changed?.Invoke();
    }

    void OnCalibrateTimeout()
    {
        _calibrateTimer.Stop();
        if (_config is { RootCalibrate: true }) _config = _config with { RootCalibrate = false };   // 마지막으로 받은 값은 false로 본다(§6.6)
        if (_cal == Calibration.Measuring) _cal = Calibration.NoReply;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _toggleTimer.Dispose();
        _calibrateTimer.Dispose();
    }
}
