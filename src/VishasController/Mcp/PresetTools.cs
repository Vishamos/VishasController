using System.ComponentModel;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>
/// AI가 부르는 키 세팅·프리셋 복사·덱 즐겨찾기 도구(명세 15 §4.7, §5.3, §5.4). 웹 서버 스레드에서 불리므로 설정·프리셋·화면을 만지는 일은 모두 UI 스레드로 넘긴다.
/// 거부는 McpException으로 알린다(글자가 AI에게 그대로 간다). OBS 장면 이름·sceneUuid는 답에 넣지 않는다.
/// </summary>
/// <param name="ui">UI 스레드</param>
/// <param name="presets">설정의 프리셋 목록 그대로</param>
/// <param name="vishamos">캐릭터 목록과 쓰는 움직임</param>
/// <param name="lastApplied">마지막으로 적용한 프리셋</param>
/// <param name="editing">프리셋·키 편집 창이 열려 있는지(§4.9)</param>
/// <param name="saveKeys">키 편집 창과 같은 저장(공통 키와 상태). 실패하면 되돌리고 false</param>
/// <param name="addPreset">프리셋을 목록 끝에 더해 저장. 실패하면 되돌리고 false</param>
/// <param name="deck">설정의 덱 즐겨찾기 객체 그대로</param>
/// <param name="spaceDialogOpen">공간 설정 창이나 위치 창이 열려 있는지</param>
/// <param name="saveFavorite">즐겨찾기를 저장하고 화면의 ☆를 맞춘다. 저장에 실패하면 false</param>
/// <param name="log">로그 탭에 한 줄</param>
[McpServerToolType]
public sealed class PresetTools(SynchronizationContext ui, List<PresetSetting> presets, VishamosControl vishamos,
    Func<PresetSetting?> lastApplied, Func<bool> editing, Func<PresetSetting, List<PresetKey>, List<PresetState>?, bool> saveKeys,
    Func<PresetSetting, bool> addPreset, DeckSettings deck, Func<bool> spaceDialogOpen, Func<bool> saveFavorite, Action<string> log)
{
    const int MaxKeys = 200;
    const int MaxNameLength = 100;

    const string ConfirmRule = "부르기 전에 반드시 키 표 전체를 채팅에 보여 주고 사용자의 답을 받는다(검색한 기본 키와 사용자의 게임 설정이 다를 수 있음). ";
    const string KeysRule = "keys에는 이동을 포함한 전체 표를 넣는다. 화면 감지(F13∼F24)·손동작 줄(user_only)은 넣지 않는다. 사용자가 직접 넣는 줄이고, 저장된 것은 그대로 남는다. 한 줄이라도 틀리면 아무것도 저장하지 않고 줄 번호와 이유를 답한다. "
        + "동작 줄의 weapon_only는 무기를 모드로 써서 모드마다 같은 버튼에 다른 동작을 걸 때 쓴다. 같은 입력이면 줄 순서와 관계없이 조건 있는 줄이 항상 줄을 이긴다. "
        + "무기 줄의 pose(list_actions의 poses)는 그 무기를 든 동안의 팔 포즈다. 생략하면 주무기의 기본 포즈, no_pose: true면 포즈 없음이다. 고칠 때는 get_preset이 준 pose·no_pose를 그대로 넣어야 남는다. ";
    const string StatesRule = "states는 상태(게임 중 바뀌는 모드: 키를 누르면 무기·포즈·잠금·키가 바뀜) 목록이고 애니메이터 프리셋에만 넣는다. 생략하면 지금 상태를 그대로 두고, 넣으면 목록 전체가 바뀐다(빈 목록이면 모두 없앰). "
        + "고칠 때는 get_preset이 준 states 전체를 바탕으로 하고 user_only 줄만 뺀다. 첫 항목의 이름은 \"기본\"이고, 상태를 쓰면 \"기본\"을 포함한 모든 상태에 들어가는 키(enter)가 있어야 하며 상태끼리 겹칠 수 없다. "
        + "화면 감지로 들어가는 키(enter_detect)와 감지 줄은 이름이 같은 상태에 저장된 것이 그대로 남는다. 감지 키·줄이 있는 상태를 빼거나 이름을 바꾸면 거부되니 사용자에게 편집 창에서 하라고 한다. ";

    /// <summary>서버 전체 안내(MCP instructions)</summary>
    public const string Instructions =
        "방송용 캐릭터의 게임별 키 세팅, 프리셋 복사(공간·의상 고르기), 공간 꾸미기(배경 면·소품), 방송 화면 스크린샷, 덱 즐겨찾기를 다루는 도구다. 키 세팅 순서: 게임의 기본 조작을 웹에서 찾고 → list_presets, get_preset, list_actions로 프리셋과 동작 목록을 받고 → "
        + "키 표를 채팅에 보여 사용자의 답을 받은 뒤 → create_preset으로 새 프리셋을 만든다. 사용자가 고치라고 한 프리셋만 update_preset_keys로 고친다. "
        + "공간·의상을 바꾼 복사는 list_spaces, list_outfits로 id를 확인하고, 바꿀 내용(원본, 공간, 의상, 키)을 채팅에 보여 사용자의 답을 받은 뒤 create_preset을 부른다. "
        + "화면 감지 줄(F13∼F24)은 사용자가 마지막에 직접 넣는다. 시냅스 프리셋(키·복사)의 적용과 모든 삭제는 사용자가 컨트롤러에서 한다. "
        + "공간 꾸미기: list_spaces, list_space_assets, get_space_preset으로 확인하고 create_space_preset, update_space_preset, apply_space_preset을 쓴다. "
        + "새 공간 프리셋은 처음 만들 때만 내용을 보이고 답을 받는다. 그 대화에서 만든 것은 송출 중이 아니면 묻지 않고 고친다. 원래 있던 것은 사용자가 고치라고 할 때만, 바꿀 내용을 보이고 답을 받은 뒤 고친다. "
        + "배치 순서: (1) 빈 배경을 찍고, 첫 소품을 놓아 다시 찍어 좌표의 방향과 크기를 확인한다. (2) 적용 → 찍기 → 고치기를 반복한다. (3) 마지막 그림을 사용자에게 보인 뒤에만 완성이라고 한다. "
        + "(4) 끝나면 새 배경을 그대로 둘지 전에 쓰던 것으로 되돌릴지 묻는다. (5) 송출 중에는 새로 배치하지 않는다. 꼭 필요하면 저장만 하고 \"화면 확인 안 됨\"이라고 알린다. "
        + "송출 중 공간 적용은 거부되며 사용자가 한다. 사용자가 지금 방송에 나가는 것을 고치라고 했을 때만 update_space_preset에 live: true를 넣는다. "
        + "지금 방송 화면은 take_screenshot으로 본다. 파일로 남기라고 할 때만 save를 true로 한다. "
        + "상태(기본, 자세마다 다른 키·무기·잠금)가 필요한 게임은 create_preset·update_preset_keys의 states로 넣고, 키 표를 보일 때 상태도 함께 보인다. "
        + "덱의 ☆(즐겨찾기)는 set_favorite로 켜고 끈다. 사용자가 시킨 것은 다시 묻지 않고 바꾸고, 시키지 않은 것은 바꾸지 않는다.";

    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };   // 한글을 \u로 쓰지 않게

    /// <summary>앱 버전+커밋 7자리(명세 15 §4.7a). 빌드가 넣는 InformationalVersion("1.0.0+커밋 40자리")을 자른다</summary>
    public static readonly string ControllerVersion = ShortVersion(
        typeof(PresetTools).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "");

    static string ShortVersion(string full)
    {
        var plus = full.IndexOf('+');
        return plus < 0 || full.Length <= plus + 8 ? full : full[..(plus + 8)];
    }

    [McpServerTool(Name = "list_presets", ReadOnly = true, OpenWorld = false)]
    [Description("프리셋 목록. copyable이 true인 것(캐릭터가 정해진 프리셋)은 create_preset으로 복사할 수 있고, 그중 editable이 true인 것(애니메이터로 움직임)만 키를 새로 넣거나 고칠 수 있다. space·outfit 등이 \"\"이면 (현재 유지) 또는 원본이다. last_applied는 마지막으로 적용한 프리셋. vishamos_connected가 false면 캐릭터 목록이 없어 만들거나 고칠 수 없으니 사용자에게 Vishamos를 켜 달라고 한다. controller_version과 vishamos_version(모르면 null)은 지금 돌고 있는 버전이다. favorite은 덱의 ☆가 켜졌는지다.")]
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
            copyable = !string.IsNullOrEmpty(p.Character) && presets.Count(o => o.Name == p.Name) == 1,
            last_applied = p == lastApplied(),
            space = p.Space,
            space_preset_id = p.SpacePresetId,
            outfit = p.Outfit,
            color_preset_id = p.ColorPresetId,
            favorite = p.Favorite,
        }).ToList(),
    }, ct);

    [McpServerTool(Name = "get_preset", ReadOnly = true, OpenWorld = false)]
    [Description("프리셋 하나의 키 표 전체(keys는 모든 상태에 공통인 표)와 상태 목록(states. 없으면 빈 목록, 첫 항목이 \"기본\"). weapon이 없고 bare_hands도 없는 상태는 무기를 바꾸지 않고, pose·no_pose가 없으면 포즈를 정하지 않은 것이다. enter_detect(화면 감지로 들어가는 키)는 읽기 전용이다. user_only가 true인 줄(화면 감지·손동작)은 사용자만 고친다. not_in_list가 true인 줄은 지금 캐릭터 목록에 없는 동작·무기·포즈라 그대로 다시 저장할 수 없다.")]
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
            states = (p.States ?? []).Select(s => StateLine.ToJson(s, character)).ToList(),
        };
    }, ct);

    [McpServerTool(Name = "list_actions", ReadOnly = true, OpenWorld = false)]
    [Description("캐릭터가 키에 걸 수 있는 동작(layer, state), 무기 조합(weapon, sub_weapon. null은 맨손·없음), 무기 줄에 걸 수 있는 포즈(poses), 무기 기능 번호. favorite_weapons·favorite_sub_weapons는 덱의 ☆가 켜진 무기 id(\"\"은 맨손·없음). create_preset과 update_preset_keys에는 여기 있는 값만 쓸 수 있다.")]
    public Task<string> ListActions([Description("캐릭터 id(list_presets의 character)")] string character, CancellationToken ct) => OnUi(() =>
    {
        var c = FindCharacter(character);
        RequireActions(c);
        return new
        {
            actions = c.AllActions().Select(a => new { layer = a.Layer, state = a.State }).ToList(),
            weapons = WeaponCombos.Build(c).Select(w => new { weapon = w.Weapon, sub_weapon = w.SubWeapon, name = w.Text }).ToList(),
            poses = c.Poses().ToList(),
            weapon_funcs = Enumerable.Range(1, PresetKey.FuncMax).ToList(),
            favorite_weapons = WeaponIds(c, sub: false).Where(id => DeckSettings.Has(deck.Weapons, c.Id, id)).ToList(),
            favorite_sub_weapons = WeaponIds(c, sub: true).Where(id => DeckSettings.Has(deck.SubWeapons, c.Id, id)).ToList(),
        };
    }, ct);

    [McpServerTool(Name = "list_spaces", ReadOnly = true, OpenWorld = false)]
    [Description("공간(space)과 그 공간의 공간 프리셋(space_preset_id, name). 이름은 겹칠 수 있으니 id로 고른다. faces는 배경 면 id(맵은 빈 배열), on_screen은 Vishamos의 지금 공간인지(모르면 null), current_space_preset_id는 그 공간에서 지금 쓰는 것(\"\"은 원본). favorite·origin_favorite은 덱의 ☆가 켜졌는지(공간의 favorite은 공간 줄, origin_favorite은 원본).")]
    public Task<string> ListSpaces(CancellationToken ct) => OnUi(() => new
    {
        spaces = Spaces().Select(s => new
        {
            space = s.Id,
            faces = s.Faces ?? [],
            on_screen = vishamos.Config?.Space is { } now ? now == s.Id : (bool?)null,
            current_space_preset_id = vishamos.Book.Current(s.Id)?.Id ?? "",
            favorite = deck.Spaces.Contains(s.Id),
            origin_favorite = deck.SpaceOrigins.Contains(s.Id),
            presets = vishamos.Book.PresetsOf(s.Id).Select(p => new { space_preset_id = p.Id, name = p.Name, favorite = p.Favorite }).ToList(),
        }).ToList(),
    }, ct);

    [McpServerTool(Name = "list_outfits", ReadOnly = true, OpenWorld = false)]
    [Description("create_preset에서 고를 수 있는 캐릭터의 의상(outfit)과 그 의상의 색 프리셋(color_preset_id, name). 이름은 겹칠 수 있으니 id로 고른다. favorite은 덱의 ☆가 켜졌는지(의상의 favorite은 원본 줄).")]
    public Task<string> ListOutfits([Description("캐릭터 id(list_presets의 character)")] string character, CancellationToken ct) => OnUi(() =>
    {
        var c = FindCharacter(character);
        return new
        {
            outfits = c.Outfits.Select(outfit => new
            {
                outfit,
                favorite = DeckSettings.Has(deck.Outfits, c.Id, outfit),
                color_presets = vishamos.ColorPresets.Where(p => p.Character == c.Id && p.Outfit == outfit)
                    .Select(p => new { color_preset_id = p.Id, name = p.Name, favorite = p.Favorite }).ToList(),
            }).ToList(),
        };
    }, ct);

    [McpServerTool(Name = "create_preset", Destructive = false, OpenWorld = false)]
    [Description("있는 프리셋(source)을 복사해 새 프리셋을 만든다. 키 표를 새로 넣거나(keys) 그대로 두고, 공간과 의상을 고를 수 있다. 사용자가 특정 프리셋을 고치라고 하지 않았으면 항상 이 도구로 새로 만든다. "
        + "부르기 전에 반드시 바꿀 내용(원본, 새 이름, 공간, 의상, 키)을 채팅에 보여 주고 사용자의 답을 받는다. keys를 넣을 때는 키 표 전체를, states를 넣을 때는 상태 목록을 보여 준다. "
        + KeysRule + StatesRule + "keys는 애니메이터 프리셋에만 넣을 수 있고, 생략하면 원본의 키 표를 그대로 복사한다(트래킹 프리셋은 생략해야 함). "
        + "캐릭터·무기·장면은 원본 그대로고, 공간·의상도 생략하면 원본 그대로다. 만들어도 적용되지 않으며, 적용은 사용자가 컨트롤러의 프리셋 탭에서 한다.")]
    public Task<string> CreatePreset([Description("복사할 원본 프리셋 이름(copyable이 true인 것)")] string source,
        [Description("새 프리셋 이름. 이미 있는 이름은 쓸 수 없다")] string name,
        [Description("새 키 표 전체. 생략하면 원본 그대로")] KeyLine[]? keys = null,
        [Description("공간 id(list_spaces의 space). 생략하면 원본 그대로, \"\"이면 (현재 유지: 적용해도 공간을 바꾸지 않음)")] string? space = null,
        [Description("공간 프리셋 id(list_spaces). space와 함께만 넣는다. space만 넣으면 그 공간의 원본")] string? space_preset_id = null,
        [Description("의상 id(list_outfits의 outfit). 생략하면 원본 그대로, \"\"이면 (현재 유지: 적용해도 의상을 바꾸지 않음)")] string? outfit = null,
        [Description("색 프리셋 id(list_outfits). outfit과 함께만 넣는다. outfit만 넣으면 그 의상의 원래 색")] string? color_preset_id = null,
        [Description("상태 목록 전체. 생략하면 원본 그대로")] StateLine?[]? states = null,
        CancellationToken ct = default) => OnUi(() =>
    {
        RejectWhileEditing();
        var from = Find(source);
        var newName = (name ?? "").Trim();
        if (newName == "") throw new McpException("새 이름이 비었습니다");
        if (newName.Length > MaxNameLength || newName.Any(char.IsControl)) throw new McpException($"새 이름은 줄바꿈 없이 {MaxNameLength}자까지입니다");
        if (presets.Any(p => p.Name == newName)) throw new McpException("같은 이름의 프리셋이 이미 있습니다");
        if (string.IsNullOrEmpty(from.Character)) throw new McpException("캐릭터가 정해지지 않은 프리셋은 쓸 수 없습니다");
        var character = FindCharacter(from.Character);
        var copy = from.CopyAs(newName);
        if (keys != null) copy.Keys = BuildKeys(from, keys);
        if (states != null) copy.States = BuildStates(from, states);
        ChooseSpace(copy, space, space_preset_id ?? "");
        ChooseOutfit(copy, character, outfit, color_preset_id ?? "");
        if (!addPreset(copy)) throw new McpException("설정 파일에 저장하지 못해 만들지 않았습니다");
        log($"프리셋을 만듦: {copy.Name}");
        return new
        {
            created = copy.Name,
            key_count = copy.KeysOrDefault().Count,
            kept_user_only = copy.KeysOrDefault().Count(KeyLine.IsUserOnly),
            space = copy.Space,
            space_preset_id = copy.SpacePresetId,
            outfit = copy.Outfit,
            color_preset_id = copy.ColorPresetId,
        };
    }, ct);

    [McpServerTool(Name = "update_preset_keys", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("있는 프리셋의 키 표와 상태를 바꾼다. 사용자가 그 프리셋을 고치라고 분명히 말했을 때만 쓴다. 아니면 create_preset으로 새로 만든다. "
        + ConfirmRule + KeysRule + StatesRule + "states를 넣을 때만 keys를 생략할 수 있다(공통 표 유지). 마지막으로 적용한 프리셋(last_applied)이면 키가 바로 방송 캐릭터에 반영된다.")]
    public Task<string> UpdatePresetKeys([Description("고칠 프리셋 이름(editable이 true인 것)")] string name,
        [Description("새 공통 키 표 전체. 넣지 않은 줄은 지워진다. states를 넣을 때만 생략할 수 있다(지금 표 유지)")] KeyLine[]? keys = null,
        [Description("새 상태 목록 전체. 생략하면 지금 상태 그대로")] StateLine?[]? states = null,
        CancellationToken ct = default) => OnUi(() =>
    {
        RejectWhileEditing();
        var p = Find(name);
        var built = keys == null && states != null ? p.KeysOrDefault() : BuildKeys(p, keys);
        var builtStates = states == null ? p.States : BuildStates(p, states);
        if (!saveKeys(p, built, builtStates)) throw new McpException("설정 파일에 저장하지 못해 바꾸지 않았습니다");
        log($"프리셋 키를 고침: {p.Name}");
        return new { updated = p.Name, key_count = built.Count, kept_user_only = built.Count(KeyLine.IsUserOnly), last_applied = p == lastApplied() };
    }, ct);

    [McpServerTool(Name = "set_favorite", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("덱의 ☆(즐겨찾기)를 켜거나 끈다. 바로 저장되고 덱에 반영되며 송출 중에도 된다. 사용자가 시킨 것은 다시 묻지 않고 바꾸고, 시키지 않은 것은 바꾸지 않는다. "
        + "kind와 id: preset(프리셋 이름), space(공간 id, 공간 줄), space_origin(공간 id, 원본), space_preset(space_preset_id), outfit(의상 id, 원본 줄), color_preset(color_preset_id), "
        + "weapon·sub_weapon(무기 id, \"\"은 맨손·없음). OBS 장면은 바꿀 수 없다. 지금 값은 목록 도구의 favorite으로 확인한다. changed가 false면 이미 그 값이었다.")]
    public Task<string> SetFavorite([Description("preset, space, space_origin, space_preset, outfit, color_preset, weapon, sub_weapon")] string kind,
        [Description("kind에 맞는 이름이나 id")] string id,
        [Description("true면 켜고 false면 끈다")] bool on,
        [Description("캐릭터 id. outfit·weapon·sub_weapon에만 넣고 꼭 넣는다")] string? character = null,
        CancellationToken ct = default) => OnUi(() =>
    {
        var (label, current, set) = FavoriteTarget(kind, id ?? "", character ?? "");
        var changed = current != on;
        if (changed)
        {
            set(on);
            if (!saveFavorite())
            {
                set(current);
                throw new McpException("설정 파일에 저장하지 못해 바꾸지 않았습니다");
            }
            log($"즐겨찾기 {(on ? "켬" : "끔")}: {label}");
        }
        return new { kind, id = id ?? "", favorite = on, changed };
    }, ct);

    /// <summary>바꿀 ☆를 찾는다(명세 15 §5.4a·§5.4c). 로그에 쓸 종류와 이름, 지금 값, 값을 바꾸는 동작</summary>
    (string Label, bool On, Action<bool> Set) FavoriteTarget(string kind, string id, string character)
    {
        if (kind is "outfit" or "weapon" or "sub_weapon")
        {
            if (character == "") throw new McpException($"{kind}에는 character가 필요합니다");
        }
        else if (kind is "preset" or "space" or "space_origin" or "space_preset" or "color_preset")
        {
            if (character != "") throw new McpException($"{kind}에는 character를 넣지 않습니다");
        }
        else throw new McpException("모르는 kind입니다");

        switch (kind)
        {
            case "preset":
                RejectWhileEditing();
                var preset = Find(id);
                return ($"프리셋 {preset.Name}", preset.Favorite, on => preset.Favorite = on);
            case "space":
            case "space_origin":
                RejectWhileSpaceDialog();
                if (!Spaces().Any(s => s.Id == id)) throw new McpException("그 공간이 Vishamos 목록에 없습니다");
                return kind == "space" ? InList($"공간 {id}", deck.Spaces, id) : InList($"공간 원본 {id}", deck.SpaceOrigins, id);
            case "space_preset":
                RejectWhileSpaceDialog();
                var space = vishamos.Book.Find(id) ?? throw new McpException("그 id의 공간 프리셋이 없습니다");
                return ($"공간 프리셋 {space.Space} › {space.Name}", space.Favorite, on => space.Favorite = on);
            case "color_preset":
                if (vishamos.ColorEditorOpen) throw new McpException("컨트롤러에서 색 프리셋 편집 창이 열려 있습니다. 사용자가 창을 닫은 뒤 다시 하세요");
                var color = vishamos.ColorPresets.FirstOrDefault(p => p.Id == id) ?? throw new McpException("그 id의 색 프리셋이 없습니다");
                return ($"색 프리셋 {color.Name}", color.Favorite, on => color.Favorite = on);
            case "outfit":
                var owner = FindCharacter(character);
                if (!owner.Outfits.Contains(id)) throw new McpException("그 의상이 캐릭터의 의상 목록에 없습니다");
                return InMap($"의상 {id} ({owner.Id})", deck.Outfits, owner.Id, id);
            default:
                var c = FindCharacter(character);
                var sub = kind == "sub_weapon";
                if (!WeaponIds(c, sub).Contains(id)) throw new McpException("그 무기가 캐릭터의 무기 목록에 없습니다");
                var name = id != "" ? id : sub ? "없음" : "맨손";
                return InMap($"{(sub ? "보조무기" : "주무기")} {name} ({c.Id})", sub ? deck.SubWeapons : deck.Weapons, c.Id, id);
        }

        static (string, bool, Action<bool>) InList(string label, List<string> list, string id) =>
            (label, list.Contains(id), on => { if (on != list.Contains(id)) DeckSettings.Toggle(list, id); });

        static (string, bool, Action<bool>) InMap(string label, Dictionary<string, List<string>> map, string key, string id) =>
            (label, DeckSettings.Has(map, key, id), on => { if (on != DeckSettings.Has(map, key, id)) DeckSettings.Toggle(map, key, id); });
    }

    /// <summary>☆를 둘 수 있는 무기 id. 캐릭터 탭의 줄과 같고 ""은 맨손·없음</summary>
    static IEnumerable<string> WeaponIds(VishamosCharacter c, bool sub) =>
        (sub ? WeaponCombos.SubSets(c) : WeaponCombos.MainSets(c)).Select(s => s.Weapon).OfType<string>().Prepend("").Distinct();

    void RejectWhileSpaceDialog()
    {
        if (spaceDialogOpen()) throw new McpException("컨트롤러에서 공간 설정 창이나 위치 창이 열려 있습니다. 사용자가 창을 닫은 뒤 다시 하세요");
    }

    /// <summary>키를 새로 넣거나 고칠 수 있는 프리셋:캐릭터가 있고 쓰는 움직임이 애니메이터(명세 15 §4.2)</summary>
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

    /// <summary>동작·포즈 이름이 필요한 도구는 다 받기 전에는 거절한다(명세 10 §1.5d-2)</summary>
    static void RequireActions(VishamosCharacter c)
    {
        if (c.ActionsPending) throw new McpException("동작 목록을 받는 중입니다. 잠시 뒤 다시 부르세요");
    }

    IReadOnlyList<VishamosSpace> Spaces() => vishamos.Spaces
        ?? throw new McpException("Vishamos의 공간 목록을 받지 못했습니다. Vishamos를 켠 뒤 다시 하세요");

    /// <summary>복사본의 공간(명세 15 §5.3a). space가 null이면 원본 그대로, ""은 (현재 유지), presetId가 ""이면 그 공간의 원본</summary>
    void ChooseSpace(PresetSetting copy, string? space, string presetId)
    {
        if (space == null)
        {
            if (presetId != "") throw new McpException("space_preset_id는 space와 함께 넣어야 합니다");
            return;
        }
        if (space != "" && !Spaces().Any(s => s.Id == space)) throw new McpException("그 공간이 Vishamos 목록에 없습니다");
        if (presetId != "" && !vishamos.Book.PresetsOf(space).Any(p => p.Id == presetId)) throw new McpException("그 공간의 공간 프리셋이 아닙니다");
        copy.Space = space;
        copy.SpacePresetId = presetId;
    }

    /// <summary>복사본의 의상(명세 15 §5.3b). outfit이 null이면 원본 그대로, ""은 (현재 유지), colorId가 ""이면 원래 색</summary>
    void ChooseOutfit(PresetSetting copy, VishamosCharacter character, string? outfit, string colorId)
    {
        if (outfit == null)
        {
            if (colorId != "") throw new McpException("color_preset_id는 outfit과 함께 넣어야 합니다");
            return;
        }
        if (outfit != "" && !character.Outfits.Contains(outfit)) throw new McpException("그 의상이 캐릭터의 의상 목록에 없습니다");
        if (colorId != "" && !vishamos.ColorPresets.Any(p => p.Id == colorId && p.Character == character.Id && p.Outfit == outfit))
            throw new McpException("그 의상의 색 프리셋이 아닙니다");
        copy.Outfit = outfit;
        copy.ColorPresetId = colorId;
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
        if (!IsTarget(preset)) throw new McpException("keys는 애니메이터로 움직이는 프리셋에만 쓸 수 있습니다(이 프리셋은 트래킹. create_preset은 keys를 빼면 복사할 수 있음)");
        RequireActions(character);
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

    /// <summary>받은 상태 목록을 검사해 저장할 값을 만든다(명세 15 §4.13∼§4.15). 이름이 같은 상태의 감지 키·감지 줄은 남긴다</summary>
    List<PresetState>? BuildStates(PresetSetting preset, StateLine?[] lines)
    {
        if (string.IsNullOrEmpty(preset.Character)) throw new McpException("캐릭터가 정해지지 않은 프리셋은 쓸 수 없습니다");
        var character = FindCharacter(preset.Character);
        if (!IsTarget(preset)) throw new McpException("states는 애니메이터로 움직이는 프리셋에만 쓸 수 있습니다(이 프리셋은 트래킹)");
        RequireActions(character);
        if (lines.Length > PresetState.MaxStates) throw new McpException($"상태는 \"기본\"을 포함해 {PresetState.MaxStates}개까지입니다");

        var old = preset.States ?? [];
        var result = new List<PresetState>();
        var problems = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i] is not { } line) { problems.Add($"{i + 1}번째 상태: 빈 항목입니다"); continue; }
            var stored = old.FirstOrDefault(o => o.Name == line.Name?.Trim());
            result.Add(line.ToState(character, stored, i, problems));
        }
        if (lines.Length > 0 && lines[0]?.Name?.Trim() != PresetState.DefaultName) problems.Add($"첫 상태의 이름은 \"{PresetState.DefaultName}\"이어야 합니다");
        foreach (var o in old)
            if ((o.Enter.Any(e => e.Input == PresetKey.InputKey && e.Code is >= PresetKey.DetectFirst and <= PresetKey.DetectLast) || o.Keys.Any(KeyLine.IsUserOnly))
                && !result.Any(s => s.Name == o.Name))
                problems.Add($"'{o.Name}' 상태: 화면 감지 키나 감지 줄이 있어 빼거나 이름을 바꿀 수 없습니다. 사용자가 컨트롤러의 편집 창에서 하세요");
        if (problems.Count == 0)
            for (var i = 0; i < result.Count; i++)
                if (PresetState.Problem(result, i) is { } problem) problems.Add(problem);
        if (problems.Count > 0) throw new McpException("저장하지 않았습니다.\n" + string.Join("\n", problems));
        return PresetState.ToStored(result);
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
