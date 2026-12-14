using VishasController.Net;
using VishasController.UI;

namespace VishasController;

/// <summary>방송 종류 버튼(명세 14 §2.4). None = 고르지 않음(카테고리를 바꾸지 않음)</summary>
public enum BroadcastKind { None, Talk, Art, Game }

/// <summary>
/// 방송 정보 모듈(명세 14 §2): 치지직 방송 상태·시청자 수·제목·카테고리 받기, 카테고리 검색, 적용, 정해 둔 카테고리.
/// 상태는 이 클래스 한 곳에 두고 Changed로 알린다(방송 탭, 나중에 위젯이 같이 구독). 컨트롤러는 폴링하지 않는다.
/// 모든 멤버는 UI 스레드에서 쓴다.
/// </summary>
public sealed class BroadcastControl : IModuleControl
{
    static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);   // 이 안에 답이 없으면 "답 없음"(명세 14 §2.8)

    readonly BroadcastSettings _settings;
    readonly Func<bool> _registered;   // 시냅스에 등록돼 있는지
    readonly Action _save;
    readonly Action<string, LogLevel> _log;
    SynapseClient? _client;
    bool _lastRegistered;
    int _seq;                  // requestId에 붙이는 번호
    string? _searchId;         // 답을 기다리는 검색·적용의 requestId. 짝이 없는 답은 버린다(§2.8)
    string? _applyId;
    CancellationTokenSource? _searchCts;
    CancellationTokenSource? _applyCts;

    public BroadcastControl(BroadcastSettings settings, Func<bool> registered, Action save, Action<string, LogLevel> log)
    {
        _settings = settings;
        _registered = registered;
        _save = save;
        _log = log;
    }

    /// <summary>받은 방송 상태, 검색·적용 결과, 정해 둔 카테고리가 바뀌었을 때</summary>
    public event Action? Changed;

    /// <summary>받은 방송 상태(치지직·유튜브). 아직 받지 못했거나 서버와 끊겼으면 null(= 모름). Youtube가 null이면 연동 안 됨(§2.1)</summary>
    public BroadcastStatus? Status { get; private set; }

    /// <summary>치지직 값만(위젯이 Mod-55에서 Status로 옮기기 전까지)</summary>
    public ChzzkBroadcast? Chzzk => Status?.Chzzk;

    /// <summary>시냅스에 등록돼 있는지(§2.9). 아니면 검색·적용을 하지 못한다</summary>
    public bool Registered => _registered();

    /// <summary>마지막 검색의 결과 목록(최대 20개)</summary>
    public IReadOnlyList<BroadcastCategory> SearchItems { get; private set; } = [];

    /// <summary>검색 목록 자리에 보일 글자(검색 중·결과 없음·실패). 없으면 ""</summary>
    public string SearchText { get; private set; } = "";

    /// <summary>적용 아래 결과 줄에 보일 글자(§2.8). 없으면 ""</summary>
    public string ApplyText { get; private set; } = "";

    public bool SearchPending => _searchId != null;
    public bool ApplyPending => _applyId != null;

    public BroadcastCategory? TalkCategory => _settings.TalkCategory;
    public BroadcastCategory? ArtCategory => _settings.ArtCategory;
    public BroadcastCategory? GameFallbackCategory => _settings.GameFallbackCategory;

    /// <summary>방송 정보에는 ⚙ 창이 없어 쓰지 않는다</summary>
    public ModuleSettingsForm? SettingsDialog { get; set; }

    public void Attach(SynapseClient client)
    {
        _client = client;
        client.BroadcastStatusReceived += OnStatus;
        client.BroadcastSearchResultReceived += OnSearchResult;
        client.BroadcastApplyResultReceived += OnApplyResult;
    }

    public void Detach(SynapseClient client)
    {
        client.BroadcastStatusReceived -= OnStatus;
        client.BroadcastSearchResultReceived -= OnSearchResult;
        client.BroadcastApplyResultReceived -= OnApplyResult;
        if (_client == client) _client = null;
    }

    /// <summary>서버와 끊기면 받은 값과 기다리던 요청을 비운다(§2.9)</summary>
    public void Clear()
    {
        bool had = Status != null || SearchItems.Count > 0 || SearchText != "" || ApplyText != "" || _searchId != null || _applyId != null;
        if (_applyId != null) _log("방송 정보 요청이 끊겨 취소됨", LogLevel.Warn);
        EndSearch();
        EndApply();
        Status = null;
        SearchItems = [];
        SearchText = "";
        ApplyText = "";
        if (had) Changed?.Invoke();
    }

    /// <summary>등록 여부가 바뀌었으면 화면에 알린다(검색·적용 단추를 켜고 끈다). 트레이 툴팁에는 넣지 않는다</summary>
    public string? UpdateView()
    {
        var registered = _registered();
        if (registered != _lastRegistered)
        {
            _lastRegistered = registered;
            Changed?.Invoke();
        }
        return null;
    }

    // ── 정해 둔 카테고리 (§2.4b) ────────────────────────────

    /// <summary>검색 목록 항목을 대화·그림·종합 게임(Game)의 카테고리로 저장한다</summary>
    public void Assign(BroadcastKind kind, BroadcastCategory category)
    {
        string label;
        switch (kind)
        {
            case BroadcastKind.Talk: _settings.TalkCategory = category; label = "대화"; break;
            case BroadcastKind.Art: _settings.ArtCategory = category; label = "그림"; break;
            case BroadcastKind.Game: _settings.GameFallbackCategory = category; label = "종합 게임"; break;
            default: return;
        }
        _save();
        _log($"{label} 카테고리를 지정함: {category.Name}", LogLevel.Info);
        Changed?.Invoke();
    }

    // ── 검색 (§2.4a) ────────────────────────────────────────

    /// <summary>치지직 카테고리를 검색한다. 등록돼 있지 않거나 이미 기다리는 중이면 하지 않는다</summary>
    public async Task SearchAsync(string query)
    {
        query = query.Trim();
        if (query.Length == 0 || _searchId != null || ActiveClient() is not { } client) return;
        var id = "s" + ++_seq;
        _searchId = id;
        SearchItems = [];
        SearchText = "검색 중...";
        _searchCts = StartTimeout(() => OnTimeout(id, apply: false));
        Changed?.Invoke();
        if (!await client.SendBroadcastSearchAsync(id, query))
        {
            if (_searchId != id) return;
            EndSearch();
            SearchText = "검색 실패 (보내지 못함)";
            _log("카테고리 검색 요청을 보내지 못함", LogLevel.Warn);
            Changed?.Invoke();
        }
    }

    void OnSearchResult(string id, IReadOnlyList<BroadcastCategory> items, string error)
    {
        if (id != _searchId) return;   // 짝이 없는 답은 버린다
        EndSearch();
        SearchItems = items;
        SearchText = error.Length > 0 ? FailText("검색 실패", error) : items.Count == 0 ? "결과 없음" : "";
        if (error.Length > 0) _log($"카테고리 검색 실패 ({error})", LogLevel.Warn);
        Changed?.Invoke();
    }

    // ── 적용 (§2.6) ─────────────────────────────────────────

    /// <summary>
    /// 제목과 카테고리를 한 번에 적용한다. 카테고리는 종류가 정한다: 대화·그림은 정해 둔 것, 게임은 game(검색 목록에서 고른 것).
    /// 제목이 비면 title을 보내지 않고, 종류가 None이면 category를 보내지 않는다. 둘 다 없거나 고른 종류의 카테고리가 없으면 보내지 않는다.
    /// </summary>
    public async Task ApplyAsync(string title, BroadcastKind kind, BroadcastCategory? game)
    {
        if (_applyId != null || ActiveClient() is not { } client) return;
        title = title.Trim();
        var category = kind switch
        {
            BroadcastKind.Talk => TalkCategory,
            BroadcastKind.Art => ArtCategory,
            BroadcastKind.Game => game,
            _ => null,
        };
        if (kind != BroadcastKind.None && category == null) return;
        if (title.Length == 0 && category == null) return;
        var id = "a" + ++_seq;
        _applyId = id;
        ApplyText = "적용 중...";
        _applyCts = StartTimeout(() => OnTimeout(id, apply: true));
        Changed?.Invoke();
        if (!await client.SendBroadcastApplyAsync(id, title.Length > 0 ? title : null, category))
        {
            if (_applyId != id) return;
            EndApply();
            ApplyText = "치지직: 실패 (보내지 못함)";
            _log("방송 정보 적용 요청을 보내지 못함", LogLevel.Warn);
            Changed?.Invoke();
        }
    }

    void OnApplyResult(string id, BroadcastApplyResult? chzzk, BroadcastApplyResult? youtube)
    {
        if (id != _applyId) return;   // 짝이 없는 답은 버린다
        EndApply();
        var lines = new List<string>();   // 답에 없는 플랫폼은 쓰지 않는다(§2.8)
        if (chzzk != null) lines.Add(ResultLine("치지직", chzzk));
        if (youtube != null) lines.Add(ResultLine("유튜브", youtube));
        ApplyText = string.Join("\n", lines);
        Changed?.Invoke();
    }

    /// <summary>플랫폼 결과 한 줄을 만들고 로그에 남긴다. 유튜브 대기(pending)는 방송이 켜지면 서버가 적용한다(§2.7)</summary>
    string ResultLine(string platform, BroadcastApplyResult r)
    {
        if (r.Ok)
        {
            _log($"방송 정보 적용: {platform} 성공", LogLevel.Info);
            return $"{platform}: 성공";
        }
        if (r.Pending)
        {
            _log($"방송 정보 적용: {platform} 대기(방송이 켜지면 적용)", LogLevel.Info);
            return $"{platform}: 방송이 켜지면 적용";
        }
        _log($"방송 정보 적용: {platform} 실패 ({r.Code})", LogLevel.Warn);
        return FailText($"{platform}: 실패", r.Code, platform == "유튜브");
    }

    // ── 상태 ────────────────────────────────────────────────

    void OnStatus(BroadcastStatus status)
    {
        if (status == Status) return;
        Status = status;
        Changed?.Invoke();
    }

    // ── 안쪽 ────────────────────────────────────────────────

    /// <summary>등록돼 있고 클라이언트가 있을 때만 돌려준다(§2.9)</summary>
    SynapseClient? ActiveClient() => _client != null && _registered() ? _client : null;

    /// <summary>10초 뒤 act를 UI 스레드에서 부른다. 돌려준 토큰을 취소하면 부르지 않는다</summary>
    static CancellationTokenSource StartTimeout(Action act)
    {
        var cts = new CancellationTokenSource();
        _ = WaitAsync(cts.Token, act);
        return cts;
    }

    static async Task WaitAsync(CancellationToken ct, Action act)
    {
        try { await Task.Delay(ReplyTimeout, ct); }
        catch (OperationCanceledException) { return; }
        if (!ct.IsCancellationRequested) act();   // 호출한 UI 스레드로 돌아와 있다
    }

    void OnTimeout(string id, bool apply)
    {
        if (apply)
        {
            if (_applyId != id) return;
            EndApply();
            ApplyText = "치지직: 답 없음";
            _log("방송 정보 적용: 답 없음", LogLevel.Warn);
        }
        else
        {
            if (_searchId != id) return;
            EndSearch();
            SearchText = "답 없음";
            _log("카테고리 검색: 답 없음", LogLevel.Warn);
        }
        Changed?.Invoke();
    }

    void EndSearch()
    {
        _searchId = null;
        _searchCts?.Cancel();
        _searchCts = null;
    }

    void EndApply()
    {
        _applyId = null;
        _applyCts?.Cancel();
        _applyCts = null;
    }

    /// <summary>실패 글자. 코드는 Synapse가 준 짧은 코드뿐이다. 치지직 http_403은 다시 인증하라고, 유튜브 http_403은 하루 할당량 초과일 수 있다고 덧붙인다(§2.8)</summary>
    static string FailText(string prefix, string code, bool youtube = false) =>
        $"{prefix} ({code})" + (code != "http_403" ? "" : youtube ? " - 하루 할당량 초과일 수 있음" : " - 치지직 다시 인증 필요");
}
