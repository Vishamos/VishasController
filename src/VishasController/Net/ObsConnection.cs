using System.Text.Json;
using System.Text.Json.Nodes;

namespace VishasController.Net;

/// <summary>OBS 소켓 연결 상태(명세 08 §2.5). 화면의 "연결됨 / 연결 중 / 연결 안 됨".</summary>
public enum ObsLink { Connecting, Connected, Disconnected }

/// <summary>OBS 장면 하나(sceneUuid와 이름)</summary>
public sealed record ObsSceneInfo(string Uuid, string Name);

/// <summary>OBS 입력 하나(inputUuid와 이름, 명세 14 §3.1)</summary>
public sealed record ObsInputInfo(string Uuid, string Name);

/// <summary>
/// OBS 직접 연결 관리(명세 08 §2). 연결이 끊기거나 실패하면 다시 연결한다:
/// 1초부터 2배씩 최대 30초(명세 01 §2.5와 같음, 연결에 성공한 뒤 끊기면 1초부터), 인증 실패는 60초마다(명세 01 §2.7 방식).
/// 로그에는 실패 종류가 바뀔 때와 다시 연결됐을 때만 남기고, 주소·비밀번호는 쓰지 않는다(명세 08 §2.6, §8).
/// 이벤트는 백그라운드 스레드에서 호출된다(UI는 받는 쪽이 UI 스레드로 넘긴다).
/// </summary>
public sealed class ObsConnection
{
    static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
    static readonly TimeSpan MaxRetry = TimeSpan.FromSeconds(30);
    static readonly TimeSpan AuthRetry = TimeSpan.FromSeconds(60);
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    CancellationTokenSource? _cts;
    Task _loop = Task.CompletedTask;
    volatile ObsClient? _client;

    /// <summary>연결 상태가 바뀔 때</summary>
    public event Action<ObsLink>? LinkChanged;

    /// <summary>로그 탭에 남길 한 줄</summary>
    public event Action<string>? LogEmitted;

    /// <summary>OBS 이벤트(이벤트 이름, 데이터). 연결이 새로 될 때마다 같은 이벤트로 이어진다.</summary>
    public event Action<string, JsonElement>? EventReceived;

    public bool IsConnected => _client != null;

    /// <summary>연결돼 있을 때 OBS 요청을 보낸다(연결 안 됐으면 InvalidOperationException).</summary>
    public Task<JsonElement> RequestAsync(string type, JsonObject? data, CancellationToken ct, TimeSpan? timeout = null)
    {
        var c = _client ?? throw new InvalidOperationException("OBS에 연결돼 있지 않음");
        return c.RequestAsync(type, data, ct, timeout);
    }

    /// <summary>장면 목록(OBS 목록 순서)과 방송 중인 장면의 sceneUuid(명세 08 §3.1). sceneUuid가 없는 장면은 뺀다.</summary>
    public async Task<(IReadOnlyList<ObsSceneInfo> Scenes, string? ProgramUuid)> GetSceneListAsync(CancellationToken ct)
    {
        var d = await RequestAsync("GetSceneList", null, ct);
        var list = new List<(int Index, ObsSceneInfo Scene)>();
        if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("scenes", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in arr.EnumerateArray())
            {
                var uuid = s.TryGetProperty("sceneUuid", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                var name = s.TryGetProperty("sceneName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (string.IsNullOrEmpty(uuid)) continue;
                var index = s.TryGetProperty("sceneIndex", out var i) && i.TryGetInt32(out var iv) ? iv : 0;
                list.Add((index, new ObsSceneInfo(uuid, name ?? "")));
            }
        }
        var program = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("currentProgramSceneUuid", out var p)
            && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        // obs-websocket은 sceneIndex 0이 OBS 화면의 맨 아래 장면이라 내림차순으로 OBS 화면과 맞춘다
        return (list.OrderByDescending(x => x.Index).Select(x => x.Scene).ToList(), program);
    }

    /// <param name="getPassword">연결을 시도할 때마다 불러 비밀번호를 새로 얻는다(명세 08 §2.3)</param>
    public void Start(string url, Func<string?> getPassword)
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(() => RunAsync(url, getPassword, ct));
    }

    /// <summary>설정 창에서 확인을 눌렀을 때: 주소가 같아도 끊고 바로 다시 연결한다(인증 실패 대기 중이어도, 명세 08 §2.4a).</summary>
    public async Task RestartAsync(string url, Func<string?> getPassword)
    {
        await StopAsync();
        Start(url, getPassword);
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        try { await _loop; } catch { }
        _cts?.Dispose();
        _cts = null;
    }

    async Task RunAsync(string url, Func<string?> getPassword, CancellationToken ct)
    {
        var retry = FirstRetry;
        string? lastFailure = null;   // 마지막으로 로그에 남긴 실패 종류(같은 실패는 다시 남기지 않음)

        while (!ct.IsCancellationRequested)
        {
            LinkChanged?.Invoke(ObsLink.Connecting);
            ObsClient client;
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(ConnectTimeout);
                client = await ObsClient.ConnectAsync(url, getPassword(), connectCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (ObsAuthException e)
            {
                Fail(ref lastFailure, "auth", e.Missing
                    ? "OBS 비밀번호가 필요함 · 60초마다 다시 시도"
                    : "OBS 인증 실패(비밀번호 확인) · 60초마다 다시 시도");
                if (!await Delay(AuthRetry, ct)) break;
                continue;
            }
            catch (Exception)
            {
                var wait = retry;
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, MaxRetry.Ticks));
                Fail(ref lastFailure, "unreachable", "OBS에 연결할 수 없음(OBS 실행·WebSocket 서버 설정 확인)");
                if (!await Delay(wait, ct)) break;
                continue;
            }

            // 연결됨
            _client = client;
            client.EventReceived += (type, data) => EventReceived?.Invoke(type, data);
            lastFailure = null;
            LogEmitted?.Invoke("OBS 연결됨");
            LinkChanged?.Invoke(ObsLink.Connected);
            try { await client.Closed.WaitAsync(ct); }
            catch (OperationCanceledException) { /* 종료·설정 변경 */ }
            _client = null;
            await client.DisposeAsync();
            if (ct.IsCancellationRequested) break;

            LogEmitted?.Invoke("OBS 연결 끊김");
            lastFailure = "unreachable";   // 이어지는 연결 실패는 끊김과 같은 실패로 본다
            LinkChanged?.Invoke(ObsLink.Disconnected);
            if (!await Delay(FirstRetry, ct)) break;
            retry = TimeSpan.FromTicks(FirstRetry.Ticks * 2);   // 성공한 뒤 끊기면 1초부터
        }
        LinkChanged?.Invoke(ObsLink.Disconnected);
    }

    void Fail(ref string? lastFailure, string kind, string text)
    {
        LinkChanged?.Invoke(ObsLink.Disconnected);
        if (lastFailure == kind) return;
        lastFailure = kind;
        LogEmitted?.Invoke(text);
    }

    static async Task<bool> Delay(TimeSpan wait, CancellationToken ct)
    {
        try { await Task.Delay(wait, ct); return true; }
        catch (OperationCanceledException) { return false; }
    }
}
