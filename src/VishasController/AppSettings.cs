using System.Text.Json;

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
    public List<PresetSetting> Presets { get; set; } = new();   // 프리셋 목록(명세 10 §3.4a)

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
        try
        {
            var source = FilePath;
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
                s.Obs.Scenes = s.Obs.Scenes?.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
                if (string.IsNullOrWhiteSpace(s.Obs.Url) || !TryParseServerUrl(s.Obs.Url, out _)) s.Obs.Url = ObsSettings.DefaultUrl;
                s.Vishamos.Path ??= "";   // "Path": null이면 Refresh마다 예외가 나지 않게
                return s;
            }
        }
        catch { /* 깨진 파일이면 기본값 */ }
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
    public string? Game { get; set; }             // 비우면 null(캐릭터별 키 목록, 명세 10 §1.5)
    public string Outfit { get; set; } = "";
    public string Space { get; set; } = "";       // Vishamos 공간 id(명세 10 §1.6). 비우면 공간을 바꾸지 않음
    public bool Start { get; set; }               // "시작 시"(명세 10 §2.2). 프리셋 중 하나만 true
}

/// <summary>OBS 직접 연결 설정(명세 08 §2.2). 비밀번호는 여기 두지 않고 .env의 OBS_PASSWORD에 둔다.</summary>
public sealed class ObsSettings
{
    public const string DefaultUrl = "ws://127.0.0.1:4455";   // obs-websocket 기본 포트
    public string Url { get; set; } = DefaultUrl;

    /// <summary>장면 종류·감시 장면 연결. 키는 OBS 장면의 sceneUuid(명세 08 §3.6)</summary>
    public Dictionary<string, ObsSceneSetting> Scenes { get; set; } = new();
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
}

/// <summary>모듈 하나의 ⚙️ 설정.</summary>
public sealed class ModuleSettings
{
    public string Path { get; set; } = "";             // ⏻로 실행할 프로그램 경로
    public bool AutoActivate { get; set; } = false;    // ⏻로 실행하면 ▶️ 기능도 켜기 (바디·페이스)
    public bool AutoRun { get; set; } = false;         // 자동 실행: 시냅스는 컨트롤러 시작 시, 바디·페이스는 시냅스 등록 시. 저장만 한다(실행은 Proc-1)
}
