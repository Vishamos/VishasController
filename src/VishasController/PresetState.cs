namespace VishasController;

/// <summary>상태에 들어가는 키 하나(명세 11 §2.29). 감지 키는 PresetKey처럼 Input이 "key"이고 코드가 F13∼F24</summary>
public sealed class StateEnter
{
    public string Input { get; set; } = PresetKey.InputKey;   // key | mouse
    public int Code { get; set; }

    public bool Same(StateEnter other) => Input == other.Input && Code == other.Code;
}

/// <summary>프리셋의 상태 하나(명세 11 §2.27∼§2.35g). 목록의 첫 항목이 "기본"이다</summary>
public sealed class PresetState
{
    public const string DefaultName = "기본";
    public const string CommonName = "공통";   // 공통 탭 이름. 상태 이름으로 쓸 수 없다
    public const int MaxName = 64;
    public const int MaxStates = 32;
    public const int MaxEnter = 8;
    public const int MaxLines = 64;            // 한 상태의 동작 줄, 무기 기능 줄 각각

    public string Name { get; set; } = "";
    public List<StateEnter> Enter { get; set; } = new();
    public bool WeaponSet { get; set; }        // false면 "그대로"
    public string? Weapon { get; set; }        // null은 맨손
    public string? SubWeapon { get; set; }     // null은 없음
    public bool PoseSet { get; set; }          // false면 "그대로"(무기를 정했으면 "기본 포즈")
    public string? Pose { get; set; }          // null은 포즈 없음
    public bool LookLock { get; set; }
    public bool MoveLock { get; set; }
    public List<PresetKey> Keys { get; set; } = new();   // 동작·무기 기능 줄만(§2.35e)

    /// <summary>들어가는 키 말고 정한 것이 있는지(§2.35a)</summary>
    public bool HasValues => WeaponSet || PoseSet || LookLock || MoveLock || Keys.Count > 0;

    /// <summary>상태를 쓰는 프리셋인지. 아니면("기본"만 있고 비어 있음) 빈 states를 보낸다(§2.35a)</summary>
    public static bool InUse(IReadOnlyList<PresetState>? states) => states is { Count: > 0 } && (states.Count > 1 || states[0].HasValues);

    /// <summary>상태의 무기·포즈를 키 줄 모양으로. 편집 창의 목록 만들기에 쓴다</summary>
    public PresetKey WeaponKey() =>
        new() { Do = PresetKey.DoWeapon, Weapon = Weapon, SubWeapon = SubWeapon, PoseSet = PoseSet, Pose = Pose };

    /// <summary>저장 전 검사(명세 11 §2.35a, §2.35f): states의 i번째에 문제가 있으면 안내, 없으면 null. 편집 창과 MCP가 같이 쓴다</summary>
    public static string? Problem(IReadOnlyList<PresetState> states, int i)
    {
        var s = states[i];
        var before = states.Take(i).ToList();
        if (s.Name == "") return $"{i + 1}번째 상태: 이름을 넣으세요";
        if (s.Name.Length > MaxName) return $"{s.Name[..20]}…: 이름은 {MaxName}자까지입니다";
        if (s.Name == CommonName || before.Any(o => o.Name == s.Name)) return $"{s.Name}: 이름이 다른 상태와 겹칩니다";
        if (InUse(states) && s.Enter.Count == 0) return i == 0 ? "기본으로 돌아올 키를 넣으세요" : $"{s.Name}: 들어가는 키를 넣으세요";
        if (s.Enter.Count > MaxEnter) return $"{s.Name}: 들어가는 키는 {MaxEnter}개까지입니다";
        if (before.FirstOrDefault(o => o.Enter.Any(a => s.Enter.Any(a.Same))) is { } other) return $"{s.Name}: '{other.Name}' 상태와 들어가는 키가 겹칩니다";
        if (i >= MaxStates) return $"{s.Name}: 상태는 \"기본\"을 포함해 {MaxStates}개까지입니다";
        if (s.Keys.Count(k => k.Do == PresetKey.DoAction) > MaxLines) return $"{s.Name}: 동작 줄은 {MaxLines}개까지입니다";
        if (s.Keys.Count(k => k.Do == PresetKey.DoWeaponFunc) > MaxLines) return $"{s.Name}: 무기 기능 줄은 {MaxLines}개까지입니다";
        return null;
    }

    /// <summary>저장할 값: 비어 있는 "기본" 하나뿐이면(또는 목록이 비었으면) null</summary>
    public static List<PresetState>? ToStored(List<PresetState> states) =>
        states is [] or [{ HasValues: false, Enter.Count: 0 }] ? null : states;

    public PresetState Clone()
    {
        var copy = (PresetState)MemberwiseClone();
        copy.Enter = Enter.Select(e => new StateEnter { Input = e.Input, Code = e.Code }).ToList();
        copy.Keys = Keys.Select(k => k.Clone()).ToList();
        return copy;
    }

    /// <summary>settings.json에서 읽은 상태 목록 정리: 깨진 항목을 버리고 첫 항목이 "기본"이 되게 한다(§2.35g)</summary>
    public static List<PresetState>? Normalize(List<PresetState>? states)
    {
        if (states == null) return null;
        var result = new List<PresetState>();
        var names = new HashSet<string> { CommonName };
        foreach (var s in states)
        {
            if (s == null || string.IsNullOrEmpty(s.Name) || s.Name.Length > MaxName) continue;
            s.Enter = (s.Enter ?? new()).Where(e => e != null && e.Input switch
            {
                PresetKey.InputKey => e.Code is >= 0 and <= 255,
                PresetKey.InputMouse => e.Code is >= 1 and <= 5,
                _ => false,
            }).ToList();
            s.Keys = (PresetKey.Normalize(s.Keys) ?? new()).Where(k => k.Do is PresetKey.DoAction or PresetKey.DoWeaponFunc && k.Input != PresetKey.InputGesture).ToList();
            foreach (var k in s.Keys) k.WeaponOnly = false;
            if (s.Name != DefaultName && s.Enter.Count == 0) continue;   // 들어갈 수 없는 상태는 Vishamos가 목록 전체를 거부한다
            if (result.Count == 0 && s.Name != DefaultName)
            {
                result.Add(new PresetState { Name = DefaultName });
                names.Add(DefaultName);
            }
            if (names.Add(s.Name)) result.Add(s);
        }
        return result.Count == 0 ? null : result;
    }
}
