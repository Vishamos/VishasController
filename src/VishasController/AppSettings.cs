using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VishasController.Net;

namespace VishasController;

/// <summary>
/// 사용자 설정. %LOCALAPPDATA%\VishaSTD\controller\settings.json 에 저장한다(명세 02 §5.1).
/// 서버 주소(LAN IP)는 공개 저장소에 올리지 않도록 코드가 아닌 이 파일에만 둔다.
/// </summary>
public sealed class AppSettings
{
    public string ServerUrl { get; set; } = "ws://localhost:4000";
    public bool ShowBalloon { get; set; } = true;        // 채팅 알림 풍선 (트레이 "알림")
    public bool ShowStatusAlerts { get; set; } = true;   // 서버·치지직 상태 알림 풍선 (트레이 "중요 경고")
    public bool PlaySound { get; set; } = false;         // 알림 풍선과 함께 소리

    // 모듈 ⚙️ 설정(명세 02 §5.2). 옛 파일에 없으면 기본값으로 남는다.
    public ModuleSettings Synapse { get; set; } = new();
    public ModuleSettings Body { get; set; } = new();
    public ModuleSettings Face { get; set; } = new();
    public ModuleSettings Vishamos { get; set; } = new();   // Path만 쓴다(명세 06 §2)
    public ObsSettings Obs { get; set; } = new();           // OBS 직접 연결(명세 08 §2). 비밀번호는 .env
    public BroadcastSettings Broadcast { get; set; } = new();   // 방송 정보의 정해 둔 카테고리(명세 14 §2.4b)
    public WidgetSettings Widget { get; set; } = new();         // 송출컴 위젯(명세 14 §4)
    public List<PresetSetting> Presets { get; set; } = new();   // 프리셋 목록(명세 10 §3.4a)
    public PoseRangeSettings PoseRange { get; set; } = new();   // 공간 위치 창의 슬라이더 범위(명세 12 §2.4b)
    public List<ColorPreset> ColorPresets { get; set; } = new();   // 의상 색 프리셋 목록(명세 13 §5.1). 저장된 순서대로 보인다
    public List<SpacePreset> SpacePresets { get; set; } = new();   // 공간 프리셋 목록(명세 12 §5.1c, §5.6)
    public Dictionary<string, SpacePoseSetting> SpaceOrigins { get; set; } = new();   // 공간 id → 원본 위치(명세 12 §5.1d)
    public Dictionary<string, string> SpaceLast { get; set; } = new();   // 공간 id → 마지막에 쓴 공간 프리셋 id. 없으면 원본(명세 12 §5.1e)
    public FaceRangeSettings FaceRange { get; set; } = new();   // 배경 면 슬라이더 범위(명세 12 §5.2g)
    public ObjectRangeSettings ObjectRange { get; set; } = new();   // 소품 슬라이더 범위(명세 12 §4.8)
    public WindowSettings Window { get; set; } = new();            // 컨트롤 창의 위치·크기와 채팅|방송 정보 경계(명세 03 §1.2a, 14 §1.1a). 옛 파일에 없으면 기본값
    public DeckSettings Deck { get; set; } = new();                // 덱에 보일 Vishamos 목록의 즐겨찾기(명세 16 §3.5)

    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VishaSTD", "controller");
    /// <summary>settings.json·.env가 있는 폴더</summary>
    public static string DirPath => Dir;

    static readonly string FilePath = Path.Combine(Dir, "settings.json");
    // 옛 위치(UI-5까지). 새 위치에 파일이 없을 때 한 번 복사해 온다. 옛 파일은 지우지 않는다.
    static readonly string OldFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VishasController", "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        var source = FilePath;
        try
        {
            if (!File.Exists(FilePath) && File.Exists(OldFilePath))
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    File.Copy(OldFilePath, FilePath, overwrite: false);
                }
                catch { source = OldFilePath; /* 복사 실패면 옛 파일을 그대로 읽는다(저장은 새 위치로) */ }
            }
            if (File.Exists(source))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(source)) ?? new();
                // 파일에 null로 적혀 있으면 기본값으로
                s.Synapse ??= new();
                s.Body ??= new();
                s.Face ??= new();
                s.Vishamos ??= new();
                s.Obs ??= new();
                s.Presets = s.Presets?.Where(p => p != null).ToList() ?? new();
                foreach (var p in s.Presets) p.Motion = VishamosMotion.Normalize(p.Motion);
                foreach (var p in s.Presets) p.Keys = PresetKey.Normalize(p.Keys);   // 깨진 키 줄은 버린다(명세 10 §1.4)
                foreach (var p in s.Presets) p.States = PresetState.Normalize(p.States);
                s.Obs.Scenes = s.Obs.Scenes?.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
                if (string.IsNullOrWhiteSpace(s.Obs.Url) || !TryParseServerUrl(s.Obs.Url, out _)) s.Obs.Url = ObsSettings.DefaultUrl;
                s.Obs.MicInputUuid ??= "";
                s.Obs.MicInputName ??= "";
                s.Obs.ScreenshotFolder ??= "";
                s.Broadcast ??= new();
                s.Broadcast.Normalize();
                s.Widget ??= new();
                s.Window ??= new();
                s.Window.Normalize();
                s.Deck ??= new();
                s.PoseRange ??= new();
                s.PoseRange.Normalize();
                s.ColorPresets = s.ColorPresets?.Where(c => c != null).ToList() ?? new();
                foreach (var c in s.ColorPresets) c.Normalize();
                s.SpacePresets = s.SpacePresets?.Where(p => p != null).ToList() ?? new();
                foreach (var p in s.SpacePresets) p.Normalize();
                s.SpacePresets.RemoveAll(p => p.Space == "");
                s.SpaceOrigins = s.SpaceOrigins?.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
                foreach (var o in s.SpaceOrigins.Values) o.Normalize();
                s.SpaceLast = s.SpaceLast?.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
                s.FaceRange ??= new();
                s.FaceRange.Normalize();
                s.ObjectRange ??= new();
                s.ObjectRange.Normalize();
                foreach (var p in s.Presets) p.SpacePresetId ??= "";
                s.Vishamos.Path ??= "";   // "Path": null이면 Refresh마다 예외가 나지 않게
                return s;
            }
        }
        catch
        {
            // 깨진 파일이면 기본값. 다음 저장이 원본을 덮어쓰므로 먼저 .bak으로 남긴다(명세 06 §3)
            try { File.Copy(source, FilePath + ".bak", overwrite: true); }
            catch { /* 백업을 못 해도 기본값으로 시작한다 */ }
        }
        return new();
    }

    /// <summary>⚙️ 설정이 있는 모듈(시냅스·바디·페이스·비샤모스)의 설정.</summary>
    public ModuleSettings ModuleOf(Module module) => module switch
    {
        Module.Synapse => Synapse,
        Module.Body => Body,
        Module.Face => Face,
        Module.Vishamos => Vishamos,
        _ => throw new ArgumentOutOfRangeException(nameof(module)),
    };

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>ws:// 또는 wss:// 주소인지 확인한다.</summary>
    public static bool TryParseServerUrl(string text, out Uri uri)
    {
        if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "ws" || u.Scheme == "wss"))
        {
            uri = u;
            return true;
        }
        uri = null!;
        return false;
    }
}

/// <summary>프리셋 한 개(명세 10 §1.5a). 장면은 sceneUuid로 저장하고 SceneName은 표시용이다(§3.4a).</summary>
public sealed class PresetSetting
{
    public string Name { get; set; } = "";
    public string SceneUuid { get; set; } = "";   // 비어 있으면 OBS 장면 없음
    public string SceneName { get; set; } = "";   // 표시용. OBS에서 이름이 바뀌면 고친다
    public string WatchUuid { get; set; } = "";   // 감시 장면 sceneUuid(명세 10 §2.4b). 장면이 게임일 때만 저장, 비면 연결을 바꾸지 않음
    public string Character { get; set; } = "";
    public string Motion { get; set; } = VishamosMotion.Tracking;   // 움직임 "tracking"|"animator"(명세 10 §1.3b). 없거나 틀리면 트래킹
    public string Outfit { get; set; } = "";      // 비우면 의상을 바꾸지 않음
    public string Space { get; set; } = "";       // Vishamos 공간 id(명세 10 §1.6). 비우면 공간을 바꾸지 않음
    public string SpacePresetId { get; set; } = "";   // 공간 프리셋 id(명세 12 §5.5a). 비우면 그 공간의 원본. Space가 비었으면 쓰지 않는다
    public bool Start { get; set; }               // "시작 시"(명세 10 §2.2). 프리셋 중 하나만 true
    public bool Last { get; set; }                // 마지막으로 적용한 프리셋(명세 10 §2.2b). 프리셋 중 하나만 true
    public string? Weapon { get; set; }           // 시작 주무기(명세 10 §1.3c). null은 맨손(값이 없는 기존 프리셋도)
    public string? SubWeapon { get; set; }        // 시작 보조무기. null은 없음
    public bool KeepWeapon { get; set; }          // 무기 "(현재 유지)"(명세 10 §1.3e). 켜지면 Weapon·SubWeapon은 쓰지 않는다. 사용자 선택 값에서는 "들고 있는 무기를 모름"(무기를 보내지 않음)
    public bool Gesture { get; set; } = true;     // 손동작으로 무기 기능을 쓰는지(명세 10 §1.3f). 값이 없는 기존 프리셋은 켬
    public string ColorPresetId { get; set; } = "";   // 의상 색 프리셋 id(명세 13 §5.2). 비우면 원본. 시냅스 프리셋 의상 칸과 사용자 선택 값에서 쓴다
    /// <summary>키 표(명세 10 §1.4, 11 §2.14). 줄 순서대로 저장한다. null이면 저장된 키가 없는 것(이동 WASD, §1.4b). 옛 파일의 "Game"은 읽어도 쓰지 않는다</summary>
    public List<PresetKey>? Keys { get; set; }
    public bool Favorite { get; set; }            // 덱에 보이기(명세 16 §3.5)
    /// <summary>상태 목록(명세 11 §2.35g). 첫 항목이 "기본". null이면 비어 있는 "기본" 하나(§2.34)</summary>
    public List<PresetState>? States { get; set; }

    /// <summary>저장된 키 표. 없으면 새 프리셋과 같은 이동 WASD 네 줄(명세 10 §1.4b)</summary>
    public List<PresetKey> KeysOrDefault() => Keys ?? PresetKey.DefaultKeys();

    /// <summary>키와 상태까지 깊은 복사(명세 10 §3.4d). 복사본의 키를 고쳐도 원본이 바뀌지 않는다</summary>
    public PresetSetting Clone()
    {
        var copy = (PresetSetting)MemberwiseClone();
        copy.Keys = Keys?.Select(k => k.Clone()).ToList();
        copy.States = States?.Select(s => s.Clone()).ToList();
        return copy;
    }

    /// <summary>목록에 더할 복사본: 이름을 바꾸고 "시작 시"·마지막 적용 표시·즐겨찾기를 끈다(명세 10 §3.4d, 16 §3.4, 15 §4.4)</summary>
    public PresetSetting CopyAs(string name)
    {
        var copy = Clone();
        copy.Name = name;
        copy.Start = copy.Last = copy.Favorite = false;
        return copy;
    }
}

/// <summary>의상 색 프리셋(명세 13 §1.2a). 캐릭터·의상은 만들 때 정해지고 바꾸지 않는다. 색 칸과 눈의 null은 "원래대로"</summary>
public sealed class ColorPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString();   // 바뀌지 않는 id(§5.1)
    public string Name { get; set; } = "";
    public string Character { get; set; } = "";
    public string Outfit { get; set; } = "";
    [JsonConverter(typeof(ColorsConverter))]
    public Dictionary<string, string?> Colors { get; set; } = new();   // 색 항목 이름 → "#RRGGBB"(§1.2b). 없거나 null이면 원래대로. 받은 목록에 없는 이름도 지우지 않고 둔다(§2.4d)
    public string? Shade { get; set; }     // 툰 색 그림자 "#RRGGBB"
    public string? Rim { get; set; }       // 툰 색 림 "#RRGGBBAA"
    public string? Outline { get; set; }   // 툰 색 외곽선 "#RRGGBB"
    public string? Eye { get; set; }       // 눈 id
    public bool Favorite { get; set; }     // 덱에 보이기(명세 16 §3.5)

    /// <summary>파일에서 읽은 값을 쓸 수 있게 고친다: 빈 id는 새로 만든다</summary>
    public void Normalize()
    {
        if (string.IsNullOrEmpty(Id)) Id = Guid.NewGuid().ToString();
        Name ??= "";
        Character ??= "";
        Outfit ??= "";
        Colors ??= new();
    }

    /// <summary>config.set에 넣을 세 키 colors·toon_colors·eye(명세 13 §3.3). 이전 값과 같아도 세 키를 모두 넣는다.
    /// colors는 받은 항목 이름(items)마다 값 하나만 담고(§2.6), 목록이 없거나 비었으면 키를 넣지 않는다</summary>
    public void AddTo(JsonObject data, IReadOnlyList<string>? items)
    {
        if (items is { Count: > 0 })
        {
            var colors = new JsonObject();
            foreach (var name in items) colors[name] = Colors.GetValueOrDefault(name);
            data["colors"] = colors;
        }
        data["toon_colors"] = new JsonObject { ["shade"] = Shade, ["rim"] = Rim, ["outline"] = Outline };
        data["eye"] = Eye;
    }

    /// <summary>옛 형식(8칸 배열)은 몸 색만 버리고 빈 목록으로 읽는다(§1.2c). 객체만 이름 → 값으로 읽는다</summary>
    sealed class ColorsConverter : JsonConverter<Dictionary<string, string?>>
    {
        public override Dictionary<string, string?> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var result = new Dictionary<string, string?>();
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                return result;
            }
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                reader.Read();
                result[name] = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
            }
            return result;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, string?> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var (name, hex) in value)
            {
                if (hex == null) writer.WriteNull(name);
                else writer.WriteString(name, hex);
            }
            writer.WriteEndObject();
        }
    }
}

/// <summary>키 표의 한 줄(명세 11 §2.3, §2.14): 입력 하나와 할 일 하나. 감지 키는 Input이 "key"이고 코드가 F13∼F24(124∼135)다.</summary>
public sealed class PresetKey
{
    public const string InputKey = "key";
    public const string InputMouse = "mouse";
    public const string DoAction = "action";
    public const string DoWeapon = "weapon";
    public const string DoMove = "move";
    public const string DoWeaponFunc = "weapon_func";   // 무기 기능(명세 11 §2.16)
    public const string InputGesture = "gesture";       // 손동작 입력(명세 11 §2.18). 무기 기능 줄만, 코드 없이 Shape
    public const string ShapeFist = "fist";
    public const string ShapeOpen = "open";
    public const string ShapePoint = "point";
    public const string ShapeVictory = "victory";       // 브이(검지와 중지만 폄)
    public const string TypeOnce = "once";
    public const string TypeHold = "hold";
    /// <summary>F13 키 코드. F13∼F24가 감지 키다(명세 11 §2.8)</summary>
    public const int DetectFirst = 124;
    public const int DetectLast = 135;
    public static readonly string[] Directions = ["forward", "back", "left", "right"];

    public string Input { get; set; } = InputKey;   // key | mouse
    public int Code { get; set; }                   // 키 0∼255, 마우스 1∼5
    public string Do { get; set; } = DoAction;      // action | weapon | move
    // 동작
    public string Layer { get; set; } = "";
    public string State { get; set; } = "";
    public string Type { get; set; } = TypeOnce;    // once | hold
    // 무기: 주무기·보조무기 id. null은 맨손·없음
    public string? Weapon { get; set; }
    public string? SubWeapon { get; set; }
    // 동작의 무기 조건: true면 Weapon(null은 맨손)을 들었을 때만, false면 항상(명세 11 §2.22)
    public bool WeaponOnly { get; set; }
    // 무기의 포즈: PoseSet이 false면 기본 포즈(그 주무기에 정해진 것), true면 Pose(null은 포즈 없음, 명세 11 §2.25)
    public bool PoseSet { get; set; }
    public string? Pose { get; set; }
    // 이동: forward | back | left | right
    public string Direction { get; set; } = "";
    // 무기 기능: Func는 1∼FuncMax, 손동작이면 Shape(Code는 쓰지 않음). 무기와 방식은 정하지 않는다(명세 11 §2.16, §2.19)
    public const int FuncMax = 3;
    public int Func { get; set; }
    public string? Shape { get; set; }

    public PresetKey Clone() => (PresetKey)MemberwiseClone();

    /// <summary>settings.json에서 읽은 줄이 쓸 수 있는 형식인지</summary>
    public static bool IsValid(PresetKey? k) =>
        k != null && k.Input is InputKey or InputMouse or InputGesture && k.Do is DoAction or DoWeapon or DoMove or DoWeaponFunc
        && (k.Input switch { InputKey => k.Code is >= 0 and <= 255, InputMouse => k.Code is >= 1 and <= 5, _ => k.Do == DoWeaponFunc && k.Shape is ShapeFist or ShapeOpen or ShapePoint or ShapeVictory })
        && (k.Do != DoMove || (k.Input == InputKey && Directions.Contains(k.Direction)))
        && (k.Do != DoAction || (k.Type is TypeOnce or TypeHold && k.Layer != null && k.State != null))
        && (k.Do != DoWeaponFunc || k.Func is >= 1 and <= FuncMax);

    /// <summary>settings.json에서 읽은 키 표 정리: 깨진 줄을 버리고, 옛 무기 기능 줄의 무기·방식을 버린 뒤 똑같아진 줄은 첫 줄만 남긴다(명세 11 §2.19a)</summary>
    public static List<PresetKey>? Normalize(List<PresetKey>? keys)
    {
        if (keys == null) return null;
        var result = new List<PresetKey>();
        var funcs = new HashSet<(int, string, int, string?)>();
        foreach (var k in keys.Where(IsValid))
        {
            if (k.Do == DoWeaponFunc)
            {
                k.Weapon = null;
                k.Type = TypeOnce;
                if (!funcs.Add(k.FuncInput())) continue;
            }
            result.Add(k);
        }
        return result;
    }

    /// <summary>무기 기능 줄이 같은지 보는 값: 기능 번호와 입력(손동작은 모양, 그 밖은 코드)</summary>
    public (int Func, string Input, int Code, string? Shape) FuncInput() =>
        Input == InputGesture ? (Func, Input, 0, Shape) : (Func, Input, Code, null);

    /// <summary>새 프리셋의 키: 이동 WASD 네 줄(명세 10 §1.4b)</summary>
    public static List<PresetKey> DefaultKeys() =>
    [
        new() { Do = DoMove, Direction = "forward", Code = 'W' },
        new() { Do = DoMove, Direction = "back", Code = 'S' },
        new() { Do = DoMove, Direction = "left", Code = 'A' },
        new() { Do = DoMove, Direction = "right", Code = 'D' },
    ];
}

/// <summary>OBS 직접 연결 설정(명세 08 §2.2). 비밀번호는 여기 두지 않고 .env의 OBS_PASSWORD에 둔다.</summary>
public sealed class ObsSettings
{
    public const string DefaultUrl = "ws://127.0.0.1:4455";   // obs-websocket 기본 포트
    public string Url { get; set; } = DefaultUrl;

    /// <summary>장면 종류·감시 장면 연결. 키는 OBS 장면의 sceneUuid(명세 08 §3.6)</summary>
    public Dictionary<string, ObsSceneSetting> Scenes { get; set; } = new();

    /// <summary>마이크 대상 입력의 inputUuid(명세 14 §3.2). ""은 고르지 않음</summary>
    public string MicInputUuid { get; set; } = "";

    /// <summary>마이크 대상 입력 이름(표시용). OBS에서 바뀌면 고친다</summary>
    public string MicInputName { get; set; } = "";

    /// <summary>MCP 스크린샷을 저장하는 폴더(명세 15 §5.2a). ""은 정하지 않음. 네트워크 경로도 받는다</summary>
    public string ScreenshotFolder { get; set; } = "";
}

/// <summary>송출컴 위젯 설정(명세 14 §4.5∼§4.7). X·Y가 null이면 저장된 위치가 없는 것(주 화면 오른쪽 위)</summary>
public sealed class WidgetSettings
{
    public bool Visible { get; set; } = false;               // 트레이 "위젯" 체크(§4.6)
    public bool ExcludeFromCapture { get; set; } = true;     // 방송 캡처에서 뺀다(§4.5). 끄려면 false
    public int? X { get; set; }
    public int? Y { get; set; }
}

/// <summary>
/// 컨트롤 창의 위치·크기(물리 픽셀, 명세 03 §1.2a)와 채팅|방송 정보 경계 비율(명세 14 §1.1a).
/// 값이 없으면 null. 손으로 고친 이상한 값(NaN, 범위 밖)이 설정 전체를 못 읽게 하지 않도록 숫자는 double로 읽고 Normalize에서 거른다.
/// </summary>
[JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)]
public sealed class WindowSettings
{
    const double Limit = 100000;   // 이보다 큰 좌표·크기는 이상한 값으로 본다

    public double? X { get; set; }
    public double? Y { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
    public double? ChatRatio { get; set; }   // 채팅 폭 / (채팅 + 방송 정보). 0∼1 사이(제외)

    /// <summary>파일에서 읽은 값이 쓸 수 없으면 비운다(위치·크기는 넷 모두, 비율은 따로)</summary>
    public void Normalize()
    {
        if (!TryGetBounds(out _)) X = Y = Width = Height = null;
        if (ChatRatio is not { } r || !double.IsFinite(r) || r <= 0 || r >= 1) ChatRatio = null;
    }

    /// <summary>X·Y·Width·Height가 모두 있고 쓸 수 있는 값이면 사각형으로 돌려준다(최소 크기·화면 안 여부는 창이 따로 본다)</summary>
    public bool TryGetBounds(out Rectangle bounds)
    {
        bounds = default;
        if (X is not { } x || Y is not { } y || Width is not { } w || Height is not { } h) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h)) return false;
        if (w <= 0 || h <= 0 || w > Limit || h > Limit || Math.Abs(x) > Limit || Math.Abs(y) > Limit) return false;
        bounds = new Rectangle((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(w), (int)Math.Round(h));
        return true;
    }

    public void SetBounds(Rectangle b)
    {
        X = b.X;
        Y = b.Y;
        Width = b.Width;
        Height = b.Height;
    }
}

/// <summary>방송 정보의 정해 둔 치지직 카테고리(명세 14 §2.4b). 기본은 모두 비어 있음(null)</summary>
public sealed class BroadcastSettings
{
    public BroadcastCategory? TalkCategory { get; set; }
    public BroadcastCategory? ArtCategory { get; set; }
    public BroadcastCategory? GameFallbackCategory { get; set; }

    /// <summary>type·id가 비어 있거나 깨진 값은 비운다</summary>
    public void Normalize()
    {
        TalkCategory = Valid(TalkCategory);
        ArtCategory = Valid(ArtCategory);
        GameFallbackCategory = Valid(GameFallbackCategory);
    }

    static BroadcastCategory? Valid(BroadcastCategory? c) =>
        c != null && !string.IsNullOrEmpty(c.Type) && !string.IsNullOrEmpty(c.Id) ? c with { Name = c.Name ?? "" } : null;
}

/// <summary>장면 종류(명세 08 §3.2). 순서는 화면 콤보 상자 순서와 같다.</summary>
public enum ObsSceneKind { General, Game, Watcher }

/// <summary>장면 하나의 설정(명세 08 §3.6).</summary>
public sealed class ObsSceneSetting
{
    public string Name { get; set; } = "";   // 표시용. 이름이 바뀌면 고친다(§3.7)
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public ObsSceneKind Kind { get; set; } = ObsSceneKind.General;
    public string? Watch { get; set; }       // 종류가 게임일 때 고른 감시 장면의 sceneUuid
    public bool Favorite { get; set; }       // 덱에 보이기(명세 16 §3.5)
}

/// <summary>공간 위치 창의 x·y·z 슬라이더 범위(명세 12 §2.4b). 모든 공간에 같이 쓴다.</summary>
public sealed class PoseRangeSettings
{
    public AxisRange X { get; set; } = DefaultX();
    public AxisRange Y { get; set; } = DefaultY();
    public AxisRange Z { get; set; } = DefaultZ();

    static AxisRange DefaultX() => new() { Min = -3, Max = 3 };
    static AxisRange DefaultY() => new() { Min = 0, Max = 3 };
    static AxisRange DefaultZ() => new() { Min = -10, Max = 0 };

    /// <summary>파일에서 읽은 범위가 없거나 틀리면 그 축만 기본값으로 바꾼다</summary>
    public void Normalize()
    {
        if (!AxisRange.IsValid(X)) X = DefaultX();
        if (!AxisRange.IsValid(Y)) Y = DefaultY();
        if (!AxisRange.IsValid(Z)) Z = DefaultZ();
    }
}

/// <summary>슬라이더 한 축의 최소·최대(미터).</summary>
public sealed class AxisRange
{
    /// <summary>위치 값의 한계(±미터). 숫자 칸과 같다(명세 12 §2.4)</summary>
    public const decimal Limit = 10m;
    /// <summary>최소와 최대의 가장 좁은 간격</summary>
    public const decimal MinGap = 0.5m;

    public decimal Min { get; set; }
    public decimal Max { get; set; }

    public static bool IsValid(AxisRange? r) => r != null && r.Min >= -Limit && r.Max <= Limit && r.Max - r.Min >= MinGap;
}

/// <summary>모듈 하나의 ⚙️ 설정.</summary>
public sealed class ModuleSettings
{
    public string Path { get; set; } = "";             // ⏻로 실행할 프로그램 경로
    public bool AutoActivate { get; set; } = false;    // ⏻로 실행하면 ▶️ 기능도 켜기 (바디·페이스)
    public bool AutoRun { get; set; } = false;         // 자동 실행: 시냅스는 컨트롤러 시작 시, 바디·페이스는 시냅스 등록 시. 저장만 한다(실행은 Proc-1)
}
