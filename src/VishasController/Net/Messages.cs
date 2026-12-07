using System.Text.Json;
using System.Text.RegularExpressions;

namespace VishasController.Net;

/// <summary>서버(VishaSynapse)와의 연결 단계.</summary>
public enum LinkState
{
    Stopped,      // 시작 전 또는 종료됨
    Connecting,   // WebSocket 접속 중
    Registering,  // client.register를 보내고 응답 대기
    Registered,   // 등록 완료, 메시지 수신 중
    Waiting,      // 끊김. 잠시 후 다시 접속
    Unsupported,  // 서버가 시그니처 41을 모름(404). 길게 기다렸다가 다시 시도
    Forbidden,    // 다른 PC에서 등록함(403). 60초마다 다시 시도
    Conflict,     // 다른 컨트롤러가 이미 등록됨(409). 60초마다 다시 시도
}

/// <summary>chzzk.status의 state. docs/protocol/README.md §5a.</summary>
public enum ChzzkState
{
    Unknown,       // 아직 받지 못함(서버 미연결 포함) 또는 모르는 값
    Disabled,      // 서버가 치지직 연동을 하지 않는 중. 서버를 다시 켜야 바뀐다
    Connected,     // 채팅을 받는 중
    Disconnected,  // 서버가 치지직에 재연결 중. 이 동안의 채팅은 받지 못한다
    AuthRequired,  // 실행 PC에서 치지직 재로그인 필요
}

/// <summary>로그 등급. 규약 §5c의 level(error·warn·info). 모르는 값은 Info.</summary>
public enum LogLevel
{
    Info,
    Warn,
    Error,
}

/// <summary>기기 연결 하나의 상태(규약 §5d). Disconnected는 client.status에만 온다.</summary>
public enum DeviceLinkState
{
    Connected,
    Delay,
    Disconnected,
}

/// <summary>기기 연결 하나(규약 §5d). Index는 연결 번호이며 다시 쓰이지 않는다.</summary>
public sealed record DeviceConn(int Signature, int Index, DeviceLinkState State);

/// <summary>서버 로그(type log, from 0)의 표시용 값. Text는 이미 가리고 자른 "[등급] code message".</summary>
public sealed record ServerLog(LogLevel Level, string Text, DateTimeOffset Time);

/// <summary>기기(Vishamos) 로그(type log, from 11)의 표시용 값. Message는 이미 가리고 자른 내용.</summary>
public sealed record DeviceLog(LogLevel Level, string Message, DateTimeOffset Time)
{
    /// <summary>"[등급] message"</summary>
    public string Text => $"[{MessageParser.LevelLabel(Level)}] {Message}";
}

/// <summary>
/// Vishamos config.get 답(규약 §2). 숫자·불리언 값은 키가 없거나 형식이 틀리면 null.
/// RootLockedPresent는 root_locked 키가 있었는지(없으면 캐릭터 없음).
/// </summary>
/// <remarks>
/// Character는 character 키가 문자열일 때만 값, GamePresent는 game 키가 문자열 또는 null로 있었는지(Game이 null이면 "캐릭터별"),
/// KeysPresent는 세 키 목록이 모두 있었는지, Keys는 규약 형식에 맞게 읽었을 때만 값(명세 11 §2.9).
/// </remarks>
public sealed record VishamosConfig(double? ReconnectSec, double? RegisterTimeoutSec, bool RootLockedPresent, bool? RootLocked, bool? BodyStats,
    string? Character = null, bool GamePresent = false, string? Game = null, bool KeysPresent = false, KeyLists? Keys = null, string? Outfit = null,
    string? Space = null, VishamosSpacePose? SpacePose = null);

/// <summary>config.get 답의 space_pose(규약 §2): 지금 공간 안 캐릭터 위치(미터)와 Y축 회전(도). 네 값이 모두 숫자일 때만 만든다.</summary>
public sealed record VishamosSpacePose(double X, double Y, double Z, double Yaw);

/// <summary>spaces.get 답의 공간 하나(규약 §2.4). 이 컨트롤러는 id만 쓴다.</summary>
public sealed record VishamosSpace(string Id);

/// <summary>characters.get 답의 구성 하나(규약 §2.3). Actions는 그 구성에서 action_keys에 쓸 수 있는 (레이어, 상태).</summary>
public sealed record VishamosCharacterSet(int Set, string Name, IReadOnlyList<(string Layer, string State)> Actions);

/// <summary>Vishamos characters.get 답의 캐릭터 하나(규약 §2.3). 이 컨트롤러는 id·mode·outfits·sets를 쓴다. IsGame은 mode가 "game"인지, IsTracking은 "tracking"인지(둘 다 아니면 모르는 모드).</summary>
public sealed record VishamosCharacter(string Id, bool IsGame, IReadOnlyList<string> Outfits, IReadOnlyList<VishamosCharacterSet>? Sets = null, bool IsTracking = false);

/// <summary>chzzk.chat의 data.</summary>
public sealed record ChzzkChat(
    string Nickname,
    string Role,
    string Content,
    IReadOnlyDictionary<string, string> Emojis,
    DateTimeOffset Time)
{
    /// <summary>표시용 역할 이름. 일반 시청자는 빈 문자열.</summary>
    public string RoleLabel => Role switch
    {
        "streamer" => "스트리머",
        "streaming_channel_manager" => "채널 관리자",
        "streaming_chat_manager" => "채팅 관리자",
        _ => "",
    };

    /// <summary>{:코드:} 이모지를 :코드: 로 바꾼 표시용 내용. (이미지 표시는 나중 단계)</summary>
    public string DisplayContent => Content.Replace("{:", ":").Replace(":}", ":");
}

/// <summary>서버 JSON 메시지 해석. 모르는 type·키는 무시한다.</summary>
public static class MessageParser
{
    public static string RegisterJson(int signature) =>
        $$"""{"to":0,"from":{{signature}},"type":"client.register","data":""}""";

    /// <summary>서버 설정 키(규약 §10). 지금 다루는 서버 설정은 이것 하나다.</summary>
    public const string ShutdownMinutesKey = "ControllerShutdownMinutes";

    /// <summary>서버 종료 명령(규약 §10).</summary>
    public static string ServerShutdownJson(int signature) =>
        $$"""{"to":0,"from":{{signature}},"type":"server.shutdown","data":""}""";

    /// <summary>서버 설정 요청(규약 §10, to 0).</summary>
    public static string ConfigGetJson(int signature) =>
        $$"""{"to":0,"from":{{signature}},"type":"config.get","data":""}""";

    /// <summary>서버 자동 종료 시간 바꾸기(규약 §10, to 0).</summary>
    public static string ConfigSetJson(int signature, int minutes) =>
        $$$"""{"to":0,"from":{{{signature}}},"type":"config.set","data":{"{{{ShutdownMinutesKey}}}":{{{minutes}}}}}""";

    /// <summary>화면 감지 상태(규약 §5f, 41 → 11). value가 null이면 선택 없음(명세 08 §5.7)</summary>
    public static string DetectStateJson(int signature, int to, string group, string? value)
    {
        var data = new System.Text.Json.Nodes.JsonObject { ["group"] = group, ["value"] = value };
        var msg = new System.Text.Json.Nodes.JsonObject { ["to"] = to, ["from"] = signature, ["type"] = "detect.state", ["data"] = data };
        return msg.ToJsonString();
    }

    /// <summary>기기에 설정 요청(규약 §5b, 41 → 기기).</summary>
    public static string DeviceConfigGetJson(int signature, int to) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"config.get","data":""}""";

    /// <summary>기기 설정 바꾸기(규약 §5b). dataJson은 바꿀 키만 담은 JSON 객체 문자열.</summary>
    public static string DeviceConfigSetJson(int signature, int to, string dataJson) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"config.set","data":{{dataJson}}}""";

    /// <summary>Vishamos에 캐릭터 목록 요청(Vishamos 규약 §2.3, 41 → 기기).</summary>
    public static string CharactersGetJson(int signature, int to) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"characters.get","data":""}""";

    /// <summary>Vishamos에 공간 목록 요청(Vishamos 규약 §2.4, 41 → 기기).</summary>
    public static string SpacesGetJson(int signature, int to) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"spaces.get","data":""}""";

    /// <summary>spaces.get 답(Vishamos 규약 §2.4). id가 문자열이 아닌 항목은 버린다. spaces가 배열이 아니면 null.</summary>
    public static IReadOnlyList<VishamosSpace>? ParseSpaces(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("spaces", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<VishamosSpace>();
        foreach (var s in arr.EnumerateArray())
            if (s.ValueKind == JsonValueKind.Object && GetString(s, "id") is { Length: > 0 } id) list.Add(new VishamosSpace(id));
        return list;
    }

    /// <summary>characters.get 답(Vishamos 규약 §2.3). id가 문자열이 아닌 항목은 버리고, outfits의 문자열이 아닌 값은 뺀다. characters가 배열이 아니면 null.</summary>
    public static IReadOnlyList<VishamosCharacter>? ParseCharacters(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("characters", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<VishamosCharacter>();
        foreach (var c in arr.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
                || id.GetString() is not { Length: > 0 } idText) continue;
            var isGame = c.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String && mode.GetString() == "game";
            var outfits = new List<string>();
            if (c.TryGetProperty("outfits", out var o) && o.ValueKind == JsonValueKind.Array)
                foreach (var item in o.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name) outfits.Add(name);
            var isTracking = mode.ValueKind == JsonValueKind.String && mode.GetString() == "tracking";
            list.Add(new VishamosCharacter(idText, isGame, outfits, ParseSets(c), isTracking));
        }
        return list;
    }

    /// <summary>캐릭터의 sets. set이 0 이상 정수가 아닌 항목은 버리고, actions에서 레이어·상태가 문자열이 아닌 항목은 뺀다.</summary>
    static List<VishamosCharacterSet> ParseSets(JsonElement character)
    {
        var sets = new List<VishamosCharacterSet>();
        if (!character.TryGetProperty("sets", out var arr) || arr.ValueKind != JsonValueKind.Array) return sets;
        foreach (var s in arr.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("set", out var no) || no.ValueKind != JsonValueKind.Number
                || !no.TryGetInt32(out var setNo) || setNo < 0) continue;
            var actions = new List<(string, string)>();
            if (s.TryGetProperty("actions", out var acts) && acts.ValueKind == JsonValueKind.Array)
                foreach (var a in acts.EnumerateArray())
                    if (GetString(a, "layer") is { Length: > 0 } layer && GetString(a, "state") is { Length: > 0 } state) actions.Add((layer, state));
            sets.Add(new VishamosCharacterSet(setNo, GetString(s, "name"), actions));
        }
        return sets;
    }

    /// <summary>Vishamos 설정 키(Vishamos 규약 §2).</summary>
    public const string ReconnectSecKey = "reconnect_sec";
    public const string RegisterTimeoutSecKey = "register_timeout_sec";
    public const string RootLockedKey = "root_locked";
    public const string RecenterKey = "recenter";
    public const string BodyStatsKey = "body_stats";

    /// <summary>Body 수신 통계 로그 줄의 머리(Vishamos 규약 §3.1). 이 줄은 로그 탭에 넣지 않는다.</summary>
    public const string BodyStatsPrefix = "[Body 통계]";

    /// <summary>Vishamos의 config.get 답(from 11). 키가 없거나 형식이 틀리면 null(그 칸은 비활성).</summary>
    public static VishamosConfig ParseVishamosConfig(JsonElement data)
    {
        double? Number(string key) =>
            data.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
        bool? Flag(string key) =>
            data.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        var gamePresent = data.TryGetProperty("game", out var game) && game.ValueKind is JsonValueKind.String or JsonValueKind.Null;
        var keysPresent = data.TryGetProperty("action_keys", out var action) & data.TryGetProperty("set_keys", out var set)
            & data.TryGetProperty("move_keys", out var move);

        return new VishamosConfig(
            Number(ReconnectSecKey),
            Number(RegisterTimeoutSecKey),
            data.TryGetProperty(RootLockedKey, out _),
            Flag(RootLockedKey),
            Flag(BodyStatsKey),
            GetString(data, "character") is { Length: > 0 } character ? character : null,
            gamePresent,
            gamePresent && game.ValueKind == JsonValueKind.String ? game.GetString() : null,
            keysPresent,
            keysPresent ? KeyLists.Parse(action, set, move) : null,
            GetString(data, "outfit") is { Length: > 0 } outfit ? outfit : null,
            GetString(data, "space") is { Length: > 0 } space ? space : null,
            ParseSpacePose(data));
    }

    /// <summary>space_pose 객체. x·y·z·yaw 네 값이 모두 숫자가 아니면 null(위치 칸 비활성, 명세 12 §2.7)</summary>
    static VishamosSpacePose? ParseSpacePose(JsonElement data)
    {
        if (!data.TryGetProperty("space_pose", out var p) || p.ValueKind != JsonValueKind.Object) return null;
        double? N(string key) => p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
        return N("x") is { } x && N("y") is { } y && N("z") is { } z && N("yaw") is { } yaw ? new VishamosSpacePose(x, y, z, yaw) : null;
    }

    /// <summary>
    /// client.list·client.status의 연결 하나(규약 §5d). signature·index가 정수가 아니거나 state가 세 값 밖이면 null(그 항목만 버림, 명세 01 §3.8).
    /// </summary>
    public static DeviceConn? ParseDeviceConn(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        if (!item.TryGetProperty("signature", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt32(out var signature)) return null;
        if (!item.TryGetProperty("index", out var i) || i.ValueKind != JsonValueKind.Number || !i.TryGetInt32(out var index)) return null;
        var state = GetString(item, "state") switch
        {
            "connected" => DeviceLinkState.Connected,
            "delay" => DeviceLinkState.Delay,
            "disconnected" => DeviceLinkState.Disconnected,
            _ => (DeviceLinkState?)null,
        };
        return state is DeviceLinkState st ? new DeviceConn(signature, index, st) : null;
    }

    /// <summary>client.list의 data. clients가 배열이 아니면 null(메시지를 버림). 항목 하나가 잘못됐거나 disconnected면 그 항목만 뺀다.</summary>
    public static List<DeviceConn>? ParseClientList(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("clients", out var clients) || clients.ValueKind != JsonValueKind.Array) return null;
        var list = new List<DeviceConn>();
        foreach (var item in clients.EnumerateArray())
            if (ParseDeviceConn(item) is { State: not DeviceLinkState.Disconnected } conn) list.Add(conn);
        return list;
    }

    public static ChzzkState ParseState(string? value) => value switch
    {
        "disabled" => ChzzkState.Disabled,
        "connected" => ChzzkState.Connected,
        "disconnected" => ChzzkState.Disconnected,
        "auth_required" => ChzzkState.AuthRequired,
        _ => ChzzkState.Unknown,
    };

    /// <summary>ParseState의 반대. 로그에 규약 값 그대로 남길 때 쓴다. Unknown은 규약 값이 없어 "unknown".</summary>
    public static string StateValue(ChzzkState state) => state switch
    {
        ChzzkState.Disabled => "disabled",
        ChzzkState.Connected => "connected",
        ChzzkState.Disconnected => "disconnected",
        ChzzkState.AuthRequired => "auth_required",
        _ => "unknown",
    };

    public static ChzzkChat ParseChat(JsonElement data)
    {
        var emojis = new Dictionary<string, string>();
        if (data.TryGetProperty("emojis", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String)
                    emojis[p.Name] = p.Value.GetString()!;
        }

        return new ChzzkChat(
            GetString(data, "nickname"),
            GetString(data, "role"),
            GetString(data, "content"),
            emojis,
            ParseTime(data));
    }

    const int MaxLogMessage = 200;
    static readonly Regex Ipv4 = new(@"\d{1,3}(?:\.\d{1,3}){3}", RegexOptions.Compiled);

    /// <summary>1분 통계 로그(OBS_INPUT_COUNT, CHZZK_CHAT_COUNT)인지. 로그 탭에 넣지 않는다(명세 03 §4)</summary>
    public static bool IsStatsLog(JsonElement data) => GetString(data, "code") is "OBS_INPUT_COUNT" or "CHZZK_CHAT_COUNT";

    /// <summary>서버 로그 해석. message의 IPv4 모양은 가리고(방송 화면 노출) 200자에서 자른다(명세 03 §5.2·§5.3).</summary>
    public static ServerLog ParseServerLog(JsonElement data)
    {
        var level = ParseLevel(data);
        return new ServerLog(level, $"[{LevelLabel(level)}] {GetString(data, "code")} {SanitizeMessage(data)}", ParseTime(data));
    }

    /// <summary>기기(Vishamos) 로그 해석(규약 §5b, code 없음). message는 서버 로그와 같이 가리고 자른다(명세 07 §3.1).</summary>
    public static DeviceLog ParseDeviceLog(JsonElement data) =>
        new(ParseLevel(data), SanitizeMessage(data), ParseTime(data));

    static LogLevel ParseLevel(JsonElement data) => GetString(data, "level") switch
    {
        "error" => LogLevel.Error,
        "warn" => LogLevel.Warn,
        _ => LogLevel.Info,
    };

    public static string LevelLabel(LogLevel level) => level switch { LogLevel.Error => "에러", LogLevel.Warn => "경고", _ => "정보" };

    static string SanitizeMessage(JsonElement data)
    {
        var message = Ipv4.Replace(GetString(data, "message"), "*.*.*.*")
            .Replace('\r', ' ').Replace('\n', ' ');
        return message.Length > MaxLogMessage ? message[..MaxLogMessage] : message;
    }

    // DateTimeOffset이 표현할 수 있는 Unix ms 범위(0001-01-01 ∼ 9999-12-31). 밖이면 FromUnixTimeMilliseconds가 예외를 던진다
    const long MinUnixMs = -62_135_596_800_000;
    const long MaxUnixMs = 253_402_300_799_999;

    /// <summary>data의 time(Unix ms). 없거나 정수가 아니거나 범위 밖이면 받은 시각. 잘못된 값으로 수신 루프가 끊기지 않게 한다(security 2026-11-30).</summary>
    static DateTimeOffset ParseTime(JsonElement data) =>
        data.TryGetProperty("time", out var t) && t.TryGetInt64(out var ms) && ms is >= MinUnixMs and <= MaxUnixMs
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime()
            : DateTimeOffset.Now;

    const string AuthHost = "naver.com";
    const int AuthUrlMaxLength = 2048;

    /// <summary>
    /// 치지직 인증 URL 검사(명세 03 §6.3): https이고 호스트가 naver.com 또는 *.naver.com일 때만 true.
    /// 열 때는 원래 문자열이 아니라 해석한 uri(AbsoluteUri)를 쓴다.
    /// </summary>
    public static bool TryParseAuthUrl(string text, out Uri uri)
    {
        // 길이 상한, 기본 포트(443)만, userinfo(user@host) 거부
        if (text.Length <= AuthUrlMaxLength
            && Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
            && u.IsDefaultPort && string.IsNullOrEmpty(u.UserInfo)
            && (u.Host.Equals(AuthHost, StringComparison.OrdinalIgnoreCase)
                || u.Host.EndsWith("." + AuthHost, StringComparison.OrdinalIgnoreCase)))
        {
            uri = u;
            return true;
        }
        uri = null!;
        return false;
    }

    public static string GetString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()!
            : "";
}
