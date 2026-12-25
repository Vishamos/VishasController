using System.ComponentModel;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>
/// AI가 부르는 키 세팅 도구(명세 15 §4.7). 웹 서버 스레드에서 불리므로 설정·프리셋·화면을 만지는 일은 모두 UI 스레드로 넘긴다.
/// 거부는 McpException으로 알린다(글자가 AI에게 그대로 간다). OBS 장면 이름·sceneUuid는 답에 넣지 않는다.
/// </summary>
/// <param name="ui">UI 스레드</param>
/// <param name="presets">설정의 프리셋 목록 그대로</param>
/// <param name="vishamos">캐릭터 목록과 쓰는 움직임</param>
/// <param name="lastApplied">마지막으로 적용한 프리셋</param>
/// <param name="editing">프리셋·키 편집 창이 열려 있는지(§4.9)</param>
/// <param name="saveKeys">키 편집 창과 같은 저장. 실패하면 되돌리고 false</param>
/// <param name="addPreset">프리셋을 목록 끝에 더해 저장. 실패하면 되돌리고 false</param>
/// <param name="log">로그 탭에 한 줄</param>
[McpServerToolType]
public sealed class PresetTools(SynchronizationContext ui, List<PresetSetting> presets, VishamosControl vishamos,
    Func<PresetSetting?> lastApplied, Func<bool> editing, Func<PresetSetting, List<PresetKey>, bool> saveKeys,
    Func<PresetSetting, bool> addPreset, Action<string> log)
{
    const int MaxKeys = 200;
    const int MaxNameLength = 100;

    const string ConfirmRule = "부르기 전에 반드시 키 표 전체를 채팅에 보여 주고 사용자의 답을 받는다(검색한 기본 키와 사용자의 게임 설정이 다를 수 있음). ";
    const string KeysRule = "keys에는 이동을 포함한 전체 표를 넣는다. 화면 감지(F13∼F24)·손동작 줄(user_only)은 넣지 않는다. 사용자가 직접 넣는 줄이고, 저장된 것은 그대로 남는다. 한 줄이라도 틀리면 아무것도 저장하지 않고 줄 번호와 이유를 답한다. "
        + "동작 줄의 weapon_only는 무기를 모드로 써서 모드마다 같은 버튼에 다른 동작을 걸 때 쓴다. 같은 입력이면 줄 순서와 관계없이 조건 있는 줄이 항상 줄을 이긴다. "
        + "무기 줄의 pose(list_actions의 poses)는 그 무기를 든 동안의 팔 포즈다. 생략하면 주무기의 기본 포즈, no_pose: true면 포즈 없음이다. 고칠 때는 get_preset이 준 pose·no_pose를 그대로 넣어야 남는다. ";

    /// <summary>서버 전체 안내(MCP instructions)</summary>
    public const string Instructions =
        "방송용 캐릭터의 게임별 키 세팅을 만드는 도구다. 순서: 게임의 기본 조작을 웹에서 찾고 → list_presets, get_preset, list_actions로 프리셋과 동작 목록을 받고 → "
        + "키 표를 채팅에 보여 사용자의 답을 받은 뒤 → create_preset으로 새 프리셋을 만든다. 사용자가 고치라고 한 프리셋만 update_preset_keys로 고친다. "
        + "화면 감지 줄(F13∼F24)은 사용자가 마지막에 직접 넣는다. 프리셋 적용과 삭제도 사용자가 컨트롤러에서 한다. "
        + "지금 방송 화면은 take_screenshot으로 본다. 파일로 남기라고 할 때만 save를 true로 한다.";

    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };   // 한글을 \u로 쓰지 않게

    /// <summary>앱 버전+커밋 7자리(명세 15 §4.7a). 빌드가 넣는 InformationalVersion("1.0.0+커밋 40자리")을 자른다</summary>
    public static readonly string ControllerVersion = ShortVersion(
        typeof(PresetTools).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "");

    static string ShortVersion(string full)
    {
        var plus = full.IndexOf('+');
        return plus < 0 || full.Length <= plus + 8 ? full : full[..(plus + 8)];
    }

    [McpServerTool(Name = "list_presets", ReadOnly = true, OpenWorld = false)]
    [Description("프리셋 목록. editable이 true인 것만 복사하거나 고칠 수 있다(애니메이터로 움직이고 캐릭터가 정해진 프리셋). last_applied는 마지막으로 적용한 프리셋. vishamos_connected가 false면 캐릭터 목록이 없어 만들거나 고칠 수 없으니 사용자에게 Vishamos를 켜 달라고 한다. controller_version과 vishamos_version(모르면 null)은 지금 돌고 있는 버전이다.")]
    public Task<string> ListPresets(CancellationToken ct) => OnUi(() => new
    {
        controller_version = ControllerVersion,
        vishamos_version = vishamos.Version,
        vishamos_connected = vishamos.Characters != null,
        presets = presets.Select(p => new
        {
            name = p.Name,
            character = p.Character,
            motion = vishamos.EffectiveMotion(p),
            editable = IsTarget(p) && presets.Count(o => o.Name == p.Name) == 1,
            last_applied = p == lastApplied(),
        }).ToList(),
    }, ct);

    [McpServerTool(Name = "get_preset", ReadOnly = true, OpenWorld = false)]
    [Description("프리셋 하나의 키 표 전체. user_only가 true인 줄(화면 감지·손동작)은 사용자만 고친다. not_in_list가 true인 줄은 지금 캐릭터 목록에 없는 동작·무기·포즈라 그대로 다시 저장할 수 없다.")]
    public Task<string> GetPreset([Description("프리셋 이름(list_presets의 name)")] string name, CancellationToken ct) => OnUi(() =>
    {
        var p = Find(name);
        var character = vishamos.Characters?.FirstOrDefault(c => c.Id == p.Character);
        return new
        {
            name = p.Name,
            character = p.Character,
            motion = vishamos.EffectiveMotion(p),
            keys = p.KeysOrDefault().Select(k => KeyLine.ToJson(k, character)).ToList(),
        };
    }, ct);

    [McpServerTool(Name = "list_actions", ReadOnly = true, OpenWorld = false)]
    [Description("캐릭터가 키에 걸 수 있는 동작(layer, state), 무기 조합(weapon, sub_weapon. null은 맨손·없음), 무기 줄에 걸 수 있는 포즈(poses), 무기 기능 번호. create_preset과 update_preset_keys에는 여기 있는 값만 쓸 수 있다.")]
    public Task<string> ListActions([Description("캐릭터 id(list_presets의 character)")] string character, CancellationToken ct) => OnUi(() =>
    {
        var c = FindCharacter(character);
        return new
        {
            actions = c.AllActions().Select(a => new { layer = a.Layer, state = a.State }).ToList(),
            weapons = WeaponCombos.Build(c).Select(w => new { weapon = w.Weapon, sub_weapon = w.SubWeapon, name = w.Text }).ToList(),
            poses = c.Poses().ToList(),
            weapon_funcs = Enumerable.Range(1, PresetKey.FuncMax).ToList(),
        };
    }, ct);

    [McpServerTool(Name = "create_preset", Destructive = false, OpenWorld = false)]
    [Description("있는 프리셋(source)을 복사해 새 프리셋을 만들고 키 표를 채운다. 사용자가 특정 프리셋을 고치라고 하지 않았으면 항상 이 도구로 새로 만든다. "
        + ConfirmRule + KeysRule + "캐릭터·무기·의상·장면·공간은 원본 그대로다. 만들어도 적용되지 않으며, 적용은 사용자가 컨트롤러의 프리셋 탭에서 한다.")]
    public Task<string> CreatePreset([Description("복사할 원본 프리셋 이름(editable이 true인 것)")] string source,
        [Description("새 프리셋 이름. 이미 있는 이름은 쓸 수 없다")] string name,
        [Description("새 키 표 전체")] KeyLine[] keys, CancellationToken ct) => OnUi(() =>
    {
        RejectWhileEditing();
        var from = Find(source);
        var newName = (name ?? "").Trim();
        if (newName == "") throw new McpException("새 이름이 비었습니다");
        if (newName.Length > MaxNameLength || newName.Any(char.IsControl)) throw new McpException($"새 이름은 줄바꿈 없이 {MaxNameLength}자까지입니다");
        if (presets.Any(p => p.Name == newName)) throw new McpException("같은 이름의 프리셋이 이미 있습니다");
        var copy = from.CopyAs(newName);
        copy.Keys = BuildKeys(from, keys);
        if (!addPreset(copy)) throw new McpException("설정 파일에 저장하지 못해 만들지 않았습니다");
        log($"프리셋을 만듦: {copy.Name}");
        return new { created = copy.Name, key_count = copy.Keys.Count, kept_user_only = copy.Keys.Count(KeyLine.IsUserOnly) };
    }, ct);

    [McpServerTool(Name = "update_preset_keys", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("있는 프리셋의 키 표를 바꾼다. 사용자가 그 프리셋을 고치라고 분명히 말했을 때만 쓴다. 아니면 create_preset으로 새로 만든다. "
        + ConfirmRule + KeysRule + "마지막으로 적용한 프리셋(last_applied)이면 키가 바로 방송 캐릭터에 반영된다.")]
    public Task<string> UpdatePresetKeys([Description("고칠 프리셋 이름(editable이 true인 것)")] string name,
        [Description("새 키 표 전체. 넣지 않은 줄은 지워진다")] KeyLine[] keys, CancellationToken ct) => OnUi(() =>
    {
        RejectWhileEditing();
        var p = Find(name);
        var built = BuildKeys(p, keys);
        if (!saveKeys(p, built)) throw new McpException("설정 파일에 저장하지 못해 바꾸지 않았습니다");
        log($"프리셋 키를 고침: {p.Name}");
        return new { updated = p.Name, key_count = built.Count, kept_user_only = built.Count(KeyLine.IsUserOnly), last_applied = p == lastApplied() };
    }, ct);

    /// <summary>복사하거나 고칠 수 있는 프리셋: 캐릭터가 있고 쓰는 움직임이 애니메이터(명세 15 §4.2)</summary>
    bool IsTarget(PresetSetting p) => !string.IsNullOrEmpty(p.Character) && vishamos.EffectiveMotion(p) == VishamosMotion.Animator;

    PresetSetting Find(string name)
    {
        var found = presets.Where(p => p.Name == name).ToList();
        return found.Count switch
        {
            0 => throw new McpException("그 이름의 프리셋이 없습니다"),
            1 => found[0],
            _ => throw new McpException("이름이 같은 프리셋이 둘 이상이라 고를 수 없습니다. 사용자가 이름을 바꿔야 합니다"),
        };
    }

    VishamosCharacter FindCharacter(string id)
    {
        if (vishamos.Characters is not { } list) throw new McpException("Vishamos가 꺼져 있어 캐릭터 목록이 없습니다. Vishamos를 켠 뒤 다시 하세요");
        return list.FirstOrDefault(c => c.Id == id) ?? throw new McpException("그 캐릭터가 Vishamos 목록에 없습니다");
    }

    void RejectWhileEditing()
    {
        if (editing()) throw new McpException("컨트롤러에서 프리셋·키 편집 창이 열려 있습니다. 사용자가 창을 닫은 뒤 다시 하세요");
    }

    /// <summary>받은 줄을 검사해 저장할 표를 만든다. preset의 감지·손동작 줄은 그대로 뒤에 붙인다(명세 15 §4.3)</summary>
    List<PresetKey> BuildKeys(PresetSetting preset, KeyLine[]? lines)
    {
        if (string.IsNullOrEmpty(preset.Character)) throw new McpException("캐릭터가 정해지지 않은 프리셋은 쓸 수 없습니다");
        var character = FindCharacter(preset.Character);
        if (!IsTarget(preset)) throw new McpException("애니메이터로 움직이는 프리셋만 쓸 수 있습니다(이 프리셋은 트래킹)");
        if (lines is not { Length: > 0 }) throw new McpException("keys가 비었습니다");
        if (lines.Length > MaxKeys) throw new McpException($"keys는 {MaxKeys}줄까지입니다");

        var result = new List<PresetKey>();
        var problems = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var problem = "빈 줄입니다";
            if (lines[i]?.ToKey(character, out problem) is { } key) result.Add(key);
            else problems.Add($"{i + 1}번 줄: {problem}");
        }
        if (problems.Count > 0) throw new McpException("저장하지 않았습니다.\n" + string.Join("\n", problems));
        result.AddRange(preset.KeysOrDefault().Where(KeyLine.IsUserOnly).Select(k => k.Clone()));
        return result;
    }

    /// <summary>UI 스레드에서 실행하고 결과를 JSON 글자로 돌려준다. 기다리는 동안 요청이 취소되면 실행하지 않는다</summary>
    Task<string> OnUi(Func<object> work, CancellationToken ct)
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(_ =>
        {
            if (ct.IsCancellationRequested) return;   // 기다리는 쪽은 WaitAsync가 끝낸다
            try { done.SetResult(JsonSerializer.Serialize(work(), Json)); }
            catch (McpException e) { done.SetException(e); }
            catch (Exception e) { done.SetException(new McpException($"컨트롤러 안에서 오류가 났습니다 ({e.GetType().Name})")); }   // 경로가 섞일 수 있어 예외 종류만
        }, null);
        return done.Task.WaitAsync(ct);
    }
}
