using System.Diagnostics;
using OpenCvSharp;
using VishasController.Net;

namespace VishasController.Detect;

/// <summary>
/// 감지 실행(명세 08 §5.1∼5.2, §5.5∼5.8, §6). 방송 장면이 게임 장면이고 감시 장면에 묶음이 있으면
/// 감시 장면을 100ms마다 캡처해 묶음별로 판정하고, 확정 값이 바뀔 때 그 항목의 감지 키를 Send로 누르고 이전 키를 뗀다(§5.5).
/// 캡처·판정은 백그라운드 작업에서 돌고, Update·Suspend·Resume은 UI 스레드에서 부른다.
/// Send·Log는 백그라운드 스레드에서 불린다(받는 쪽이 필요하면 UI로 넘긴다).
/// </summary>
public sealed class DetectRunner
{
    static readonly TimeSpan Period = TimeSpan.FromMilliseconds(100);   // §4.8
    static readonly TimeSpan StalledPeriod = TimeSpan.FromSeconds(1);
    const int StallFailures = 5;   // 캡처 실패가 이만큼 이어지면 감지가 멈춘 것으로 본다(§5.6, §5.8)
    const string TextNoWatch = "감시 장면 없음";   // 감지 상태 열 글자(§3.1a)
    const string TextNoGroups = "감지할 묶음 없음";
    const string TextPaused = "쉼(설정 창 열림)";
    const string TextStalled = "멈춤(캡처 실패)";

    readonly ObsConnection _obs;
    readonly Func<int, bool, Task<bool>> _send;   // (키 코드, 누름이면 true) → 보냈는가
    readonly Action<string> _log;

    /// <summary>설정 창을 열 때 누르고 있던 키(감시 장면, 묶음 이름 → 키 코드). 창을 닫을 때 이어지지 않는 묶음의 키를 뗀다(§7.7)</summary>
    sealed record Remembered(string Watch, IReadOnlyDictionary<string, int> Pressed);

    Session? _session;
    Remembered? _remembered;
    bool _suspended;
    string? _programUuid;
    IReadOnlyDictionary<string, ObsSceneSetting> _scenes = new Dictionary<string, ObsSceneSetting>();

    /// <summary>감지 상태 글자가 바뀔 때(명세 08 §3.1a). 백그라운드 스레드에서 불릴 수 있다. 멈춘 세션은 알리지 않는다</summary>
    public event Action<string>? StatusChanged;

    string _lastStatus = "";

    // 같은 글자는 다시 알리지 않는다(다시 그리기를 줄임)
    void Publish(string text)
    {
        lock (this)
        {
            if (text == _lastStatus) return;
            _lastStatus = text;
        }
        StatusChanged?.Invoke(text);
    }

    /// <summary>묶음의 확정 값이 바뀌었을 때("그룹 = 항목"). 감지 스레드에서 불린다(명세 17 §2.4)</summary>
    public event Action<string>? Confirmed;

    public DetectRunner(ObsConnection obs,Func<int, bool, Task<bool>> send, Action<string> log)
    {
        _obs = obs;
        _send = send;
        _log = log;
    }

    /// <summary>방송 장면이나 장면 설정이 바뀌었을 때(UI 스레드). 감시 장면이 같으면 이어 간다(§5.1)</summary>
    public void Update(string? programUuid, IReadOnlyDictionary<string, ObsSceneSetting> scenes)
    {
        _programUuid = programUuid;
        _scenes = scenes;
        Evaluate();
    }

    /// <summary>설정 창이 열려 있는 동안 감지를 멈춘다(동시 캡처 부담·편집 중 전송 방지). 대기 상태는 보내지 않는다</summary>
    public void Suspend()
    {
        _suspended = true;
        // 이미 쉬는 중이면(세션 없음) 처음 기억한 것을 그대로 둔다
        if (_session != null) _remembered = _session.Snapshot();
        StopSession(idle: false);
        Publish(TextPaused);
    }

    /// <summary>설정 창이 닫힌 뒤 저장된 설정을 다시 읽어 이어 간다</summary>
    public void Resume()
    {
        _suspended = false;
        var prev = _remembered;
        _remembered = null;
        Evaluate(prev);
    }

    /// <summary>지금 눌린 감지 키를 다시 누른다(뗌 → 누름, §6.3b). Synapse 재연결·Vishamos 접속·캐릭터를 보낸 뒤에 부른다</summary>
    public void ResendCurrent() => _session?.Resend();

    /// <summary>앱 종료: 감지를 멈추고 누르던 키를 뗀 뒤 끝나기를 기다린다(최대 2초)</summary>
    public async Task StopAsync()
    {
        var s = _session;
        _session = null;
        if (s == null)
        {
            // 설정 창이 열린 채 종료: 기억한 키를 뗀다(§5.6)
            var prev = _remembered;
            _remembered = null;
            if (prev != null) await Task.WhenAny(SendUpsAsync(prev.Pressed.Values), Task.Delay(2000));
            return;
        }
        s.Cancel(idle: true);
        await Task.WhenAny(s.Loop, Task.Delay(2000));
    }

    async Task SendKeyAsync(int code, bool down)
    {
        try
        {
            if (await _send(code, down)) FileLog.Record(Module.Obs, $"감지 키 {(down ? "누름" : "뗌")}: {KeyNames.Of(code)}");
        }
        catch (Exception) { /* 보내기 실패는 무시. 다시 연결되면 다시 누르기가 맞춘다(§6.3b) */ }
    }

    async Task SendUpsAsync(IEnumerable<int> codes)
    {
        foreach (var c in codes) await SendKeyAsync(c, false);
    }

    void Evaluate(Remembered? prev = null)
    {
        if (_suspended) return;
        string? watch = null;
        if (_programUuid != null && _scenes.TryGetValue(_programUuid, out var set)
            && set.Kind == ObsSceneKind.Game && !string.IsNullOrEmpty(set.Watch))
            watch = set.Watch;

        if (watch == _session?.WatchUuid)   // 같은 감시 장면을 쓰는 게임 장면끼리는 이어 간다
        {
            if (watch == null)
            {
                Publish(TextNoWatch);
                if (prev != null) _ = SendUpsAsync(prev.Pressed.Values);   // 재개했는데 감지할 것이 없음
            }
            return;
        }
        StopSession(idle: true);
        if (watch != null) _session = new Session(this, watch, prev);
        else
        {
            Publish(TextNoWatch);
            if (prev != null) _ = SendUpsAsync(prev.Pressed.Values);
        }
    }

    void StopSession(bool idle)
    {
        var s = _session;
        _session = null;
        s?.Cancel(idle);
    }

    /// <summary>감시 장면 하나의 감지 한 번(시작부터 멈춤까지). 멈춘 세션은 다시 쓰지 않는다</summary>
    sealed class Session
    {
        sealed class Active
        {
            public required DetectGroup Group;
            public required Mat[] Templates;
            public required GroupJudge Judge;
            public bool Dropped;   // 영역이 캔버스 밖 등으로 뺀 묶음(§5.8)
            public int? Pressed;   // 지금 누르고 있는 감지 키(보내기 줄 세우기 안에서만 바꾸고, 읽을 때는 _gate)
        }

        readonly DetectRunner _owner;
        readonly CancellationTokenSource _cts = new();
        readonly object _gate = new();
        readonly List<Active> _active = new();
        // 보내기를 한 줄로 세운다. 다시 보내기(Resend)와 루프의 새 값이 겹쳐 예전 값이 늦게 도착하지 않게 한다.
        // 대기 핸들을 쓰지 않아 Dispose하지 않는다(정리할 관리되지 않는 자원 없음).
        readonly SemaphoreSlim _sendLock = new(1, 1);
        volatile bool _idleOnExit;
        volatile bool _stopped;

        public string WatchUuid { get; }
        public Task Loop { get; }

        readonly Remembered? _otherWatch;   // 다른 감시 장면에서 넘어온 키: 시작하며 뗀다
        readonly Dictionary<string, int> _carried = new();   // 같은 감시 장면에서 이어받은 묶음의 눌린 키. 불러온 뒤 없어진 묶음의 키는 뗀다

        public Session(DetectRunner owner, string watchUuid, Remembered? prev = null)
        {
            _owner = owner;
            WatchUuid = watchUuid;
            if (prev != null)
            {
                if (prev.Watch == watchUuid) foreach (var kv in prev.Pressed) _carried[kv.Key] = kv.Value;
                else _otherWatch = prev;
            }
            var ct = _cts.Token;
            Loop = Task.Run(() => RunAsync(ct));
        }

        public void Cancel(bool idle)
        {
            _idleOnExit = idle;
            _stopped = true;
            try { _cts.Cancel(); }
            catch (ObjectDisposedException) { /* 루프가 이미 끝남(설정 읽기 실패 등) */ }
        }

        /// <summary>설정 창을 열 때 기억할 키: 지금 누르고 있는 묶음별 키와 아직 이어받기만 한 키</summary>
        public Remembered Snapshot()
        {
            lock (_gate)
            {
                var pressed = new Dictionary<string, int>(_carried);
                foreach (var a in _active)
                    if (a.Pressed is { } k) pressed[a.Group.Name] = k;
                return new Remembered(WatchUuid, pressed);
            }
        }

        /// <summary>지금 눌린 키를 다시 누른다(§6.3b). 누른 키가 없는 묶음은 보내지 않는다</summary>
        public void Resend() => _ = Task.Run(ResendAsync);

        async Task ResendAsync()
        {
            await _sendLock.WaitAsync();
            try
            {
                if (_stopped) return;   // 멈춘 뒤에는 보내지 않는다(뗀 키를 다시 누르지 않게)
                // 키는 차례가 온 뒤에 읽는다. 그사이 루프가 새 값을 확정했으면 새 키를 보낸다.
                List<int> keys;
                lock (_gate) keys = _active.Where(a => a.Pressed != null).Select(a => a.Pressed!.Value).ToList();
                foreach (var k in keys)
                {
                    await _owner.SendKeyAsync(k, false);   // Vishamos가 이미 눌린 것으로 알아도 새로 누른 것이 되게 뗌부터
                    await _owner.SendKeyAsync(k, true);
                }
            }
            finally { _sendLock.Release(); }
        }

        /// <summary>항목의 감지 키. 확정이 "없음"이면 묶음의 "없음" 키. 비어 있으면 null</summary>
        static int? KeyOf(Active a) => a.Judge.Confirmed is { } c ? a.Group.Items[c].Key : a.Group.NoneKey;

        /// <summary>묶음마다 눌린 키를 새 키로 바꾼다: 이전 키를 떼고 새 키를 누른다(§5.5). 보내기는 한 줄로 세운다</summary>
        async Task ApplyAsync(List<(Active A, int? Key)> list)
        {
            await _sendLock.WaitAsync();
            try
            {
                foreach (var (a, key) in list)
                {
                    int? old;
                    lock (_gate)
                    {
                        old = a.Pressed;
                        a.Pressed = key;
                    }
                    if (old == key) continue;
                    if (old is { } o) await _owner.SendKeyAsync(o, false);
                    if (key is { } k) await _owner.SendKeyAsync(k, true);
                }
            }
            finally { _sendLock.Release(); }
        }

        async Task SendUpsAsync(IEnumerable<int> codes)
        {
            await _sendLock.WaitAsync();
            try { await _owner.SendUpsAsync(codes); }
            finally { _sendLock.Release(); }
        }

        async Task RunAsync(CancellationToken ct)
        {
            try
            {
                if (_otherWatch != null) await SendUpsAsync(_otherWatch.Pressed.Values);
                var loaded = Load();
                List<int> gone;
                lock (_gate)
                {
                    // 이어받은 키는 같은 이름의 묶음에 넘기고, 새 설정에 없는(또는 감지할 묶음이 없는) 묶음의 키는 뗀다
                    foreach (var a in _active)
                        if (_carried.TryGetValue(a.Group.Name, out var k)) a.Pressed = k;
                    gone = _carried.Where(kv => !_active.Any(x => x.Group.Name == kv.Key)).Select(kv => kv.Value).ToList();
                    _carried.Clear();
                }
                if (gone.Count > 0) await SendUpsAsync(gone);
                if (!loaded) { Publish(TextNoGroups); return; }
                Publish(RunningText());
                var failures = 0;
                var stalled = false;
                while (!ct.IsCancellationRequested)
                {
                    var sw = Stopwatch.StartNew();
                    Mat? frame = null;
                    try
                    {
                        var bytes = await DetectEngine.CaptureAsync(_owner._obs, WatchUuid, ct);
                        frame = await Task.Run(() => DetectEngine.Decode(bytes), ct);
                        if (frame == null) throw new InvalidDataException("프레임을 읽지 못함");
                        failures = 0;
                        if (stalled) { stalled = false; _owner._log("화면 감지 다시 시작"); Publish(RunningText()); }
                        var changes = Judge(frame);
                        foreach (var (a, _) in changes)
                        {
                            var confirmed = $"{a.Group.Name} = {(a.Judge.Confirmed is { } c ? a.Group.Items[c].Name : "없음")}";
                            FileLog.Record(Module.Obs, $"화면 감지 확정: {confirmed}");
                            _owner.Confirmed?.Invoke(confirmed);
                        }
                        if (changes.Count > 0 || _droppedNow) Publish(RunningText());   // 보내기보다 먼저 표시를 알린다(UI로 넘기기만 함)
                        if (changes.Count > 0) await ApplyAsync(changes);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception e)
                    {
                        // 한 번 실패는 건너뛴다. 이어지면 멈춘 것으로 보고 대기 상태를 보낸다(§5.6, §5.8)
                        if (++failures == StallFailures)
                        {
                            stalled = true;
                            _owner._log($"화면 감지 멈춤: 감시 장면 캡처 실패({e.GetType().Name})");
                            Publish(TextStalled);
                            await SendIdleAsync();
                            ResetJudges();
                        }
                    }
                    finally { frame?.Dispose(); }

                    var rest = (stalled ? StalledPeriod : Period) - sw.Elapsed;
                    if (rest > TimeSpan.Zero)
                    {
                        try { await Task.Delay(rest, ct); }
                        catch (OperationCanceledException) { break; }
                    }
                }
                if (_idleOnExit && !stalled) await SendIdleAsync();
            }
            finally
            {
                lock (_gate)
                    foreach (var a in _active) foreach (var m in a.Templates) m.Dispose();
                _cts.Dispose();   // Cancel이 늦게 불려도 ObjectDisposedException을 받아 넘긴다
            }
        }

        /// <summary>설정과 기준 이미지를 읽어 감지할 묶음을 정한다. 감지할 묶음이 없으면 false</summary>
        bool Load()
        {
            var cfg = DetectStore.Load(WatchUuid);
            if (cfg == null) { _owner._log("화면 감지 안 함: 감지 설정을 읽지 못함"); return false; }
            var skipped = new List<string>();
            foreach (var g in cfg.Groups)
            {
                var imgs = g.Items.Count == 0 ? null : DetectStore.ReadGroupImages(WatchUuid, g);
                if (imgs == null) { skipped.Add(g.Name); continue; }   // 기준 이미지 없음(§5.8)
                lock (_gate) _active.Add(new Active { Group = g, Templates = imgs, Judge = new GroupJudge(g) });
            }
            if (skipped.Count > 0) _owner._log($"화면 감지에서 뺀 묶음(기준 이미지 없음): {string.Join(", ", skipped)}");
            if (_active.Count == 0) return false;
            _owner._log("화면 감지 시작");
            return true;
        }

        /// <summary>프레임으로 묶음마다 판정하고, 확정이 바뀐 묶음과 새로 눌러야 할 키를 돌려준다</summary>
        List<(Active, int?)> Judge(Mat frame)
        {
            var changes = new List<(Active, int?)>();
            List<string>? dropped = null;
            _droppedNow = false;
            lock (_gate)
            {
                foreach (var a in _active)
                {
                    if (a.Dropped) continue;
                    var scores = DetectEngine.Score(frame, a.Group, a.Templates);
                    if (scores == null) { a.Dropped = true; (dropped ??= new()).Add(a.Group.Name); continue; }   // 영역이 캔버스 밖 등
                    if (a.Judge.Feed(scores)) changes.Add((a, KeyOf(a)));
                }
            }
            if (dropped != null)
            {
                _droppedNow = true;
                _owner._log($"화면 감지에서 뺀 묶음(영역 문제): {string.Join(", ", dropped)}");
            }
            return changes;
        }

        bool _droppedNow;   // 방금 Judge에서 묶음을 뺐다(루프 스레드에서만 씀)

        /// <summary>감지 상태 글자를 알린다. 멈춘 세션은 알리지 않아 새 세션 상태를 덮지 않는다</summary>
        void Publish(string text)
        {
            if (!_stopped) _owner.Publish(text);
        }

        /// <summary>"감지 중 · 묶음: 값, …". 값은 확정 항목의 이름, 확정이 없음이면 "없음", 확정 전이면 "-"(§3.1a). 뺀 묶음은 숨긴다</summary>
        string RunningText()
        {
            lock (_gate)
            {
                var parts = _active.Where(a => !a.Dropped)
                    .Select(a => $"{a.Group.Name}: {(a.Judge.HasConfirmed ? (a.Judge.Confirmed is { } c ? a.Group.Items[c].Name : "없음") : "-")}").ToList();
                return parts.Count == 0 ? TextNoGroups : "감지 중 · " + string.Join(", ", parts);
            }
        }

        void ResetJudges()
        {
            lock (_gate) foreach (var a in _active) a.Judge.Reset();
        }

        /// <summary>누르고 있던 키를 모두 뗀다. "없음" 키는 누르지 않는다(§5.6, §5.7)</summary>
        async Task SendIdleAsync()
        {
            List<(Active, int?)> list;
            lock (_gate) list = _active.Where(a => a.Pressed != null).Select(a => (a, (int?)null)).ToList();
            await ApplyAsync(list);
        }
    }
}
