using System.Text.Json.Nodes;

namespace VishasController.Net;

/// <summary>
/// 프리셋의 키 표(PresetKey 줄)를 Vishamos의 action_keys·set_keys·move_keys 세 목록으로 나눈다(명세 11 §2.14, 규약 §2).
/// 트래킹이면 set_keys만 넣는다(명세 10 §2.3a).
/// </summary>
public static class KeyLists
{
    /// <summary>
    /// 키 목록을 data에 넣는다. 비어 있어도 빈 목록으로 넣는다(명세 10 §2.3a). motion(쓰는 움직임)이 트래킹이면 set_keys만 넣는다.
    /// </summary>
    public static void AddTo(JsonObject data, IEnumerable<PresetKey> keys, string motion)
    {
        var list = keys.ToList();
        var tracking = motion == VishamosMotion.Tracking;
        if (!tracking) data["action_keys"] = ActionKeys(list);
        // 포즈를 정한 항목에만 pose를 넣는다(null은 포즈 없음, 필드가 없으면 기본 포즈. 명세 11 §2.25)
        data["set_keys"] = new JsonArray(list.Where(k => k.Do == PresetKey.DoWeapon).Select(k =>
        {
            var o = new JsonObject { ["input"] = k.Input, ["code"] = k.Code, ["weapon"] = k.Weapon, ["sub_weapon"] = k.SubWeapon };
            if (k.PoseSet) o["pose"] = k.Pose;
            return (JsonNode)o;
        }).ToArray());
        // 무기 기능은 두 움직임 모두 보낸다(빈 목록도, 명세 11 §2.20)
        data["weapon_func_keys"] = WeaponFuncKeys(list);
        if (tracking) return;
        var move = new JsonObject();
        foreach (var dir in PresetKey.Directions)   // 이동에는 마우스를 쓰지 않는다. 같은 코드는 한 번만
            move[dir] = new JsonArray(list.Where(k => k.Do == PresetKey.DoMove && k.Direction == dir && k.Input == PresetKey.InputKey)
                .Select(k => k.Code).Distinct().Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
        data["move_keys"] = move;
    }

    /// <summary>
    /// states를 data에 넣는다(애니메이터만, 빈 목록도. 명세 11 §2.35). start는 보낼 시작 무기(보내지 않으면 null)이고,
    /// 최상위 weapon·sub_weapon을 넣지 않아야 하면 true: "기본"이 무기를 정했거나(§2.35b), 시작 무기를 "기본" 상태에 넣었다(§2.35c)
    /// </summary>
    public static bool AddStates(JsonObject data, IReadOnlyList<PresetState>? states, (string? Main, string? Sub)? start)
    {
        if (states == null || !PresetState.InUse(states))
        {
            data["states"] = new JsonArray();
            return false;
        }
        var basic = states[0];
        var moved = !basic.WeaponSet && basic.PoseSet ? start : null;   // 자세만 정한 "기본"은 시작 무기를 함께 담는다
        data["states"] = new JsonArray(states.Select(s =>
        {
            var o = new JsonObject
            {
                ["id"] = s.Name,
                ["enter"] = new JsonArray(s.Enter.Select(e => (JsonNode)new JsonObject { ["input"] = e.Input, ["code"] = e.Code }).ToArray()),
            };
            if (s.WeaponSet)
            {
                o["weapon"] = s.Weapon;
                o["sub_weapon"] = s.SubWeapon;
            }
            else if (s == basic && moved is { } w)
            {
                o["weapon"] = w.Main;
                o["sub_weapon"] = w.Sub;
            }
            if (s.PoseSet) o["pose"] = s.Pose;
            o["look_lock"] = s.LookLock;
            o["move_lock"] = s.MoveLock;
            o["action_keys"] = ActionKeys(s.Keys);
            o["weapon_func_keys"] = WeaponFuncKeys(s.Keys);
            return (JsonNode)o;
        }).ToArray());
        return basic.WeaponSet || moved != null;
    }

    /// <summary>키 목록(애니메이터면 states도)만 담은 config.set data(적용한 프리셋의 키를 저장했을 때, 명세 10 §2.4c). start는 AddStates와 같다</summary>
    public static string ToJson(IEnumerable<PresetKey> keys, IReadOnlyList<PresetState>? states, string motion, (string? Main, string? Sub)? start)
    {
        var data = new JsonObject();
        AddTo(data, keys, motion);
        if (motion == VishamosMotion.Animator) AddStates(data, states, start);
        return data.ToJsonString();
    }

    // 무기 조건이 있는 항목에만 weapon을 넣고(null은 맨손), 뒤에 놓는다. Vishamos는 겹치면 뒤쪽 항목을 쓴다(명세 11 §2.22, §2.23)
    static JsonArray ActionKeys(IEnumerable<PresetKey> keys) => new(keys.Where(k => k.Do == PresetKey.DoAction).OrderBy(k => k.WeaponOnly).Select(k =>
    {
        var o = new JsonObject { ["input"] = k.Input, ["code"] = k.Code, ["layer"] = k.Layer, ["state"] = k.State, ["type"] = k.Type };
        if (k.WeaponOnly) o["weapon"] = k.Weapon;
        return (JsonNode)o;
    }).ToArray());

    // 손동작 줄은 code 없이 shape. 같은 항목은 한 번만
    static JsonArray WeaponFuncKeys(IEnumerable<PresetKey> keys) => new(keys.Where(k => k.Do == PresetKey.DoWeaponFunc).DistinctBy(k => k.FuncInput()).Select(k =>
    {
        var o = new JsonObject { ["func"] = k.Func, ["input"] = k.Input };
        if (k.Input == PresetKey.InputGesture) o["shape"] = k.Shape;
        else o["code"] = k.Code;
        return (JsonNode)o;
    }).ToArray());
}

/// <summary>키 표의 무기 줄 값: 주무기와 보조무기 조합 하나(명세 11 §2.5). null은 맨손·없음</summary>
public sealed record WeaponCombo(string? Weapon, string? SubWeapon, string Text);

/// <summary>
/// 캐릭터의 sets에서 고를 수 있는 주무기·보조무기·조합(명세 10 §1.3d). 키 표(명세 11 §2.5)가 조합을, 프리셋 편집 창(Mod-30)이 주·보조 목록을 쓴다.
/// </summary>
public static class WeaponCombos
{
    /// <summary>주무기 후보: slot이 main·both. name이 ""인 항목은 뺀다. 같은 weapon은 첫 항목만(명세 10 §1.3d)</summary>
    public static IReadOnlyList<VishamosCharacterSet> MainSets(VishamosCharacter? c) =>
        FirstPerWeapon((c?.Sets ?? []).Where(s => s.Name != "" && s.Slot is "main" or "both"));

    /// <summary>보조무기 후보: slot이 sub·both. name이 ""이거나 weapon이 null인 항목은 뺀다. 같은 weapon은 첫 항목만</summary>
    public static IReadOnlyList<VishamosCharacterSet> SubSets(VishamosCharacter? c) =>
        FirstPerWeapon((c?.Sets ?? []).Where(s => s.Name != "" && s.Weapon != null && s.Slot is "sub" or "both"));

    static IReadOnlyList<VishamosCharacterSet> FirstPerWeapon(IEnumerable<VishamosCharacterSet> sets)
    {
        var result = new List<VishamosCharacterSet>();
        foreach (var s in sets)
            if (!result.Any(x => x.Weapon == s.Weapon)) result.Add(s);
        return result;
    }

    /// <summary>가능한 조합 전부(주무기 단독, 그리고 allow_sub가 true인 주무기 + 보조무기). 같은 (주, 보조)는 첫 항목만</summary>
    public static IReadOnlyList<WeaponCombo> Build(VishamosCharacter? c)
    {
        var result = new List<WeaponCombo>();
        var subs = SubSets(c);
        foreach (var main in MainSets(c))
        {
            Add(result, new WeaponCombo(main.Weapon, null, main.Name));
            if (!main.AllowSub) continue;
            foreach (var sub in subs) Add(result, new WeaponCombo(main.Weapon, sub.Weapon, $"{main.Name} + {sub.Name}"));
        }
        return result;
    }

    static void Add(List<WeaponCombo> list, WeaponCombo combo)
    {
        if (!list.Any(x => x.Weapon == combo.Weapon && x.SubWeapon == combo.SubWeapon)) list.Add(combo);
    }
}
