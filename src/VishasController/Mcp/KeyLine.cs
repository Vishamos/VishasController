using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>MCP 도구가 받는 키 표 한 줄(명세 15 §4.8). 키는 숫자 코드가 아니라 이름으로 받는다</summary>
public sealed class KeyLine
{
    [JsonPropertyName("input"), Description("키 이름 또는 마우스 버튼(Mouse1∼Mouse5). 글자 키 A∼Z, 숫자 키 D0∼D9(그냥 \"1\"은 안 됨), 숫자판 NumPad0∼NumPad9, F1∼F12, Space, Enter, Tab, Escape, ShiftKey, ControlKey, Menu(Alt), Up, Down, Left, Right 등 .NET Keys 이름. F13∼F24는 쓸 수 없음")]
    public string? Input { get; set; }

    [JsonPropertyName("do"), Description("할 일: action(동작), weapon(무기 들기), move(이동, 키만 가능), weapon_func(무기 기능)")]
    public string? Do { get; set; }

    [JsonPropertyName("layer"), Description("do가 action일 때: list_actions가 준 layer")]
    public string? Layer { get; set; }

    [JsonPropertyName("state"), Description("do가 action일 때: list_actions가 준 state(같은 항목의 layer와 짝)")]
    public string? State { get; set; }

    [JsonPropertyName("type"), Description("do가 action일 때: once(한 번) 또는 hold(누르는 동안)")]
    public string? Type { get; set; }

    [JsonPropertyName("weapon"), Description("list_actions의 weapons에 있는 주무기. null은 맨손. do가 weapon이면 들 무기, do가 action이면 weapon_only가 true일 때의 조건 무기(그 밖에는 넣지 않는다)")]
    public string? Weapon { get; set; }

    [JsonPropertyName("weapon_only"), Description("do가 action일 때(선택): true면 weapon의 주무기를 들었을 때만 재생(null은 맨손), false나 생략이면 항상 재생")]
    public bool? WeaponOnly { get; set; }

    [JsonPropertyName("sub_weapon"), Description("do가 weapon일 때: 주무기와 짝인 보조무기. null은 없음")]
    public string? SubWeapon { get; set; }

    [JsonPropertyName("pose"), Description("do가 weapon일 때(선택): list_actions의 poses 중 하나. 생략이나 null이면 그 주무기의 기본 포즈")]
    public string? Pose { get; set; }

    [JsonPropertyName("no_pose"), Description("do가 weapon일 때(선택): true면 포즈 없음. pose와 함께 넣지 않는다")]
    public bool? NoPose { get; set; }

    [JsonPropertyName("direction"),Description("do가 move일 때: forward, back, left, right")]
    public string? Direction { get; set; }

    [JsonPropertyName("func"), Description("do가 weapon_func일 때: 기능 번호 1∼3. 누른 때 들고 있는 무기의 기능이 동작한다")]
    public int? Func { get; set; }

    const string MousePrefix = "Mouse";

    /// <summary>사용자만 고치는 줄: 화면 감지(F13∼F24)와 손동작(명세 15 §4.3)</summary>
    public static bool IsUserOnly(PresetKey k) =>
        k.Input == PresetKey.InputGesture || (k.Input == PresetKey.InputKey && IsDetect(k.Code));

    static bool IsDetect(int code) => code is >= PresetKey.DetectFirst and <= PresetKey.DetectLast;

    static bool IsListed(PresetKey k, VishamosCharacter c) => k.Do switch
    {
        PresetKey.DoAction => (c.ActionsPending || c.AllActions().Contains((k.Layer, k.State))) && IsConditionListed(k, c),
        PresetKey.DoWeapon => WeaponCombos.Build(c).Any(w => w.Weapon == k.Weapon && w.SubWeapon == k.SubWeapon) && IsPoseListed(k, c),
        _ => true,
    };

    /// <summary>기본 포즈(PoseSet 아님)와 포즈 없음(null)은 항상 된다</summary>
    static bool IsPoseListed(PresetKey k, VishamosCharacter c) => !k.PoseSet || k.Pose == null || c.ActionsPending || c.Poses().Contains(k.Pose);

    /// <summary>동작의 조건 무기는 조합이 아니라 주무기 목록에서 본다. 맨손(null)은 항상 된다</summary>
    static bool IsConditionListed(PresetKey k, VishamosCharacter c) =>
        !k.WeaponOnly || k.Weapon == null || WeaponCombos.MainSets(c).Any(s => s.Weapon == k.Weapon);

    /// <summary>저장된 줄을 도구 답 형식으로. 사용자만 고치는 줄은 user_only, 캐릭터 목록에 없는 동작·무기는 not_in_list를 붙인다(목록을 모르면 붙이지 않음)</summary>
    public static JsonObject ToJson(PresetKey k, VishamosCharacter? character)
    {
        var o = new JsonObject
        {
            ["input"] = k.Input switch
            {
                PresetKey.InputMouse => MousePrefix + k.Code,
                PresetKey.InputGesture => $"gesture:{k.Shape}",
                _ => KeyNames.Of(k.Code),
            },
            ["do"] = k.Do,
        };
        switch (k.Do)
        {
            case PresetKey.DoAction:
                o["layer"] = k.Layer;
                o["state"] = k.State;
                o["type"] = k.Type;
                if (k.WeaponOnly)
                {
                    o["weapon_only"] = true;
                    o["weapon"] = k.Weapon;
                }
                break;
            case PresetKey.DoWeapon:
                o["weapon"] = k.Weapon;
                o["sub_weapon"] = k.SubWeapon;
                if (k.PoseSet)
                {
                    if (k.Pose == null) o["no_pose"] = true;
                    else o["pose"] = k.Pose;
                }
                break;
            case PresetKey.DoMove:
                o["direction"] = k.Direction;
                break;
            case PresetKey.DoWeaponFunc:
                o["func"] = k.Func;
                break;
        }
        if (IsUserOnly(k)) o["user_only"] = true;
        if (character != null && !IsListed(k, character)) o["not_in_list"] = true;
        return o;
    }

    /// <summary>받은 줄을 저장 형식으로 바꾼다. 쓸 수 없으면 null과 이유(명세 15 §4.9)</summary>
    public PresetKey? ToKey(VishamosCharacter character, out string problem)
    {
        var k = new PresetKey();
        problem = ReadInput(k) ?? ReadDo(k, character) ?? "";
        return problem == "" ? k : null;
    }

    /// <summary>input 검사. 상태의 들어가는 키(StateLine)도 같이 쓴다</summary>
    internal string? ReadInput(PresetKey k)
    {
        var name = Input?.Trim() ?? "";
        if (name == "") return "input이 비었습니다";
        if (name.StartsWith(MousePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (name.Length != MousePrefix.Length + 1 || name[^1] is < '1' or > '5') return "마우스는 Mouse1∼Mouse5만 쓸 수 있습니다";
            k.Input = PresetKey.InputMouse;
            k.Code = name[^1] - '0';
            return null;
        }
        if (!KeyNames.TryParse(name, out var code)) return "모르는 키 이름입니다(숫자 키는 D0∼D9, Shift는 ShiftKey, Ctrl은 ControlKey, Alt는 Menu)";
        if (IsDetect(code)) return "F13∼F24는 화면 감지 키라 사용자가 직접 넣습니다";
        if ((Keys)code is Keys.LButton or Keys.RButton or Keys.MButton or Keys.XButton1 or Keys.XButton2) return "마우스는 Mouse1∼Mouse5로 적으세요";
        k.Code = code;
        return null;
    }

    string? ReadDo(PresetKey k, VishamosCharacter character)
    {
        k.Do = Do ?? "";
        if (k.Do != PresetKey.DoWeapon && (Pose != null || NoPose == true)) return "pose와 no_pose는 do가 weapon인 줄에만 넣습니다";
        switch (k.Do)
        {
            case PresetKey.DoAction:
                k.Layer = Layer ?? "";
                k.State = State ?? "";
                k.Type = Type ?? "";
                if (k.Type is not (PresetKey.TypeOnce or PresetKey.TypeHold)) return "type은 once나 hold여야 합니다";
                k.WeaponOnly = WeaponOnly == true;
                if (!k.WeaponOnly && Weapon != null) return "동작 줄의 weapon은 weapon_only가 true일 때만 넣습니다(항상 재생이면 weapon을 빼세요)";
                k.Weapon = Weapon;
                if (!IsConditionListed(k, character)) return "이 캐릭터의 주무기 목록에 없는 조건 무기입니다(list_actions의 weapons에서 고르세요)";
                return IsListed(k, character) ? null : "이 캐릭터의 목록에 없는 동작입니다(layer와 state를 list_actions에서 고르세요)";
            case PresetKey.DoWeapon:
                k.Weapon = Weapon;
                k.SubWeapon = SubWeapon;
                if (Pose != null && NoPose == true) return "pose와 no_pose: true는 함께 넣을 수 없습니다";
                k.PoseSet = Pose != null || NoPose == true;
                k.Pose = Pose;
                if (!IsPoseListed(k, character)) return "이 캐릭터의 목록에 없는 포즈입니다(list_actions의 poses에서 고르세요)";
                return IsListed(k, character)? null : "이 캐릭터의 목록에 없는 무기 조합입니다(list_actions의 weapons에서 고르세요)";
            case PresetKey.DoMove:
                if (k.Input != PresetKey.InputKey) return "이동에는 마우스를 쓸 수 없습니다";
                k.Direction = Direction ?? "";
                return PresetKey.Directions.Contains(k.Direction) ? null : "direction은 forward, back, left, right 중 하나여야 합니다";
            case PresetKey.DoWeaponFunc:
                k.Func = Func ?? 0;
                return k.Func is >= 1 and <= PresetKey.FuncMax ? null : $"func는 1∼{PresetKey.FuncMax}이어야 합니다";
            default:
                return "do는 action, weapon, move, weapon_func 중 하나여야 합니다";
        }
    }
}
