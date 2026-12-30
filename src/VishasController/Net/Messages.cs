using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>youtube.status의 state(로그인 상태). docs/protocol/README.md §5g.</summary>
public enum YoutubeState
{
    Unknown,       // 아직 받지 못함(서버 미연결 포함) 또는 모르는 값
    Disabled,      // 서버가 유튜브 연동을 하지 않는 중. 서버를 다시 켜야 바뀐다
    Connected,     // 로그인되어 있음. 방송 중인지는 broadcast.status로 본다
    AuthRequired,  // 토큰이 없거나 거부됨. 다시 로그인해야 한다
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
/// Character는 character 키가 문자열일 때만 값. Motion은 motion 키가 tracking·animator일 때만 값(캐릭터가 있을 때만 옴). 답에 든 game·키 목록은 쓰지 않는다(키는 프리셋이 기준, 명세 11 §1.7).
/// WeaponPresent·SubWeaponPresent는 weapon·sub_weapon 키가 문자열이나 null로 있었는지(없으면 목록에서 강조하지 않음). 있고 값이 null이면 맨손·없음(명세 11 §1.4a). 답의 무기는 목록 강조에만 쓴다.
/// </remarks>
public sealed record VishamosConfig(double? ReconnectSec, double? RegisterTimeoutSec, bool RootLockedPresent, bool? RootLocked, bool? BodyStats, bool? FrameStats, bool? FaceRecord,
    string? Character = null, string? Outfit = null, string? Space = null, VishamosSpacePose? SpacePose = null, string? Motion = null,
    bool WeaponPresent = false, string? Weapon = null, bool SubWeaponPresent = false, string? SubWeapon = null,
    IReadOnlyDictionary<string, SpaceFace>? SpaceFaces = null,
    bool SpaceObjectsPresent = false,    // space_objects 키가 있었는지. 없으면 투명 공간(명세 12 §5.0b)
    string? Version = null,              // Vishamos 버전 글자(명세 15 §4.7a). 옛 빌드는 키가 없어 null
    IReadOnlyDictionary<string, string>? Transition = null,    // 전환 연출(종류 → id, 형식이 맞는 종류만). transition 객체가 없으면 null(명세 07 §1.8)
    IReadOnlyList<VishamosFrontObject>? FrontObjects = null);  // UI 오브젝트(uid 자연 순서). front_objects 객체가 없으면 기능이 없는 Vishamos(명세 18 §1.4)

/// <summary>config.get 답의 front_objects 항목 하나(규약 §2.11, 명세 18의 "UI 오브젝트")</summary>
public sealed record VishamosFrontObject(string Uid, string Preset, bool On = true, string? Image = null,
    double X = 0, double Y = 0, double Rz = 0, double Size = 0.3, int Order = 0)
{
    public const int MaxCount = 16;

    /// <summary>"<종류 id> <번호>". 번호는 목록 순서에서 같은 종류 안의 차례(명세 18 §1.3). 탭과 덱이 함께 쓴다</summary>
    public static IReadOnlyList<string> Names(IReadOnlyList<VishamosFrontObject> list) =>
        list.Select((o, i) => $"{o.Preset} {list.Take(i + 1).Count(x => x.Preset == o.Preset)}").ToList();

    /// <summary>config.set으로 보낼 JSON. 바뀐 값만 담고, values가 null이면 지운다(명세 18 §1.5)</summary>
    public static string SetJson(string uid, JsonObject? values) =>
        new JsonObject { ["front_objects"] = new JsonObject { [uid] = values } }.ToJsonString();

    /// <summary>uid의 자연 순서(f2 &lt; f10): 숫자가 이어진 부분은 수로 견준다</summary>
    public static int CompareUid(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0');
                var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : na.SequenceCompareTo(nb);
                if (c != 0) return c;
            }
            else
            {
                if (a[i] != b[j]) return a[i].CompareTo(b[j]);
                i++;
                j++;
            }
        }
        var rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }
}

/// <summary>
/// 바디 config.get 답(Body 규약 §6.2). 키가 없거나 형식이 틀리면 null(그 칸은 비활성, 명세 05 §6.2).
/// 카메라 값은 컨트롤러가 쓰지 않아 읽지 않는다.
/// </summary>
public sealed record BodyConfig(double? ReconnectSec, double? RegisterTimeoutSec, double? DisconnectPauseMin, double? SeatRadiusM,
    bool? TrackingEnabled, bool? RootCalibrate);

/// <summary>config.get 답의 space_pose(규약 §2): 지금 공간 안 캐릭터 위치(미터)와 Y축 회전(도). 네 값이 모두 숫자일 때만 만든다.</summary>
public sealed record VishamosSpacePose(double X, double Y, double Z, double Yaw);

/// <summary>spaces.get 답의 공간 하나(규약 §2.4). Faces는 컨트롤러에서 수정할 수 있는 면 id(비면 수정할 수 없는 공간), Interactables는 공간에 붙박인 상호작용 오브젝트</summary>
public sealed record VishamosSpace(string Id, IReadOnlyList<string>? Faces = null, IReadOnlyList<VishamosInteractable>? Interactables = null)
{
    public bool Editable => Faces is { Count: > 0 };
}

/// <summary>공간에 붙박인 오브젝트 하나(규약 §2.4·§2.9). Uid는 `@`로 시작한다. Triggers는 type이 trigger인 상호작용 id</summary>
public sealed record VishamosInteractable(string Uid, IReadOnlyList<string> Triggers);

/// <summary>space_objects.get 답의 소품 종류 하나(규약 §2.8). Image는 그림을 고를 수 있는지, Triggers는 type이 trigger인 상호작용 id(§2.9)</summary>
public sealed record VishamosObjectKind(string Id, bool Image, IReadOnlyList<string>? Triggers = null);

/// <summary>
/// characters.get 답의 구성(무기) 하나(규약 §2.3). Actions는 그 구성에서 action_keys에 쓸 수 있는 (레이어, 상태)이고 actions.get으로 따로 받는다(받기 전에는 빈 목록).
/// Weapon은 weapon 키에 넣을 값(null은 맨손), Slot은 main·sub·both(그 밖은 ""), AllowSub는 주무기로 들 때 보조무기를 함께 들 수 있는지.
/// </summary>
public sealed record VishamosCharacterSet(int Set, string Name, IReadOnlyList<(string Layer, string State)> Actions,
    string? Weapon = null, string Slot = "", bool AllowSub = true);

/// <summary>Vishamos characters.get 답의 캐릭터 하나(규약 §2.3). 이 컨트롤러는 id·motions·outfits·sets·eyes를 쓴다. Eyes는 캐릭터마다 하나이고 모든 의상이 같이 쓰는 눈 텍스처 id(없으면 빈 목록). Motions는 지원하는 움직임(트래킹 먼저). 비었으면 모르는 것으로 보고 둘 다 지원한다고 본다.</summary>
public sealed record VishamosCharacter(string Id, IReadOnlyList<string> Motions, IReadOnlyList<string> Outfits, IReadOnlyList<VishamosCharacterSet>? Sets = null, IReadOnlyList<string>? Eyes = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? ColorItems = null)
{
    /// <summary>동작 이름(actions.get)을 아직 다 받지 않았다. 이때 동작·포즈는 "목록에 없음"으로 판정하지 않는다(명세 10 §1.5d-2)</summary>
    public bool ActionsPending { get; init; }

    public bool Supports(string motion) => Motions.Count == 0 || Motions.Contains(motion);

    const string PoseLayer = "UpperPose";   // 팔 포즈 레이어. 동작으로는 재생되지 않는다(명세 11 §2.26)

    /// <summary>모든 무기의 (레이어, 상태)를 중복 없이(목록 순서, 명세 11 §2.5). 포즈 레이어는 뺀다(§2.26)</summary>
    public IEnumerable<(string Layer, string State)> AllActions() => (Sets ?? []).SelectMany(s => s.Actions).Where(a => a.Layer != PoseLayer).Distinct();

    /// <summary>무기 키에서 고를 수 있는 포즈 이름: 모든 무기의 포즈 레이어 상태, Empty 제외, 중복 없이(목록 순서, 명세 11 §2.24)</summary>
    public IEnumerable<string> Poses() =>
        (Sets ?? []).SelectMany(s => s.Actions).Where(a => a.Layer == PoseLayer && a.State != "Empty").Select(a => a.State).Distinct();

    /// <summary>그 의상의 색 항목 이름(받은 순서, 명세 13 §1.2b). 목록을 못 받았거나 의상이 없으면 빈 목록</summary>
    public IReadOnlyList<string> ColorItemsOf(string outfit) => ColorItems != null && ColorItems.TryGetValue(outfit, out var items) ? items : [];
}

/// <summary>움직임 값(규약 §2 motion)과 "쓰는 움직임" 계산(명세 10 §1.3b). 보내기·키 편집·키 저장이 모두 Effective를 쓴다.</summary>
public static class VishamosMotion
{
    public const string Tracking = "tracking";
    public const string Animator = "animator";

    /// <summary>값이 없거나 틀리면 트래킹</summary>
    public static string Normalize(string? motion) => motion == Animator ? Animator : Tracking;

    /// <summary>쓰는 움직임: 저장값을 체형이 지원하지 않으면 지원하는 쪽, 체형 목록을 모르면(null) 저장값</summary>
    public static string Effective(string? stored, VishamosCharacter? character)
    {
        var motion = Normalize(stored);
        return character == null || character.Supports(motion) ? motion : character.Motions[0];
    }

    public static string Label(string motion) => motion == Animator ? "애니메이터" : "트래킹";
}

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

    /// <summary>{:코드:} 이모지를 :코드: 로 바꾼 표시용 내용(풍선·툴팁, 그림이 없을 때)</summary>
    public string DisplayContent => Content.Replace("{:", ":").Replace(":}", ":");
}

/// <summary>broadcast.status의 chzzk.state(규약 §5g). 모르는 값·조회 실패는 Unknown</summary>
public enum BroadcastLive { Unknown, Live, Off }

/// <summary>치지직 카테고리 {type, id, name}(규약 §5g). type은 GAME·SPORTS·ETC. settings.json에도 이 모양으로 저장한다(명세 14 §2.4b)</summary>
public sealed record BroadcastCategory(string Type, string Id, string Name);

/// <summary>broadcast.status의 chzzk(규약 §5g). Title null = 모름. CategoryKnown이 false면 모름, true인데 Category null이면 "없음"</summary>
public sealed record ChzzkBroadcast(BroadcastLive State, int? Viewers, string? Title, bool CategoryKnown, BroadcastCategory? Category);

/// <summary>broadcast.status의 youtube(규약 §5g). 카테고리는 없다. Title null = 방송이 꺼져 있거나 모름</summary>
public sealed record YoutubeBroadcast(BroadcastLive State, int? Viewers, string? Title);

/// <summary>broadcast.status 전체. Youtube null = youtube 키가 없음(연동 안 됨, 명세 14 §2.1)</summary>
public sealed record BroadcastStatus(ChzzkBroadcast Chzzk, YoutubeBroadcast? Youtube);

/// <summary>broadcast.apply.result의 플랫폼 하나(규약 §5g). Pending = 유튜브가 꺼져 있어 서버가 제목을 보관함(치지직에는 없음). Code는 실패 코드(짧은 코드만, 원문은 받지 않는다)</summary>
public sealed record BroadcastApplyResult(bool Ok, string Code, bool Pending = false);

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

    /// <summary>감지 키 누름·뗌(Vishamos 규약 §2.6, 41 → 11, 답 없음). keycode는 키 구분에 쓰지 않아 0(명세 08 §6.1)</summary>
    public static string InputKeyJson(int signature, int to, bool down, int rawcode)
    {
        var data = new System.Text.Json.Nodes.JsonObject { ["state"] = down ? "down" : "up", ["keycode"] = 0, ["rawcode"] = rawcode };
        var msg = new System.Text.Json.Nodes.JsonObject { ["to"] = to, ["from"] = signature, ["type"] = "obs.input.key", ["data"] = data };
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

    /// <summary>Vishamos에 무기 하나의 동작 목록 요청(Vishamos 규약 §2.3, 41 → 기기).</summary>
    public static string ActionsGetJson(int signature, int to, string character, int set)
    {
        var data = new System.Text.Json.Nodes.JsonObject { ["character"] = character, ["set"] = set };
        var msg = new System.Text.Json.Nodes.JsonObject { ["to"] = to, ["from"] = signature, ["type"] = "actions.get", ["data"] = data };
        return msg.ToJsonString();
    }

    /// <summary>actions.get 답. character·set은 요청과 짝을 맞추는 값이고, 레이어·상태가 문자열이 아닌 항목은 뺀다. 형식이 다르면 null.</summary>
    public static (string Character, int Set, IReadOnlyList<(string Layer, string State)> Actions)? ParseActions(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || GetString(data, "character") is not { Length: > 0 } character
            || !data.TryGetProperty("set", out var no) || no.ValueKind != JsonValueKind.Number || !no.TryGetInt32(out var set)
            || !data.TryGetProperty("actions", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var actions = new List<(string, string)>();
        foreach (var a in arr.EnumerateArray())
            if (GetString(a, "layer") is { Length: > 0 } layer && GetString(a, "state") is { Length: > 0 } state) actions.Add((layer, state));
        return (character, set, actions);
    }

    /// <summary>Vishamos에 공간 목록 요청(Vishamos 규약 §2.4, 41 → 기기).</summary>
    public static string SpacesGetJson(int signature, int to) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"spaces.get","data":""}""";

    /// <summary>spaces.get 답(Vishamos 규약 §2.4). id가 문자열이 아닌 항목은 버린다. spaces가 배열이 아니면 null.</summary>
    public static IReadOnlyList<VishamosSpace>? ParseSpaces(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("spaces", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<VishamosSpace>();
        foreach (var s in arr.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || GetString(s, "id") is not { Length: > 0 } id) continue;
            var faces = new List<string>();
            if (s.TryGetProperty("faces", out var fa) && fa.ValueKind == JsonValueKind.Array)
                foreach (var item in fa.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } face && !faces.Contains(face)) faces.Add(face);
            var interactables = new List<VishamosInteractable>();
            if (s.TryGetProperty("interactables", out var ia) && ia.ValueKind == JsonValueKind.Array)
                foreach (var item in ia.EnumerateArray())
                    if (GetString(item, "uid") is { Length: > 0 } uid) interactables.Add(new VishamosInteractable(uid, ParseTriggers(item)));
            list.Add(new VishamosSpace(id, faces, interactables));
        }
        return list;
    }

    /// <summary>owner의 interactions에서 type이 trigger인 것의 id(규약 §2.9). 키가 없거나 형식이 다르면 빈 목록</summary>
    static List<string> ParseTriggers(JsonElement owner)
    {
        var ids = new List<string>();
        if (owner.TryGetProperty("interactions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray())
                if (GetString(item, "type") == "trigger" && GetString(item, "id") is { Length: > 0 } id && !ids.Contains(id)) ids.Add(id);
        return ids;
    }

    /// <summary>Vishamos에 배경 그림 목록 요청(Vishamos 규약 §2.7, 41 → 기기).</summary>
    public static string SpaceImagesGetJson(int signature, int to) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"space_images.get","data":""}""";

    /// <summary>space_images.get 답(Vishamos 규약 §2.7). 문자열이 아닌 항목은 버린다. images가 배열이 아니면 null.</summary>
    public static IReadOnlyList<string>? ParseSpaceImages(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("images", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name) list.Add(name);
        return list;
    }

    /// <summary>Vishamos에 소품 종류 목록 요청(Vishamos 규약 §2.8, 41 → 기기).</summary>
    public static string SpaceObjectsGetJson(int signature, int to) =>
        $$"""{"to":{{to}},"from":{{signature}},"type":"space_objects.get","data":""}""";

    /// <summary>space_objects.get 답(Vishamos 규약 §2.8). id가 문자열이 아닌 항목은 버린다. objects가 배열이 아니면 null.</summary>
    public static IReadOnlyList<VishamosObjectKind>? ParseSpaceObjects(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("objects", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<VishamosObjectKind>();
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object && GetString(item, "id") is { Length: > 0 } id && !list.Any(k => k.Id == id))
                list.Add(new VishamosObjectKind(id, item.TryGetProperty("image", out var im) && im.ValueKind == JsonValueKind.True, ParseTriggers(item)));
        return list;
    }

    /// <summary>config.get 답의 space_faces(규약 §2.7). 없는 값은 기본값, 객체가 아닌 면은 버린다. 키가 없으면 null(수정할 수 없는 공간)</summary>
    static IReadOnlyDictionary<string, SpaceFace>? ParseSpaceFaces(JsonElement data)
    {
        if (!data.TryGetProperty("space_faces", out var faces) || faces.ValueKind != JsonValueKind.Object) return null;
        var result = new Dictionary<string, SpaceFace>();
        foreach (var entry in faces.EnumerateObject())
        {
            var v = entry.Value;
            if (v.ValueKind != JsonValueKind.Object) continue;
            double N(string key, double fallback) => v.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out var d) ? d : fallback;
            var face = new SpaceFace
            {
                On = !(v.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False),
                Image = v.TryGetProperty("image", out var im) && im.ValueKind == JsonValueKind.String ? im.GetString() : null,
                X = N("x", 0), Y = N("y", 0), Z = N("z", 0), Size = N("size", 10),
                RepeatX = (int)Math.Round(Math.Clamp(N("repeat_x", 1), 1, SpaceFace.RepeatMax)),
                RepeatY = (int)Math.Round(Math.Clamp(N("repeat_y", 1), 1, SpaceFace.RepeatMax)),
            };
            face.Normalize();
            result[entry.Name] = face;
        }
        return result;
    }

    /// <summary>characters.get 답(Vishamos 규약 §2.3). id가 문자열이 아닌 항목은 버리고, outfits·eyes의 문자열이 아닌 값은 뺀다. characters가 배열이 아니면 null.</summary>
    public static IReadOnlyList<VishamosCharacter>? ParseCharacters(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("characters", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<VishamosCharacter>();
        foreach (var c in arr.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
                || id.GetString() is not { Length: > 0 } idText) continue;
            var outfits = new List<string>();
            if (c.TryGetProperty("outfits", out var o) && o.ValueKind == JsonValueKind.Array)
                foreach (var item in o.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name) outfits.Add(name);
            var eyes = new List<string>();
            if (c.TryGetProperty("eyes", out var ey) && ey.ValueKind == JsonValueKind.Array)
                foreach (var item in ey.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } eye) eyes.Add(eye);
            var colorItems = new Dictionary<string, IReadOnlyList<string>>();
            if (c.TryGetProperty("colors", out var co) && co.ValueKind == JsonValueKind.Object)
                foreach (var entry in co.EnumerateObject())
                {
                    var names = new List<string>();
                    if (entry.Value.ValueKind == JsonValueKind.Array)
                        foreach (var item in entry.Value.EnumerateArray())
                            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } itemName && !names.Contains(itemName)) names.Add(itemName);
                    colorItems[entry.Name] = names;
                }
            var motions = new List<string>();   // 트래킹 먼저(규약 순서와 관계없이)
            if (c.TryGetProperty("motions", out var m) && m.ValueKind == JsonValueKind.Array)
            {
                var names = m.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToList();
                if (names.Contains(VishamosMotion.Tracking)) motions.Add(VishamosMotion.Tracking);
                if (names.Contains(VishamosMotion.Animator)) motions.Add(VishamosMotion.Animator);
            }
            list.Add(new VishamosCharacter(idText, motions, outfits, ParseSets(c), eyes, colorItems));
        }
        return list;
    }

    /// <summary>캐릭터의 sets. set이 0 이상 정수가 아닌 항목은 버린다. 동작 이름은 여기 없다(actions.get).</summary>
    static List<VishamosCharacterSet> ParseSets(JsonElement character)
    {
        var sets = new List<VishamosCharacterSet>();
        if (!character.TryGetProperty("sets", out var arr) || arr.ValueKind != JsonValueKind.Array) return sets;
        foreach (var s in arr.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("set", out var no) || no.ValueKind != JsonValueKind.Number
                || !no.TryGetInt32(out var setNo) || setNo < 0) continue;
            var weapon = s.TryGetProperty("weapon", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
            var allowSub = !(s.TryGetProperty("allow_sub", out var allow) && allow.ValueKind == JsonValueKind.False);
            sets.Add(new VishamosCharacterSet(setNo, GetString(s, "name"), [], weapon, GetString(s, "slot"), allowSub));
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

    public const string FrameStatsKey = "frame_stats";

    /// <summary>프레임 통계 로그 줄의 머리(명세 07 §3.2a). 이 줄은 로그 탭에 넣지 않는다.</summary>
    public const string FrameStatsPrefix = "[프레임 통계]";

    public const string FaceRecordKey = "face_record";

    /// <summary>Face 기록 로그 줄의 머리(Vishamos 규약 §3.3). 경고가 오면 config.get을 다시 보낸다(명세 07 §1.6b).</summary>
    public const string FaceRecordPrefix = "[Face 기록]";

    /// <summary>전환 연출 키와 종류(Vishamos 규약 §2.12).</summary>
    public const string TransitionKey = "transition";
    public const string TransitionSpace = "space";
    public const string TransitionCharacter = "character";
    public const string TransitionObject = "object";
    public const string TransitionWeapon = "weapon";

    /// <summary>Vishamos의 config.get 답(from 11). 키가 없거나 형식이 틀리면 null(그 칸은 비활성).</summary>
    public static VishamosConfig ParseVishamosConfig(JsonElement data)
    {
        double? Number(string key) =>
            data.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
        bool? Flag(string key) =>
            data.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        return new VishamosConfig(
            Number(ReconnectSecKey),
            Number(RegisterTimeoutSecKey),
            data.TryGetProperty(RootLockedKey, out _),
            Flag(RootLockedKey),
            Flag(BodyStatsKey),
            Flag(FrameStatsKey),
            Flag(FaceRecordKey),
            GetString(data, "character") is { Length: > 0 } character ? character : null,
            GetString(data, "outfit") is { Length: > 0 } outfit ? outfit : null,
            GetString(data, "space") is { Length: > 0 } space ? space : null,
            ParseSpacePose(data),
            GetString(data, "motion") is var motion && motion is VishamosMotion.Tracking or VishamosMotion.Animator ? motion : null,
            WeaponKey(data, "weapon", out var weapon), weapon,
            WeaponKey(data, "sub_weapon", out var subWeapon), subWeapon,
            ParseSpaceFaces(data),
            data.TryGetProperty("space_objects", out var objects) && objects.ValueKind == JsonValueKind.Object,
            GetString(data, "version") is { Length: > 0 } version ? version : null,
            ParseTransition(data),
            ParseFrontObjects(data));
    }

    /// <summary>front_objects가 객체가 아니면 null. 객체가 아니거나 preset이 문자열이 아닌 항목은 버리고, 없거나 형식이 틀린 값은 규약 기본값(명세 18 §1.4)</summary>
    static IReadOnlyList<VishamosFrontObject>? ParseFrontObjects(JsonElement data)
    {
        if (!data.TryGetProperty("front_objects", out var objects) || objects.ValueKind != JsonValueKind.Object) return null;
        var list = new List<VishamosFrontObject>();
        foreach (var entry in objects.EnumerateObject())
        {
            var v = entry.Value;
            if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("preset", out var preset) || preset.ValueKind != JsonValueKind.String) continue;
            double N(string key, double fallback) => v.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out var d) ? d : fallback;
            list.Add(new VishamosFrontObject(entry.Name, preset.GetString()!,
                !(v.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False),
                v.TryGetProperty("image", out var im) && im.ValueKind == JsonValueKind.String ? im.GetString() : null,
                N("x", 0), N("y", 0), N("rz", 0), N("size", 0.3),
                (int)Math.Round(Math.Clamp(N("order", 0), 0, 99))));
        }
        list.Sort((a, b) => VishamosFrontObject.CompareUid(a.Uid, b.Uid));
        return list;
    }

    static Dictionary<string, string>? ParseTransition(JsonElement data)
    {
        if (!data.TryGetProperty(TransitionKey, out var t) || t.ValueKind != JsonValueKind.Object) return null;
        var result = new Dictionary<string, string>();
        foreach (var kind in new[] { TransitionSpace, TransitionCharacter, TransitionObject, TransitionWeapon })
            if (GetString(t, kind) is { Length: > 0 } id) result[kind] = id;
        return result;
    }

    /// <summary>바디 설정 키(Body 규약 §6.2). 재접속 간격·등록 대기는 비샤모스와 같은 키 이름이다.</summary>
    public const string DisconnectPauseMinKey = "disconnect_pause_min";
    public const string SeatRadiusMKey = "seat_radius_m";
    public const string TrackingEnabledKey = "tracking_enabled";
    public const string RootCalibrateKey = "root_calibrate";

    /// <summary>바디의 config.get 답(from 31). 키가 없거나 형식이 틀리면 null.</summary>
    public static BodyConfig ParseBodyConfig(JsonElement data)
    {
        double? Number(string key) =>
            data.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
        bool? Flag(string key) =>
            data.TryGetProperty(key, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;

        return new BodyConfig(Number(ReconnectSecKey), Number(RegisterTimeoutSecKey), Number(DisconnectPauseMinKey), Number(SeatRadiusMKey),
            Flag(TrackingEnabledKey), Flag(RootCalibrateKey));
    }

    /// <summary>weapon·sub_weapon 키: 문자열이면 값, null이면 맨손·없음(값 null). 있으면 true, 키가 없거나 다른 형식이면 false(명세 11 §1.4a)</summary>
    static bool WeaponKey(JsonElement data, string key, out string? value)
    {
        value = null;
        if (!data.TryGetProperty(key, out var v)) return false;
        if (v.ValueKind == JsonValueKind.Null) return true;
        if (v.ValueKind != JsonValueKind.String) return false;
        value = v.GetString();
        return true;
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

    /// <summary>카테고리 검색 요청(규약 §5g, 41 → 서버)</summary>
    public static string BroadcastSearchJson(int signature, string requestId, string query)
    {
        var data = new System.Text.Json.Nodes.JsonObject { ["requestId"] = requestId, ["query"] = query };
        var msg = new System.Text.Json.Nodes.JsonObject { ["to"] = 0, ["from"] = signature, ["type"] = "broadcast.category.search", ["data"] = data };
        return msg.ToJsonString();
    }

    /// <summary>방송 정보 적용 요청(규약 §5g, 41 → 서버). title·category가 null이면 키를 보내지 않는다(그대로 둠)</summary>
    public static string BroadcastApplyJson(int signature, string requestId, string? title, BroadcastCategory? category)
    {
        var data = new System.Text.Json.Nodes.JsonObject { ["requestId"] = requestId };
        if (title != null) data["title"] = title;
        if (category != null) data["category"] = new System.Text.Json.Nodes.JsonObject { ["type"] = category.Type, ["id"] = category.Id };
        var msg = new System.Text.Json.Nodes.JsonObject { ["to"] = 0, ["from"] = signature, ["type"] = "broadcast.apply", ["data"] = data };
        return msg.ToJsonString();
    }

    /// <summary>broadcast.status의 data(규약 §5g). 객체가 아니면 null(버림). chzzk 키가 없으면 모름, youtube 키가 없으면 연동 안 됨</summary>
    public static BroadcastStatus? ParseBroadcastStatus(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        var chzzk = data.TryGetProperty("chzzk", out var c) && c.ValueKind == JsonValueKind.Object
            ? ParseChzzk(c)
            : new ChzzkBroadcast(BroadcastLive.Unknown, null, null, false, null);
        YoutubeBroadcast? youtube = null;
        if (data.TryGetProperty("youtube", out var y) && y.ValueKind == JsonValueKind.Object)
        {
            var (state, viewers, title) = ParseLiveFields(y);
            youtube = new YoutubeBroadcast(state, viewers, title);
        }
        return new BroadcastStatus(chzzk, youtube);
    }

    /// <summary>state·viewers(live일 때만)·title(없으면 null) 공통 해석</summary>
    static (BroadcastLive State, int? Viewers, string? Title) ParseLiveFields(JsonElement c)
    {
        var state = GetString(c, "state") switch { "live" => BroadcastLive.Live, "off" => BroadcastLive.Off, _ => BroadcastLive.Unknown };
        int? viewers = state == BroadcastLive.Live && c.TryGetProperty("viewers", out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out var n) && n >= 0 ? n : null;
        string? title = c.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? Sanitize(t.GetString() ?? "", MaxTitle) : null;
        return (state, viewers, title);
    }

    static ChzzkBroadcast ParseChzzk(JsonElement c)
    {
        var (state, viewers, title) = ParseLiveFields(c);
        bool known = false;
        BroadcastCategory? category = null;
        if (c.TryGetProperty("category", out var cat))
        {
            if (cat.ValueKind == JsonValueKind.Null) known = true;   // 카테고리가 없음
            else if (ParseCategory(cat) is { } parsed) { known = true; category = parsed; }
        }
        return new ChzzkBroadcast(state, viewers, title, known, category);
    }

    /// <summary>broadcast.category.result의 data. requestId가 없으면 null(버림). 항목 하나가 잘못되면 그 항목만 뺀다. error는 짧은 코드(없으면 "")</summary>
    public static (string RequestId, IReadOnlyList<BroadcastCategory> Items, string Error)? ParseBroadcastSearchResult(JsonElement data)
    {
        if (GetString(data, "requestId") is not { Length: > 0 } id) return null;
        var items = new List<BroadcastCategory>();
        if (data.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var i in arr.EnumerateArray())
                if (ParseCategory(i) is { } c) items.Add(c);
        return (id, items, GetString(data, "error") is { Length: > 0 } e ? ParseCode(e) : "");
    }

    /// <summary>broadcast.apply.result의 data. requestId가 없으면 null(버림). chzzk·youtube 키가 없으면 그 값이 null(답에 없는 플랫폼)</summary>
    public static (string RequestId, BroadcastApplyResult? Chzzk, BroadcastApplyResult? Youtube)? ParseBroadcastApplyResult(JsonElement data)
    {
        if (GetString(data, "requestId") is not { Length: > 0 } id) return null;
        return (id, ParseApplyPlatform(data, "chzzk", allowPending: false), ParseApplyPlatform(data, "youtube", allowPending: true));
    }

    static BroadcastApplyResult? ParseApplyPlatform(JsonElement data, string key, bool allowPending)
    {
        if (!data.TryGetProperty(key, out var c) || c.ValueKind != JsonValueKind.Object) return null;
        var result = GetString(c, "result");
        if (result == "ok") return new BroadcastApplyResult(true, "");
        if (allowPending && result == "pending") return new BroadcastApplyResult(false, "", true);
        return new BroadcastApplyResult(false, ParseCode(GetString(c, "code")));
    }

    static BroadcastCategory? ParseCategory(JsonElement e)
    {
        var type = GetString(e, "type");
        var id = GetString(e, "id");
        if (type.Length == 0 || id.Length == 0) return null;
        return new BroadcastCategory(type, id, Sanitize(GetString(e, "name"), MaxTitle));
    }

    /// <summary>실패 코드(timeout, http_403 등)는 소문자·숫자·밑줄 32자까지만 받는다. 그 밖의 글자(플랫폼 오류 원문)는 화면·로그에 쓰지 않으려고 버린다</summary>
    static string ParseCode(string code) => CodePattern.IsMatch(code) ? code : "unknown";

    static readonly Regex CodePattern = new("^[a-z0-9_]{1,32}$");
    const int MaxTitle = 200;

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

    public static YoutubeState ParseYoutubeState(string? value) => value switch
    {
        "disabled" => YoutubeState.Disabled,
        "connected" => YoutubeState.Connected,
        "auth_required" => YoutubeState.AuthRequired,
        _ => YoutubeState.Unknown,
    };

    /// <summary>ParseYoutubeState의 반대. 로그에 규약 값 그대로 남길 때 쓴다.</summary>
    public static string StateValue(YoutubeState state) => state switch
    {
        YoutubeState.Disabled => "disabled",
        YoutubeState.Connected => "connected",
        YoutubeState.AuthRequired => "auth_required",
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
    const int MaxLogCode = 64;
    static readonly Regex Ipv4 = new(@"\d{1,3}(?:\.\d{1,3}){3}", RegexOptions.Compiled);

    /// <summary>1분 통계 로그(OBS_INPUT_COUNT, CHZZK_CHAT_COUNT)인지. 로그 탭에 넣지 않는다(명세 03 §4)</summary>
    public static bool IsStatsLog(JsonElement data) => GetString(data, "code") is "OBS_INPUT_COUNT" or "CHZZK_CHAT_COUNT";

    /// <summary>서버 로그 해석. code·message의 IPv4 모양은 가리고(방송 화면 노출) 64자·200자에서 자른다(명세 03 §4).</summary>
    public static ServerLog ParseServerLog(JsonElement data)
    {
        var level = ParseLevel(data);
        return new ServerLog(level, $"[{LevelLabel(level)}] {Sanitize(GetString(data, "code"), MaxLogCode)} {SanitizeMessage(data)}", ParseTime(data));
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

    /// <summary>data의 message를 로그 탭에 넣을 글자로. 서버 로그·기기 로그·서버 에러가 함께 쓴다(명세 03 §4)</summary>
    public static string SanitizeMessage(JsonElement data) => Sanitize(GetString(data, "message"), MaxLogMessage);

    /// <summary>IPv4 모양을 가리고 줄바꿈을 없앤 뒤 maxLength에서 자른다(명세 03 §4)</summary>
    public static string Sanitize(string text, int maxLength)
    {
        text = Ipv4.Replace(text, "*.*.*.*").Replace('\r', ' ').Replace('\n', ' ');
        return text.Length > maxLength ? text[..maxLength] : text;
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
    const string YoutubeAuthHost = "accounts.google.com";
    public const int UrlMaxLength = 2048;

    /// <summary>
    /// 치지직 인증 URL 검사(명세 03 §6.3): https이고 호스트가 naver.com 또는 *.naver.com일 때만 true.
    /// 열 때는 원래 문자열이 아니라 해석한 uri(AbsoluteUri)를 쓴다.
    /// </summary>
    public static bool TryParseAuthUrl(string text, out Uri uri) =>
        TryParseHttpsUrl(text, host => host.Equals(AuthHost, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + AuthHost, StringComparison.OrdinalIgnoreCase), out uri);

    /// <summary>유튜브 인증 URL 검사(명세 14 §6.6): 치지직과 같되 호스트가 정확히 accounts.google.com일 때만 true.</summary>
    public static bool TryParseYoutubeAuthUrl(string text, out Uri uri) =>
        TryParseHttpsUrl(text, host => host.Equals(YoutubeAuthHost, StringComparison.OrdinalIgnoreCase), out uri);

    const string EmojiHost = "pstatic.net";

    /// <summary>이모지 이미지 URL 검사(명세 04 §1.6b): 인증 URL과 같은 방식이고 호스트가 pstatic.net 또는 *.pstatic.net일 때만 true.</summary>
    public static bool TryParseEmojiUrl(string text, out Uri uri) =>
        TryParseHttpsUrl(text, host => host.Equals(EmojiHost, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + EmojiHost, StringComparison.OrdinalIgnoreCase), out uri);

    static bool TryParseHttpsUrl(string text, Func<string, bool> hostAllowed, out Uri uri)
    {
        // 길이 상한, 기본 포트(443)만, userinfo(user@host) 거부
        if (text.Length <= UrlMaxLength
            && Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
            && u.IsDefaultPort && string.IsNullOrEmpty(u.UserInfo)
            && hostAllowed(u.Host))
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
