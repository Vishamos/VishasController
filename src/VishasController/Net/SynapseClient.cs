using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace VishasController.Net;

/// <summary>
/// VishaSynapse 서버에 시그니처 41로 접속해 메시지를 받는다.
/// 보내는 것은 등록과, 등록된 동안의 서버 명령(server.shutdown, config.get·config.set, 명세 03 §4)뿐이다. 끊기면 스스로 다시 접속·등록한다. 이벤트는 생성한 스레드(UI)의 SynchronizationContext로 넘긴다.
/// </summary>
public sealed class SynapseClient
{
    public const int Signature = 41;
    public const int VishamosSignature = 11;
    public const int FaceSignature = 22;
    public const int BodySignature = 31;
    const int MaxMessageBytes = 64 * 1024;                                  // 서버 한도 (protocol §8)
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan RegisterTimeout = TimeSpan.FromSeconds(10);   // 서버 한도 30초보다 짧게
    static readonly TimeSpan MinRetry = TimeSpan.FromSeconds(1);
    static readonly TimeSpan MaxRetry = TimeSpan.FromSeconds(30);
    static readonly TimeSpan UnsupportedRetry = TimeSpan.FromSeconds(60);

    public event Action<LinkState, string>? LinkStateChanged;   // (단계, 설명)
    public event Action<ChzzkChat>? ChatReceived;
    public event Action<ChzzkState, string>? ChzzkStateChanged;   // (상태, 인증 URL. 없으면 "")
    public event Action<ServerLog>? ServerLogReceived;
    public event Action<int, string>? ServerError;             // (code, message)
    public event Action<int>? ServerConfigReceived;            // 서버 config.get 답의 ControllerShutdownMinutes
    public event Action<DeviceLog>? VishamosLogReceived;       // Vishamos 로그(from 11)
    public event Action<VishamosConfig>? VishamosConfigReceived;   // Vishamos config.get 답(from 11)
    public event Action<DeviceLog>? BodyLogReceived;           // 바디 로그(from 31, 명세 05 §6.7)
    public event Action<BodyConfig>? BodyConfigReceived;       // 바디 config.get 답(from 31)
    public event Action<IReadOnlyList<VishamosCharacter>>? VishamosCharactersReceived;   // Vishamos characters.get 답(from 11)
    public event Action<string, int, IReadOnlyList<(string Layer, string State)>>? VishamosActionsReceived;   // Vishamos actions.get 답(from 11): 캐릭터, 구성 번호, 동작
    public event Action<IReadOnlyList<VishamosSpace>>? VishamosSpacesReceived;   // Vishamos spaces.get 답(from 11)
    public event Action<IReadOnlyList<string>>? VishamosSpaceImagesReceived;   // Vishamos space_images.get 답(from 11)
    public event Action<IReadOnlyList<VishamosObjectKind>>? VishamosSpaceObjectsReceived;   // Vishamos space_objects.get 답(from 11)
    public event Action<IReadOnlyList<DeviceConn>>? ClientListReceived;   // 등록 직후 기기 연결 목록(규약 §5d)
    public event Action<DeviceConn>? ClientStatusReceived;                // 기기 연결 하나의 상태 변화(규약 §5d)
    public event Action<YoutubeState, string>? YoutubeStateChanged;       // 유튜브 로그인(상태, 인증 URL. 없으면 "", 규약 §5g)
    public event Action<BroadcastStatus>? BroadcastStatusReceived;         // 방송 상태(규약 §5g)
    public event Action<string, IReadOnlyList<BroadcastCategory>, string>? BroadcastSearchResultReceived;   // (requestId, 항목, 오류 코드. 없으면 "")
    public event Action<string, BroadcastApplyResult?, BroadcastApplyResult?>? BroadcastApplyResultReceived;   // (requestId, 치지직 결과, 유튜브 결과. 답에 없으면 null)

    readonly SynchronizationContext _ui;
    Uri _uri;                                                   // 접속 시도마다 읽는다. SetNextUri로 바뀐다
    CancellationTokenSource? _cts;
    Task? _loop;
    ClientWebSocket? _ws;                                       // 등록된 동안만 값이 있다
    readonly SemaphoreSlim _sendLock = new(1, 1);               // ClientWebSocket은 동시에 하나만 보낼 수 있다

    public SynapseClient(Uri uri, SynchronizationContext ui)
    {
        _uri = uri;
        _ui = ui;
    }

    public Uri Uri => Volatile.Read(ref _uri);

    /// <summary>다음 접속 시도부터 쓸 주소. 지금 연결은 건드리지 않는다(명세 01 §2.9a 아니오)</summary>
    public void SetNextUri(Uri uri) => Volatile.Write(ref _uri, uri);

    public void Start()
    {
        if (_loop != null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts == null || _loop == null) return;
        _cts.Cancel();
        try { await _loop.ConfigureAwait(false); } catch { /* 종료 중 예외는 무시 */ }
        _cts.Dispose();
        _cts = null;
        _loop = null;
        Post(() => LinkStateChanged?.Invoke(LinkState.Stopped, ""));
    }

    // ── 재접속 루프 ─────────────────────────────────────────

    async Task RunAsync(CancellationToken ct)
    {
        var retry = MinRetry;
        while (!ct.IsCancellationRequested)
        {
            var result = await RunOnceAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) break;

            if (result.WasRegistered) retry = MinRetry;   // 한 번이라도 등록됐으면 대기 시간 초기화

            TimeSpan wait;
            if (result.Reject == HandleResult.Forbidden)
            {
                wait = UnsupportedRetry;   // 409와 같이 60초마다 다시 시도 (명세 03 §1.2)
                RaiseLink(LinkState.Forbidden, $"같은 PC 주소(localhost)로 접속해야 함 · {wait.TotalSeconds:0}초 후 다시 시도");
            }
            else if (result.Reject == HandleResult.Unsupported)
            {
                wait = UnsupportedRetry;
                RaiseLink(LinkState.Unsupported, $"서버가 컨트롤러(41)를 지원하지 않음 · {wait.TotalSeconds:0}초 후 다시 시도");
            }
            else if (result.Reject == HandleResult.Conflict)
            {
                wait = UnsupportedRetry;   // 41 미지원과 같은 60초 간격 (명세 03 §1.3)
                RaiseLink(LinkState.Conflict, $"다른 컨트롤러가 이미 연결됨 · {wait.TotalSeconds:0}초 후 다시 시도");
            }
            else
            {
                wait = retry;
                RaiseLink(LinkState.Waiting, $"{result.Reason} · {wait.TotalSeconds:0}초 후 다시 접속");
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, MaxRetry.Ticks));
            }

            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    readonly record struct SessionResult(bool WasRegistered, HandleResult Reject, string Reason);

    /// <summary>한 번 접속해서 끊길 때까지 받는다.</summary>
    async Task<SessionResult> RunOnceAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        // 서버가 30초마다 ping을 보내고 ClientWebSocket이 pong을 자동으로 보낸다.
        // 반대로 서버가 말없이 사라진 경우를 잡으려고 우리도 ping을 보내고 응답을 기다린다(.NET 9+).
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(30);

        bool registered = false;
        var uri = Volatile.Read(ref _uri);
        try
        {
            RaiseLink(LinkState.Connecting, uri.ToString());
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(ConnectTimeout);
                await ws.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
            }

            RaiseLink(LinkState.Registering, "");
            var reg = Encoding.UTF8.GetBytes(MessageParser.RegisterJson(Signature));
            await ws.SendAsync(reg, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

            // 등록 응답이 제때 오지 않으면 연결을 끊는다.
            _ = Task.Delay(RegisterTimeout, ct).ContinueWith(_ =>
            {
                if (!Volatile.Read(ref registered)) try { ws.Abort(); } catch { }
            }, TaskScheduler.Default);

            var buffer = new byte[8 * 1024];
            while (true)
            {
                var text = await ReceiveTextAsync(ws, buffer, ct).ConfigureAwait(false);
                if (text == null)
                {
                    var why = ws.CloseStatus is { } s ? $"서버가 연결을 닫음 ({(int)s} {ws.CloseStatusDescription})" : "연결 끊김";
                    return new(registered, HandleResult.Ok, why);
                }
                if (text.Length == 0) continue; // 바이너리·크기 초과 메시지는 버림

                var handled = Handle(text, ref registered);
                if (registered) Volatile.Write(ref _ws, ws);
                if (handled != HandleResult.Ok)
                {
                    await CloseQuietlyAsync(ws).ConfigureAwait(false);
                    return new(false, handled, "");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CloseQuietlyAsync(ws).ConfigureAwait(false);
            return new(registered, HandleResult.Ok, "종료");
        }
        catch (OperationCanceledException)
        {
            return new(registered, HandleResult.Ok, "접속 시간 초과");
        }
        catch (WebSocketException ex)
        {
            return new(registered, HandleResult.Ok, registered || ws.State != WebSocketState.Aborted
                ? Describe(ex) : "등록 응답 없음");
        }
        catch (Exception ex)
        {
            return new(registered, HandleResult.Ok, ex.Message);
        }
        finally
        {
            Volatile.Write(ref _ws, null);
        }
    }

    // ── 보내기 (등록된 동안만) ───────────────────────────────

    /// <summary>server.shutdown을 보낸다. 등록되지 않았거나 보내지 못하면 false.</summary>
    public Task<bool> SendShutdownAsync() => SendAsync(MessageParser.ServerShutdownJson(Signature));

    /// <summary>서버 설정(config.get)을 요청한다. 답은 ServerConfigReceived로 온다.</summary>
    public Task<bool> RequestConfigAsync() => SendAsync(MessageParser.ConfigGetJson(Signature));

    /// <summary>서버 자동 종료 시간을 바꾼다(config.set). 서버가 config.get 형식으로 현재 값을 돌려준다.</summary>
    public Task<bool> SetShutdownMinutesAsync(int minutes) => SendAsync(MessageParser.ConfigSetJson(Signature, minutes));

    /// <summary>Vishamos에 설정(config.get)을 요청한다. 답은 VishamosConfigReceived로 온다.</summary>
    public Task<bool> RequestVishamosConfigAsync() => SendAsync(MessageParser.DeviceConfigGetJson(Signature, VishamosSignature));

    /// <summary>바디에 설정(config.get)을 요청한다. 답은 BodyConfigReceived로 온다.</summary>
    public Task<bool> RequestBodyConfigAsync() => SendAsync(MessageParser.DeviceConfigGetJson(Signature, BodySignature));

    /// <summary>바디 설정을 바꾼다(config.set). dataJson은 바꿀 키만 담은 JSON 객체. 답은 config.get 형식으로 온다.</summary>
    public Task<bool> SetBodyConfigAsync(string dataJson) => SendAsync(MessageParser.DeviceConfigSetJson(Signature, BodySignature, dataJson));

    /// <summary>Vishamos에 캐릭터 목록(characters.get)을 요청한다. 답은 VishamosCharactersReceived로 온다.</summary>
    public Task<bool> RequestVishamosCharactersAsync() => SendAsync(MessageParser.CharactersGetJson(Signature, VishamosSignature));

    /// <summary>Vishamos에 무기 하나의 동작 목록(actions.get)을 요청한다. 답은 VishamosActionsReceived로 온다.</summary>
    public Task<bool> RequestVishamosActionsAsync(string character, int set) => SendAsync(MessageParser.ActionsGetJson(Signature, VishamosSignature, character, set));

    /// <summary>Vishamos에 공간 목록(spaces.get)을 요청한다. 답은 VishamosSpacesReceived로 온다.</summary>
    public Task<bool> RequestVishamosSpacesAsync() => SendAsync(MessageParser.SpacesGetJson(Signature, VishamosSignature));

    /// <summary>Vishamos에 배경 그림 목록(space_images.get)을 요청한다. 답은 VishamosSpaceImagesReceived로 온다.</summary>
    public Task<bool> RequestVishamosSpaceImagesAsync() => SendAsync(MessageParser.SpaceImagesGetJson(Signature, VishamosSignature));

    /// <summary>Vishamos에 소품 종류 목록(space_objects.get)을 요청한다. 답은 VishamosSpaceObjectsReceived로 온다.</summary>
    public Task<bool> RequestVishamosSpaceObjectsAsync() => SendAsync(MessageParser.SpaceObjectsGetJson(Signature, VishamosSignature));

    /// <summary>Vishamos 설정을 바꾼다(config.set). dataJson은 바꿀 키만 담은 JSON 객체. 답은 config.get 형식으로 온다.</summary>
    public Task<bool> SetVishamosConfigAsync(string dataJson) => SendAsync(MessageParser.DeviceConfigSetJson(Signature, VishamosSignature, dataJson));

    /// <summary>감지 키(F13∼F24)의 누름·뗌을 Vishamos(11)로 보낸다(명세 08 §6.1). 등록돼 있지 않으면 false(버림, §6.3)</summary>
    public Task<bool> SendDetectKeyAsync(int rawcode, bool down) =>
        SendAsync(MessageParser.InputKeyJson(Signature, VishamosSignature, down, rawcode));

    /// <summary>치지직 카테고리를 검색한다(규약 §5g). 답은 BroadcastSearchResultReceived로 온다.</summary>
    public Task<bool> SendBroadcastSearchAsync(string requestId, string query) => SendAsync(MessageParser.BroadcastSearchJson(Signature, requestId, query));

    /// <summary>방송 제목·카테고리를 바꾼다(규약 §5g). null인 값은 보내지 않는다. 답은 BroadcastApplyResultReceived로 온다.</summary>
    public Task<bool> SendBroadcastApplyAsync(string requestId, string? title, BroadcastCategory? category) =>
        SendAsync(MessageParser.BroadcastApplyJson(Signature, requestId, title, category));

    async Task<bool> SendAsync(string json)
    {
        var ws = Volatile.Read(ref _ws);
        if (ws == null) return false;
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ws.State != WebSocketState.Open) return false;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch { return false; /* 보내는 중 끊김·시간 초과. 끊김은 수신 루프가 처리한다 */ }
        finally { _sendLock.Release(); }
    }

    static string Describe(WebSocketException ex) =>
        ex.InnerException?.Message ?? ex.Message;

    /// <summary>Ok가 아니면 등록이 거부된 것이다(404 41 미지원, 403 다른 PC, 409 이미 등록됨).</summary>
    enum HandleResult { Ok, Unsupported, Forbidden, Conflict }

    HandleResult Handle(string text, ref bool registered)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return HandleResult.Ok; }   // 깨진 메시지는 버림

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return HandleResult.Ok;
            root.TryGetProperty("data", out var data);

            switch (MessageParser.GetString(root, "type"))
            {
                case "client.registered":
                    Volatile.Write(ref registered, true);
                    var index = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("index", out var i)
                        && i.ValueKind == JsonValueKind.Number && i.TryGetInt32(out var number) ? number.ToString() : "?";
                    RaiseLink(LinkState.Registered, $"연결 번호 {index}");
                    break;

                case "error":
                    int code = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
                    var message = MessageParser.SanitizeMessage(data);
                    // 등록 전 404 = 서버가 시그니처 41을 모름
                    if (!registered)
                    {
                        if (code == 404) return HandleResult.Unsupported;
                        if (code == 403) return HandleResult.Forbidden;
                        if (code == 409) return HandleResult.Conflict;
                    }
                    Post(() => ServerError?.Invoke(code, message));
                    break;

                case "chzzk.chat":
                    if (data.ValueKind == JsonValueKind.Object)
                    {
                        var chat = MessageParser.ParseChat(data);
                        Post(() => ChatReceived?.Invoke(chat));
                    }
                    break;

                case "chzzk.status":
                    var state = MessageParser.ParseState(MessageParser.GetString(data, "state"));
                    var authUrl = state == ChzzkState.AuthRequired ? MessageParser.GetString(data, "authUrl") : "";
                    Post(() => ChzzkStateChanged?.Invoke(state, authUrl));
                    break;

                case "client.list":
                    // 서버(from 0)가 보낸 것만 받는다. 기기가 흉내 내는 것을 막는다
                    if (root.TryGetProperty("from", out var lf) && lf.TryGetInt32(out var lfrom) && lfrom == 0
                        && MessageParser.ParseClientList(data) is { } conns)
                        Post(() => ClientListReceived?.Invoke(conns));
                    break;

                case "client.status":
                    if (root.TryGetProperty("from", out var sf) && sf.TryGetInt32(out var sfrom) && sfrom == 0
                        && MessageParser.ParseDeviceConn(data) is { } conn)
                        Post(() => ClientStatusReceived?.Invoke(conn));
                    break;

                // 방송 정보(규약 §5g)는 서버(from 0)가 보낸 것만 받는다
                case "youtube.status":
                    if (FromServer(root))
                    {
                        var ystate = MessageParser.ParseYoutubeState(MessageParser.GetString(data, "state"));
                        var yurl = ystate == YoutubeState.AuthRequired ? MessageParser.GetString(data, "authUrl") : "";
                        Post(() => YoutubeStateChanged?.Invoke(ystate, yurl));
                    }
                    break;

                case "broadcast.status":
                    if (FromServer(root) && MessageParser.ParseBroadcastStatus(data) is { } bstatus)
                        Post(() => BroadcastStatusReceived?.Invoke(bstatus));
                    break;

                case "broadcast.category.result":
                    if (FromServer(root) && MessageParser.ParseBroadcastSearchResult(data) is var (sid, sitems, serr))
                        Post(() => BroadcastSearchResultReceived?.Invoke(sid, sitems, serr));
                    break;

                case "broadcast.apply.result":
                    if (FromServer(root) && MessageParser.ParseBroadcastApplyResult(data) is var (aid, achzzk, ayoutube))
                        Post(() => BroadcastApplyResultReceived?.Invoke(aid, achzzk, ayoutube));
                    break;

                case "log":
                    // 서버 로그만 받는다(from 0). 기기 로그(§5b)는 이 단계에서 다루지 않는다.
                    // from 0은 서버 로그, from 11은 Vishamos 로그(규약 §5b). 다른 기기 로그는 무시한다.
                    if (data.ValueKind == JsonValueKind.Object && root.TryGetProperty("from", out var f) && f.TryGetInt32(out var from))
                    {
                        if (from == 0)
                        {
                            if (MessageParser.IsStatsLog(data)) break;   // 1분 통계는 버린다(명세 03 §4)
                            var log = MessageParser.ParseServerLog(data);
                            Post(() => ServerLogReceived?.Invoke(log));
                        }
                        else if (from == VishamosSignature)
                        {
                            var dlog = MessageParser.ParseDeviceLog(data);
                            Post(() => VishamosLogReceived?.Invoke(dlog));
                        }
                        else if (from == BodySignature)
                        {
                            var blog = MessageParser.ParseDeviceLog(data);
                            Post(() => BodyLogReceived?.Invoke(blog));
                        }
                    }
                    break;

                case "config.get":
                    // from 0은 서버 설정 답(규약 §10), from 11은 Vishamos 설정 답(규약 §5b). 다른 기기는 무시한다.
                    if (data.ValueKind == JsonValueKind.Object && root.TryGetProperty("from", out var cf) && cf.TryGetInt32(out var cfrom))
                    {
                        if (cfrom == 0 && data.TryGetProperty(MessageParser.ShutdownMinutesKey, out var m) && m.TryGetInt32(out var minutes))
                            Post(() => ServerConfigReceived?.Invoke(minutes));
                        else if (cfrom == VishamosSignature)
                        {
                            var vconfig = MessageParser.ParseVishamosConfig(data);
                            Post(() => VishamosConfigReceived?.Invoke(vconfig));
                        }
                        else if (cfrom == BodySignature)
                        {
                            var bconfig = MessageParser.ParseBodyConfig(data);
                            Post(() => BodyConfigReceived?.Invoke(bconfig));
                        }
                    }
                    break;

                case "characters.get":
                    // from 11만 받는다(Vishamos 규약 §2.3)
                    if (root.TryGetProperty("from", out var kf) && kf.TryGetInt32(out var kfrom) && kfrom == VishamosSignature
                        && MessageParser.ParseCharacters(data) is { } characters)
                        Post(() => VishamosCharactersReceived?.Invoke(characters));
                    break;

                case "actions.get":
                    // from 11만 받는다(Vishamos 규약 §2.3)
                    if (root.TryGetProperty("from", out var acf) && acf.TryGetInt32(out var acfrom) && acfrom == VishamosSignature
                        && MessageParser.ParseActions(data) is { } answer)
                        Post(() => VishamosActionsReceived?.Invoke(answer.Character, answer.Set, answer.Actions));
                    break;

                case "spaces.get":
                    // from 11만 받는다(Vishamos 규약 §2.4)
                    if (root.TryGetProperty("from", out var spf) && spf.TryGetInt32(out var spfrom) && spfrom == VishamosSignature
                        && MessageParser.ParseSpaces(data) is { } spaces)
                        Post(() => VishamosSpacesReceived?.Invoke(spaces));
                    break;

                case "space_images.get":
                    // from 11만 받는다(Vishamos 규약 §2.7)
                    if (root.TryGetProperty("from", out var imf) && imf.TryGetInt32(out var imfrom) && imfrom == VishamosSignature
                        && MessageParser.ParseSpaceImages(data) is { } images)
                        Post(() => VishamosSpaceImagesReceived?.Invoke(images));
                    break;

                case "space_objects.get":
                    // from 11만 받는다(Vishamos 규약 §2.8)
                    if (root.TryGetProperty("from", out var obf) && obf.TryGetInt32(out var obfrom) && obfrom == VishamosSignature
                        && MessageParser.ParseSpaceObjects(data) is { } kinds)
                        Post(() => VishamosSpaceObjectsReceived?.Invoke(kinds));
                    break;

                // 모르는 type은 무시 (나중에 후원 등 추가 가능)
            }
        }
        return HandleResult.Ok;
    }

    static bool FromServer(JsonElement root) => root.TryGetProperty("from", out var f) && f.TryGetInt32(out var from) && from == 0;

    /// <summary>텍스트 메시지 하나를 받는다. 닫히면 null, 버릴 메시지면 "".</summary>
    static async Task<string?> ReceiveTextAsync(ClientWebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        bool tooBig = false;
        WebSocketReceiveResult r;
        do
        {
            r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            if (!tooBig)
            {
                if (ms.Length + r.Count > MaxMessageBytes) { tooBig = true; ms.SetLength(0); }
                else ms.Write(buffer, 0, r.Count);
            }
        } while (!r.EndOfMessage);

        if (tooBig || r.MessageType != WebSocketMessageType.Text) return "";
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    static async Task CloseQuietlyAsync(ClientWebSocket ws)
    {
        if (ws.State != WebSocketState.Open) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", cts.Token).ConfigureAwait(false);
        }
        catch { /* 이미 끊긴 경우 */ }
    }

    void RaiseLink(LinkState state, string detail) => Post(() => LinkStateChanged?.Invoke(state, detail));

    void Post(Action action) => _ui.Post(_ => action(), null);
}
