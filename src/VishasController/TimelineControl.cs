using System.Diagnostics;
using System.Text.Json;
using VishasController.Net;

namespace VishasController;

/// <summary>
/// 방송 타임라인(명세 17): OBS의 방송·녹화 상태를 받아 경과를 세고, 방송 중에 일어난 일과 마커를 CSV에 적는다.
/// 시각은 Stopwatch 값(GetTimestamp)으로 다룬다(§3.4).
/// 모든 멤버는 UI 스레드에서 쓴다(다른 스레드에서 온 것은 그 스레드에서 시각을 잡아 넘긴다, §2.4).
/// </summary>
public sealed class TimelineControl
{
    static readonly TimeSpan SameBroadcast = TimeSpan.FromSeconds(60);

    sealed record Output(bool Active, bool Paused, long Start);   // Start = 지금 − outputDuration

    readonly ObsConnection _obs;
    readonly Action<string, LogLevel> _log;

    TimelineFile? _file;      // 방송 중일 때만 있다
    long _start;              // 방송 시작
    long? _recordStart;       // 녹화 중일 때만 있다
    long? _pauseAt;           // 일시정지 중일 때만 있다
    long _paused;             // 지난 일시정지의 합
    int _markers;
    bool _failureLogged;      // 쓰지 못함은 방송마다 한 번만 알린다(§1.7)
    string? _sceneUuid;       // 마지막으로 본 방송 장면. OBS가 끊겨도 두어, 다시 연결할 때 같은 장면을 또 적지 않는다
    int _streamSeq;           // 상태 읽기의 답이 늦게 와 더 새 이벤트를 덮지 않게 하는 번호(§3.5)
    int _recordSeq;

    /// <summary>방송 여부, 마지막 마커가 바뀌었을 때</summary>
    public event Action? Changed;

    public bool Broadcasting => _file != null;

    /// <summary>마지막 마커 표시("마커 3 · 1:15:33", §4.2). 방송이 끝나면 ""</summary>
    public string LastMarkerText { get; private set; } = "";

    public TimelineControl(ObsConnection obs, Action<string, LogLevel> log)
    {
        _obs = obs;
        _log = log;
    }

    /// <summary>OBS 연결 상태가 바뀌었을 때. 끊겨도 파일을 닫지 않고 계속 센다(§3.7)</summary>
    public void OnLink(ObsLink link)
    {
        if (link == ObsLink.Connected) { _ = SyncAsync(); return; }
        _streamSeq++;
        _recordSeq++;
    }

    /// <summary>StreamStateChanged·RecordStateChanged(§3.3)</summary>
    public void OnEvent(string type, JsonElement data, long at)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("outputState", out var v) || v.ValueKind != JsonValueKind.String) return;
        var state = v.GetString();
        if (type == "StreamStateChanged") OnStream(state, at);
        else if (type == "RecordStateChanged") OnRecord(state, at);
    }

    /// <summary>자동 줄(§2.2). 방송 중이 아니면 버린다</summary>
    public void Add(string kind, string name) => Add(kind, name, Stopwatch.GetTimestamp());

    /// <summary>다른 스레드에서 일어난 일: 그때 잡은 시각으로 적는다(§2.4)</summary>
    public void Add(string kind, string name, long at)
    {
        if (_file == null) return;
        Report(_file.Append(Elapsed(at - _start), RecordElapsed(at), kind, name));
    }

    /// <summary>OBS 방송 장면. 본 적 있는 장면에서 바뀌었을 때만 적는다</summary>
    public void Scene(string uuid, string name)
    {
        if (_sceneUuid != null && _sceneUuid != uuid) Add("장면", name);
        _sceneUuid = uuid;
    }

    /// <summary>마커 버튼(§2.3·§4.1)</summary>
    public void Mark()
    {
        if (_file == null) return;
        var at = Stopwatch.GetTimestamp();
        var name = $"마커 {++_markers}";
        Add("마커", name, at);
        LastMarkerText = $"{name} · {Elapsed(at - _start)}";
        Changed?.Invoke();
    }

    /// <summary>쓰지 못한 줄이 있으면 다시 쓴다(앱을 끌 때). 방송은 이어지므로 종료 줄은 적지 않는다</summary>
    public void Flush() => Report(_file?.Flush());

    /// <summary>탐색기로 타임라인 폴더를 연다. 없으면 만든 뒤 연다(§4.3)</summary>
    public void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(TimelineFile.Dir);
            using var process = Process.Start(new ProcessStartInfo(TimelineFile.Dir) { UseShellExecute = true });
        }
        catch (Exception e) { _log($"타임라인 폴더를 열지 못함 ({e.GetType().Name})", LogLevel.Warn); }   // 경로가 섞일 수 있어 예외 종류만
    }

    void OnStream(string? state, long at)
    {
        switch (state)
        {
            case "OBS_WEBSOCKET_OUTPUT_STARTED":
                _streamSeq++;
                if (_file != null)
                {
                    if (Stopwatch.GetElapsedTime(_start, at) < SameBroadcast) return;   // 연결할 때 읽은 것과 같은 방송
                    Close("종료(늦게 확인)", at);
                }
                _start = at;
                _markers = 0;
                Open(TimelineFile.Create(DateTime.Now));
                Add("방송", "시작", at);
                FileLog.Record(Module.Obs, "방송 시작");
                break;
            case "OBS_WEBSOCKET_OUTPUT_STOPPED":
                _streamSeq++;
                Close("종료", at);   // 시작하지 못한 방송의 STOPPED는 파일이 없어 지나간다
                break;
            case "OBS_WEBSOCKET_OUTPUT_RECONNECTING":
                Add("방송", "다시 연결 중", at);
                break;
            case "OBS_WEBSOCKET_OUTPUT_RECONNECTED":
                Add("방송", "다시 연결됨", at);
                break;
        }
    }

    void OnRecord(string? state, long at)
    {
        switch (state)
        {
            case "OBS_WEBSOCKET_OUTPUT_STARTED":
                _recordSeq++;
                _recordStart = at;
                _pauseAt = null;
                _paused = 0;
                Add("녹화", "시작", at);
                FileLog.Record(Module.Obs, "녹화 시작");
                break;
            case "OBS_WEBSOCKET_OUTPUT_STOPPED":
                _recordSeq++;
                if (_recordStart == null) return;
                Add("녹화", "종료", at);   // 지우기 전에 적어 마지막 녹화 경과가 남게 한다
                FileLog.Record(Module.Obs, "녹화 종료");
                _recordStart = null;
                break;
            case "OBS_WEBSOCKET_OUTPUT_PAUSED":
                _recordSeq++;
                if (_recordStart == null || _pauseAt != null) return;
                _pauseAt = at;
                Add("녹화", "일시정지", at);
                break;
            case "OBS_WEBSOCKET_OUTPUT_RESUMED":
                _recordSeq++;
                if (_pauseAt is not { } pausedAt) return;
                _paused += at - pausedAt;
                _pauseAt = null;
                Add("녹화", "다시 시작", at);
                break;
        }
    }

    // 연결할 때 한 번 묻는다(§3.5). 읽지 못한 쪽은 지금 상태를 둔다
    async Task SyncAsync()
    {
        var streamSeq = ++_streamSeq;
        var recordSeq = ++_recordSeq;
        var streamTask = ReadAsync("GetStreamStatus");
        var recordTask = ReadAsync("GetRecordStatus");
        var stream = await streamTask;
        var record = await recordTask;
        if (streamSeq != _streamSeq) stream = null;

        // 끊긴 동안 방송이 꺼졌거나 다른 방송이 됐으면 먼저 닫는다(§3.7)
        if (stream != null && _file != null && (!stream.Active || Stopwatch.GetElapsedTime(_start, stream.Start).Duration() > SameBroadcast))
            Close("종료(늦게 확인)", Stopwatch.GetTimestamp());

        // 녹화를 먼저 맞춰 "도중부터 기록" 줄에도 녹화 경과가 들어가게 한다
        if (record != null && recordSeq == _recordSeq)
        {
            _recordStart = record.Active ? record.Start : null;
            _pauseAt = record.Active && record.Paused ? Stopwatch.GetTimestamp() : null;
            _paused = 0;
        }

        if (stream is not { Active: true }) return;
        var known = _file != null;
        _start = stream.Start;
        if (known) return;

        // 방송 중에 연결됨(§3.6)
        var elapsed = Stopwatch.GetElapsedTime(_start);
        var startedAt = DateTime.Now - elapsed;
        if (TimelineFile.FindNear(startedAt) is { } found)
        {
            _markers = found.LastMarker();
            Open(found);
        }
        else
        {
            _markers = 0;
            Open(TimelineFile.Create(startedAt));
            Add("방송", "도중부터 기록");
        }
    }

    async Task<Output?> ReadAsync(string request)
    {
        try
        {
            var d = await _obs.RequestAsync(request, null, CancellationToken.None);
            var now = Stopwatch.GetTimestamp();
            if (!d.GetProperty("outputActive").GetBoolean()) return new Output(false, false, now);
            var paused = d.TryGetProperty("outputPaused", out var p) && p.ValueKind == JsonValueKind.True;
            var milliseconds = Math.Max(0, d.GetProperty("outputDuration").GetDouble());
            return new Output(true, paused, now - (long)(milliseconds / 1000 * Stopwatch.Frequency));
        }
        catch (Exception) { return null; }   // 연결 끊김·요청 거절·형식이 다른 답
    }

    void Open(TimelineFile file)
    {
        _file = file;
        _failureLogged = false;
        LastMarkerText = "";
        Changed?.Invoke();
    }

    // 종료 줄을 적고 닫는다. 그 전에 쓰지 못한 줄도 함께 다시 쓴다(§1.6·§1.7)
    void Close(string name, long at)
    {
        if (_file == null) return;
        Add("방송", name, at);
        FileLog.Record(Module.Obs, $"방송 {name}");
        _file = null;
        LastMarkerText = "";
        Changed?.Invoke();
    }

    void Report(string? failure)
    {
        if (failure == null || _failureLogged) return;
        _failureLogged = true;
        _log($"타임라인을 쓰지 못함 ({failure})", LogLevel.Warn);
    }

    string RecordElapsed(long at) => _recordStart is { } start ? Elapsed((_pauseAt ?? at) - start - _paused) : "";

    // h:mm:ss(§1.4)
    static string Elapsed(long ticks)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, ticks) / (double)Stopwatch.Frequency);
        return $"{(int)t.TotalHours}:{t:mm\\:ss}";
    }
}
