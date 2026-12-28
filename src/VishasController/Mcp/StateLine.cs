using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>MCP 도구가 주고받는 상태 하나(명세 15 §4.12∼§4.15)</summary>
public sealed class StateLine
{
    [JsonPropertyName("name"), Description("상태 이름. 첫 항목은 \"기본\"이어야 한다")]
    public string? Name { get; set; }

    [JsonPropertyName("enter"), Description("이 상태로 들어가는 키 이름이나 Mouse1∼Mouse5 목록(keys의 input과 같은 이름). F13∼F24는 넣을 수 없음")]
    public string?[]? Enter { get; set; }

    [JsonPropertyName("enter_detect"), Description("읽기 전용. 화면 감지로 들어가는 키. 생략하거나 get_preset이 준 그대로 넣는다. 사용자만 고친다")]
    public string?[]? EnterDetect { get; set; }

    [JsonPropertyName("weapon"), Description("이 상태에서 들 주무기(list_actions의 weapons). 생략이나 null이면 \"그대로\"(바꾸지 않음). 맨손은 bare_hands: true")]
    public string? Weapon { get; set; }

    [JsonPropertyName("sub_weapon"), Description("주무기와 짝인 보조무기. 생략이나 null은 없음. weapon이나 bare_hands: true와 함께만 넣는다")]
    public string? SubWeapon { get; set; }

    [JsonPropertyName("bare_hands"), Description("true면 맨손. weapon과 함께 넣지 않는다")]
    public bool? BareHands { get; set; }

    [JsonPropertyName("pose"), Description("list_actions의 poses 중 하나. 생략이나 null이면 정하지 않음")]
    public string? Pose { get; set; }

    [JsonPropertyName("no_pose"), Description("true면 포즈 없음. pose와 함께 넣지 않는다")]
    public bool? NoPose { get; set; }

    [JsonPropertyName("look_lock"), Description("true면 시선 잠금(마우스를 움직여도 몸이 돌지 않음)")]
    public bool? LookLock { get; set; }

    [JsonPropertyName("move_lock"), Description("true면 이동 잠금(이동 키로 걷지 않음)")]
    public bool? MoveLock { get; set; }

    [JsonPropertyName("keys"), Description("이 상태에서만 쓰는 줄. do는 action과 weapon_func만 되고 weapon_only는 넣지 않는다. 같은 입력이면 공통 keys보다 우선한다")]
    public KeyLine?[]? Keys { get; set; }

    /// <summary>저장된 상태를 도구 답 형식으로. 캐릭터 목록에 없는 무기·포즈는 상태에, 동작은 줄에 not_in_list를 붙인다</summary>
    public static JsonObject ToJson(PresetState s, VishamosCharacter? character)
    {
        var o = new JsonObject
        {
            ["name"] = s.Name,
            ["enter"] = Names(s.Enter.Where(e => !IsDetect(e))),
        };
        if (s.Enter.Any(IsDetect)) o["enter_detect"] = Names(s.Enter.Where(IsDetect));
        if (s.WeaponSet)
        {
            if (s.Weapon == null) o["bare_hands"] = true;
            else o["weapon"] = s.Weapon;
            if (s.SubWeapon != null) o["sub_weapon"] = s.SubWeapon;
        }
        if (s.PoseSet)
        {
            if (s.Pose == null) o["no_pose"] = true;
            else o["pose"] = s.Pose;
        }
        o["look_lock"] = s.LookLock;
        o["move_lock"] = s.MoveLock;
        o["keys"] = new JsonArray(s.Keys.Select(k => (JsonNode)KeyLine.ToJson(k, character)).ToArray());
        if (character != null && ((s.WeaponSet && !IsWeaponListed(s, character)) || (s.PoseSet && !IsPoseListed(s, character))))
            o["not_in_list"] = true;
        return o;
    }

    static bool IsDetect(StateEnter e) => e.Input == PresetKey.InputKey && e.Code is >= PresetKey.DetectFirst and <= PresetKey.DetectLast;

    static JsonArray Names(IEnumerable<StateEnter> enter) =>
        new(enter.Select(e => (JsonNode?)JsonValue.Create(e.Input == PresetKey.InputMouse ? $"Mouse{e.Code}" : KeyNames.Of(e.Code))).ToArray());

    static bool IsWeaponListed(PresetState s, VishamosCharacter c) =>
        WeaponCombos.Build(c).Any(w => w.Weapon == s.Weapon && w.SubWeapon == s.SubWeapon);

    static bool IsPoseListed(PresetState s, VishamosCharacter c) => s.Pose == null || c.ActionsPending || c.Poses().Contains(s.Pose);

    /// <summary>
    /// 받은 상태를 저장 형식으로 바꾼다. stored는 이름이 같은 저장된 상태이고, 그 감지로 들어가는 키와 감지 줄은 그대로 남긴다(§4.14).
    /// 문제는 problems에 상태 이름(키 줄은 줄 번호도)과 함께 더한다. 겹침·한도 검사는 PresetState.Problem이 한다.
    /// </summary>
    public PresetState ToState(VishamosCharacter character, PresetState? stored, int index, List<string> problems)
    {
        var s = new PresetState { Name = Name?.Trim() ?? "", LookLock = LookLock == true, MoveLock = MoveLock == true };
        var label = s.Name == "" || s.Name.Length > PresetState.MaxName ? $"{index + 1}번째 상태" : $"'{s.Name}' 상태";
        void Add(string problem) => problems.Add($"{label}: {problem}");

        // 문제 줄마다 label이 붙고 줄마다 처리하므로, 한도를 넘는 입력은 처리하기 전에 한 줄로 끝낸다
        var over = s.Name.Length > PresetState.MaxName ? $"이름은 {PresetState.MaxName}자까지입니다"
            : Enter?.Length > PresetState.MaxEnter ? $"들어가는 키는 {PresetState.MaxEnter}개까지입니다"
            : Keys?.Length > PresetState.MaxLines * 2 ? $"keys는 {PresetState.MaxLines * 2}줄까지입니다"
            : null;
        if (over != null)
        {
            Add(over);
            return s;
        }

        if (s.Name.Any(char.IsControl)) Add("이름에 줄바꿈을 넣을 수 없습니다");

        foreach (var name in Enter ?? [])
        {
            // 키 이름 해석은 키 줄의 input과 같은 검사를 쓴다(F13∼F24는 거부)
            var key = new PresetKey();
            if (new KeyLine { Input = name }.ReadInput(key) is { } problem) { Add($"enter의 {name}: {problem}"); continue; }
            var enter = new StateEnter { Input = key.Input, Code = key.Code };
            if (!s.Enter.Any(enter.Same)) s.Enter.Add(enter);
        }
        var detect = stored?.Enter.Where(IsDetect).ToList() ?? [];
        if (EnterDetect != null && !detect.Select(e => e.Code).ToHashSet().SetEquals(EnterDetect.Select(n => KeyNames.TryParse(n?.Trim() ?? "", out var code) ? code : -1)))
            Add("enter_detect(화면 감지로 들어가는 키)는 바꿀 수 없습니다. 사용자가 컨트롤러의 편집 창에서 하세요");
        s.Enter.AddRange(detect.Select(e => new StateEnter { Input = e.Input, Code = e.Code }));

        if (Weapon != null && BareHands == true) Add("weapon과 bare_hands: true는 함께 넣을 수 없습니다");
        s.WeaponSet = Weapon != null || BareHands == true;
        s.Weapon = Weapon;
        s.SubWeapon = SubWeapon;
        if (!s.WeaponSet && SubWeapon != null) Add("sub_weapon은 weapon과 함께 넣습니다(맨손이면 bare_hands: true)");
        else if (s.WeaponSet && !IsWeaponListed(s, character)) Add("이 캐릭터의 목록에 없는 무기 조합입니다(list_actions의 weapons에서 고르세요)");

        if (Pose != null && NoPose == true) Add("pose와 no_pose: true는 함께 넣을 수 없습니다");
        s.PoseSet = Pose != null || NoPose == true;
        s.Pose = Pose;
        if (s.PoseSet && !IsPoseListed(s, character)) Add("이 캐릭터의 목록에 없는 포즈입니다(list_actions의 poses에서 고르세요)");

        var lines = Keys ?? [];
        for (var i = 0; i < lines.Length; i++)
        {
            var problem = "빈 줄입니다";
            if (lines[i] is { } line)
            {
                if (line.Do is not (PresetKey.DoAction or PresetKey.DoWeaponFunc)) problem = "상태의 줄은 do가 action이나 weapon_func여야 합니다";
                else if (line.WeaponOnly == true) problem = "상태의 줄에는 weapon_only를 넣지 않습니다";
                else if (line.ToKey(character, out problem) is { } key)
                {
                    s.Keys.Add(key);
                    continue;
                }
            }
            problems.Add($"{label} {i + 1}번 줄: {problem}");
        }
        s.Keys.AddRange(stored?.Keys.Where(KeyLine.IsUserOnly).Select(k => k.Clone()) ?? []);
        return s;
    }
}
