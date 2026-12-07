namespace VishasController.Detect;

/// <summary>묶음 종류(명세 08 §4.2). 토글: 항목마다 영역, 전환: 묶음에 영역 하나.</summary>
public enum GroupKind { Toggle, Switch }

/// <summary>감지 항목 하나. 영역은 토글 묶음에서만 쓴다.</summary>
public sealed class DetectItem
{
    public string Name { get; set; } = "";
    /// <summary>감지 키(F13∼F24, 가상 키 코드 124∼135). null이면 비움: 아무것도 보내지 않는다(명세 08 §4.11a)</summary>
    public int? Key { get; set; }
    /// <summary>[x, y, 폭, 높이] 캔버스 픽셀(§4.6)</summary>
    public int[]? Region { get; set; }
}

/// <summary>감지 묶음 하나(명세 08 §4.1)</summary>
public sealed class DetectGroup
{
    public string Name { get; set; } = "";
    /// <summary>"(없음)"의 감지 키(§4.11a). null이면 비움</summary>
    public int? NoneKey { get; set; }
    public GroupKind Kind { get; set; } = GroupKind.Toggle;
    public int ConfirmFrames { get; set; } = 2;      // 1∼10
    public double MinScore { get; set; } = 0.30;     // 0.00∼1.00
    public double MinMargin { get; set; } = 0.10;    // 0.00∼0.50
    /// <summary>전환 묶음의 영역</summary>
    public int[]? Region { get; set; }
    public List<DetectItem> Items { get; set; } = new();

    /// <summary>항목 i가 비교할 영역. 영역이 없거나 형식이 틀리면 null</summary>
    public int[]? RegionOf(int i)
    {
        var r = Kind == GroupKind.Switch ? Region : Items[i].Region;
        return r is { Length: 4 } && r[2] > 0 && r[3] > 0 ? r : null;
    }
}

/// <summary>감시 장면 하나의 감지 설정(detect.json, 명세 08 §4.9)</summary>
public sealed class DetectConfig
{
    public List<DetectGroup> Groups { get; set; } = new();

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// 이름 글자 규칙(§4.5): 1∼32자, 파일 이름에 못 쓰는 글자·제어 문자·앞뒤 공백·끝 점 불가,
    /// Windows 예약 이름 불가(첫 점 앞부분 기준이라 CON.png도 예약)
    /// </summary>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 32 && name == name.Trim()
        && name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) < 0
        && !name.Any(char.IsControl)
        && !name.EndsWith('.')
        && !ReservedNames.Contains(name.Split('.')[0].TrimEnd());

    /// <summary>읽은 값을 범위 안으로 고치고 못 쓰는 항목을 뺀다. 파일은 사용자 입력으로 취급한다</summary>
    public void Sanitize()
    {
        Groups = (Groups ?? new()).Where(g => g != null && IsValidName(g.Name)).ToList();
        foreach (var g in Groups)
        {
            g.ConfirmFrames = Math.Clamp(g.ConfirmFrames, 1, 10);
            g.MinScore = double.IsFinite(g.MinScore) ? Math.Clamp(g.MinScore, 0, 1) : 0.30;
            g.MinMargin = double.IsFinite(g.MinMargin) ? Math.Clamp(g.MinMargin, 0, 0.5) : 0.10;
            g.Items = (g.Items ?? new()).Where(i => i != null && IsValidName(i.Name)).ToList();
        }
        // 감지 키: 범위 밖이거나 감시 장면 안에서 겹치면 뒤의 것을 빈 값으로 본다(§4.11a)
        var used = new HashSet<int>();
        int? Check(int? key) => key is { } k && k >= PresetKey.DetectFirst && k <= PresetKey.DetectLast && used.Add(k) ? k : null;
        foreach (var g in Groups)
        {
            foreach (var i in g.Items) i.Key = Check(i.Key);
            g.NoneKey = Check(g.NoneKey);
        }
    }

    /// <summary>이름이 겹치면 뒤에 _1, _2…를 붙인다(§4.4). 묶음은 감시 장면 안에서, 항목은 묶음 안에서 본다</summary>
    public void DedupeNames()
    {
        Dedupe(Groups.Select(g => g.Name).ToList(), (i, n) => Groups[i].Name = n);
        foreach (var g in Groups)
            Dedupe(g.Items.Select(i => i.Name).ToList(), (i, n) => g.Items[i].Name = n);
    }

    static void Dedupe(List<string> names, Action<int, string> set)
    {
        var used = new HashSet<string>();
        for (int i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (!used.Add(name))
            {
                int n = 1;
                while (!used.Add($"{name}_{n}")) n++;
                set(i, $"{name}_{n}");
            }
        }
    }
}
