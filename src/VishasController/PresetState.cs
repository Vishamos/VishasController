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
