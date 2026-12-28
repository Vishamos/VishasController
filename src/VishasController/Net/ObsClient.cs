using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VishasController.Net;

/// <summary>OBS 인증 실패(비밀번호 틀림·필요). 다시 연결 간격이 일반 실패와 다르다(명세 08 §2.4a).</summary>
public sealed class ObsAuthException : Exception
{
    /// <summary>true면 OBS는 비밀번호를 요구하는데 설정에 비밀번호가 없는 경우</summary>
    public bool Missing { get; }

    public ObsAuthException(bool missing) : base(missing ? "비밀번호 필요" : "인증 실패") { Missing = missing; }
}

/// <summary>OBS가 요청을 거절함. 메시지는 요청 이름과 코드만 담는다(OBS comment는 이름이 섞일 수 있어 넣지 않음, 명세 08 §8).</summary>
public sealed class ObsRequestException(string requestType, int code)
    : InvalidOperationException($"{requestType}, 코드 {code}")
{
    public string RequestType { get; } = requestType;
    public int Code { get; } = code;
}

/// <summary>
/// obs-websocket v5 최소 클라이언트(JSON). 요청은 requestId로 응답과 짝지어 Task로 돌려주고,
/// OBS 이벤트는 EventReceived로 알린다(Mod-6이 GetSceneList·CurrentProgramSceneChanged 등에 쓴다).
/// 비밀번호는 인증 계산에만 쓰고 보관·출력하지 않는다.
/// </summary>
public sealed class ObsClient : IAsyncDisposable
{
    const int EventSubScenes = 1 << 2;   // Scenes 이벤트 묶음(SceneNameChanged, CurrentProgramSceneChanged 등)
    const int EventSubInputs = 1 << 3;   // Inputs 이벤트 묶음(InputMuteStateChanged, InputNameChanged, InputRemoved 등, 명세 14 §3.4)
    const int EventSubOutputs = 1 << 6;  // Outputs 이벤트 묶음(StreamStateChanged, RecordStateChanged 등, 명세 17 §3.2)
    const int MaxMessageBytes =16 * 1024 * 1024;   // 받는 메시지 한 건 한도(명세 08 §8)
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    readonly ClientWebSocket _ws = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    readonly SemaphoreSlim _sendLock = new(1, 1);
    readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>OBS 이벤트(이벤트 이름, 이벤트 데이터). 받기 스레드에서 호출된다.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>연결이 끊기면 완료된다.</summary>
    public Task Closed => _closed.Task;

    /// <summary>접속하고 인증(Identify)까지 마친 클라이언트를 돌려준다. 실패하면 예외(인증 문제는 ObsAuthException).</summary>
    public static async Task<ObsClient> ConnectAsync(string url, string? password, CancellationToken ct)
    {
        var c = new ObsClient();
        try
        {
            c._ws.Options.AddSubProtocol("obsjson");
            await c._ws.ConnectAsync(new Uri(url), ct);

            var hello = await c.ReceiveJsonAsync(ct);
            var d = hello.GetProperty("d");
            var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = EventSubScenes | EventSubInputs | EventSubOutputs };
            if (d.TryGetProperty("authentication", out var auth))
            {
                if (string.IsNullOrEmpty(password)) throw new ObsAuthException(missing: true);
                identify["authentication"] = MakeAuth(password,
                    auth.GetProperty("salt").GetString()!, auth.GetProperty("challenge").GetString()!);
            }
            await c.SendAsync(new JsonObject { ["op"] = 1, ["d"] = identify }, ct);

            var identified = await c.ReceiveJsonAsync(ct);   // 인증 실패면 close code 4009로 닫힌다
            if (identified.GetProperty("op").GetInt32() != 2) throw new InvalidOperationException("Identified 아님");
        }
        catch
        {
            await c.DisposeAsync();
            throw;
        }
        _ = Task.Run(c.ReceiveLoopAsync);
        return c;
    }

    // obs-websocket 5 인증: base64(sha256(base64(sha256(password + salt)) + challenge))
    static string MakeAuth(string password, string salt, string challenge)
    {
        static string B64Sha(string s) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        return B64Sha(B64Sha(password + salt) + challenge);
    }

    /// <summary>요청을 보내고 응답 데이터(responseData, 없으면 default)를 돌려준다. 실패·시간(timeout, 없으면 5초) 초과는 예외.</summary>
    public async Task<JsonElement> RequestAsync(string type, JsonObject? data, CancellationToken ct, TimeSpan? timeout = null)
    {
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var d = new JsonObject { ["requestType"] = type, ["requestId"] = id };
            if (data != null) d["requestData"] = data;
            await SendAsync(new JsonObject { ["op"] = 6, ["d"] = d }, ct);

            var res = await tcs.Task.WaitAsync(timeout ?? RequestTimeout, ct);
            var status = res.GetProperty("requestStatus");
            if (!status.GetProperty("result").GetBoolean())
            {
                // OBS comment는 장면·소스 이름 등이 섞일 수 있어 넣지 않는다(명세 08 §8)
                var code = status.TryGetProperty("code", out var cd) && cd.TryGetInt32(out var n) ? n : 0;
                throw new ObsRequestException(type, code);
            }
            return res.TryGetProperty("responseData", out var rd) ? rd : default;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    async Task SendAsync(JsonObject msg, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync(ct);
        try { await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
        finally { _sendLock.Release(); }
    }

    // 접속 절차용: 버려진 메시지나 깨진 JSON은 접속 실패로 본다
    async Task<JsonElement> ReceiveJsonAsync(CancellationToken ct)
    {
        var bytes = await ReceiveMessageAsync(ct) ?? throw new InvalidDataException("OBS 메시지 한도 초과 또는 바이너리");
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    /// <summary>메시지 한 건을 받는다. 16MB를 넘거나 바이너리면 끝까지 읽어 버리고 null(연결 유지).</summary>
    async Task<byte[]?> ReceiveMessageAsync(CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        var drop = false;
        while (true)
        {
            var r = await _ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                if ((int?)_ws.CloseStatus == 4009) throw new ObsAuthException(missing: false);   // 4009 = AuthenticationFailed
                throw new IOException("OBS 연결 종료");
            }
            if (r.MessageType == WebSocketMessageType.Binary) drop = true;
            if (!drop)
            {
                if (ms.Length + r.Count > MaxMessageBytes) { drop = true; ms.SetLength(0); }
                else ms.Write(buf, 0, r.Count);
            }
            if (r.EndOfMessage) break;
        }
        return drop ? null : ms.ToArray();
    }

    async Task ReceiveLoopAsync()
    {
        try
        {
            while (true)
            {
                var bytes = await ReceiveMessageAsync(CancellationToken.None);
                if (bytes == null) continue;   // 한도 초과·바이너리: 그 건만 버림
                try
                {
                    using var doc = JsonDocument.Parse(bytes);
                    var msg = doc.RootElement;
                    var op = msg.GetProperty("op").GetInt32();
                    var d = msg.GetProperty("d");
                    if (op == 7 && _pending.TryGetValue(d.GetProperty("requestId").GetString()!, out var tcs))
                    {
                        tcs.TrySetResult(d.Clone());
                    }
                    else if (op == 5)
                    {
                        try
                        {
                            EventReceived?.Invoke(d.GetProperty("eventType").GetString()!,
                                d.TryGetProperty("eventData", out var ed) ? ed.Clone() : default);
                        }
                        catch { /* 받는 쪽 오류로 연결 받기가 멈추지 않게 */ }
                    }
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
                {
                    // 깨진 JSON·필수 키 없음: 그 건만 버리고 계속 받는다
                }
            }
        }
        catch (Exception e)
        {
            foreach (var t in _pending.Values) t.TrySetException(e);
            _closed.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            // 상대가 닫기 응답을 안 보내도 멈추지 않도록 1초 제한
            using var timeout = new CancellationTokenSource(1000);
            if (_ws.State == WebSocketState.Open)
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
        }
        catch { }
        _ws.Dispose();
        _closed.TrySetResult();
    }
}
