using System.Text.Json.Nodes;
using VishasController.Net;

namespace VishasController;

/// <summary>배경 면 한 장의 설정(Vishamos 규약 §2.7 여덟 값). 범위를 벗어난 값은 Normalize가 자른다(명세 12 §5.6)</summary>
public sealed class SpaceFace
{
    public const double PosLimit = 100;
    public const double SizeMin = 0.1;
    public const double SizeMax = 200;
    public const int RepeatMax = 100;

    public bool On { get; set; } = true;
    public string? Image { get; set; }   // null은 공간의 원래 면
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Size { get; set; } = 10;
    public int RepeatX { get; set; } = 1;
    public int RepeatY { get; set; } = 1;

    public SpaceFace Clone() => (SpaceFace)MemberwiseClone();

    public void Normalize()
    {
        if (string.IsNullOrEmpty(Image)) Image = null;
        X = Fix(X, -PosLimit, PosLimit, 0);
        Y = Fix(Y, -PosLimit, PosLimit, 0);
        Z = Fix(Z, -PosLimit, PosLimit, 0);
        Size = Fix(Size, SizeMin, SizeMax, 10);
        RepeatX = Math.Clamp(RepeatX, 1, RepeatMax);
        RepeatY = Math.Clamp(RepeatY, 1, RepeatMax);
    }

    static double Fix(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>space_faces의 한 면에 넣을 여덟 값(규약 §2.7)</summary>
    public JsonObject ToJson() => new()
    {
        ["on"] = On, ["image"] = Image, ["x"] = X, ["y"] = Y, ["z"] = Z, ["size"] = Size, ["repeat_x"] = RepeatX, ["repeat_y"] = RepeatY,
    };
}

/// <summary>캐릭터 위치(space_pose 네 값). 미터와 도</summary>
public sealed class SpacePoseSetting
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Yaw { get; set; }

    public SpacePoseSetting Clone() => (SpacePoseSetting)MemberwiseClone();

    /// <summary>x·y·z는 ±10(명세 12 §2.4)으로 자르고 소수 둘째 자리로, yaw는 정수로 반올림해 −180∼180으로 감는다</summary>
    public void Normalize()
    {
        var limit = (double)AxisRange.Limit;
        X = Fix(X, limit);
        Y = Fix(Y, limit);
        Z = Fix(Z, limit);
        Yaw = double.IsFinite(Yaw) ? ((Math.Round(Yaw) + 180) % 360 + 360) % 360 - 180 : 0;
    }

    static double Fix(double v, double limit) => double.IsFinite(v) ? Math.Round(Math.Clamp(v, -limit, limit), 2) : 0;

    public static SpacePoseSetting From(VishamosSpacePose p)
    {
        var pose = new SpacePoseSetting { X = p.X, Y = p.Y, Z = p.Z, Yaw = p.Yaw };
        pose.Normalize();
        return pose;
    }

    public JsonObject ToJson() => new() { ["x"] = X, ["y"] = Y, ["z"] = Z, ["yaw"] = Yaw };
}

/// <summary>공간 프리셋(명세 12 §5.1c): 한 공간의 배경 면 설정과 캐릭터 위치에 이름을 붙인 것</summary>
public sealed class SpacePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString();   // 바뀌지 않는 id
    public string Name { get; set; } = "";
    public string Space { get; set; } = "";
    public Dictionary<string, SpaceFace> Faces { get; set; } = new();   // 면 id → 여덟 값
    public SpacePoseSetting Pose { get; set; } = new();

    public void Normalize()
    {
        if (string.IsNullOrEmpty(Id)) Id = Guid.NewGuid().ToString();
        Name ??= "";
        Space ??= "";
        Faces = Faces?.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
        foreach (var f in Faces.Values) f.Normalize();
        Pose ??= new();
        Pose.Normalize();
    }
}

/// <summary>배경 면 슬라이더 한 값의 최소·최대</summary>
public sealed class FaceAxisRange
{
    public decimal Min { get; set; }
    public decimal Max { get; set; }
}

/// <summary>공간 설정 팝업의 배경 면 슬라이더 범위(명세 12 §5.2g). 모든 공간·면에 같이 쓴다</summary>
public sealed class FaceRangeSettings
{
    public const decimal PosLimit = 100m;
    public const decimal PosGap = 0.5m;
    public const decimal SizeMin = 0.1m;
    public const decimal SizeMax = 200m;
    public const decimal SizeGap = 1m;

    public FaceAxisRange X { get; set; } = DefaultPos();
    public FaceAxisRange Y { get; set; } = DefaultPos();
    public FaceAxisRange Z { get; set; } = DefaultPos();
    public FaceAxisRange Size { get; set; } = DefaultSize();

    static FaceAxisRange DefaultPos() => new() { Min = -10, Max = 10 };
    static FaceAxisRange DefaultSize() => new() { Min = 1, Max = 30 };

    static bool Valid(FaceAxisRange? r, decimal min, decimal max, decimal gap) => r != null && r.Min >= min && r.Max <= max && r.Max - r.Min >= gap;

    /// <summary>파일에서 읽은 범위가 없거나 틀리면 그 값만 기본값으로 바꾼다</summary>
    public void Normalize()
    {
        if (!Valid(X, -PosLimit, PosLimit, PosGap)) X = DefaultPos();
        if (!Valid(Y, -PosLimit, PosLimit, PosGap)) Y = DefaultPos();
        if (!Valid(Z, -PosLimit, PosLimit, PosGap)) Z = DefaultPos();
        if (!Valid(Size, SizeMin, SizeMax, SizeGap)) Size = DefaultSize();
    }
}

/// <summary>
/// 공간 프리셋 목록과 공간별 원본 위치·마지막에 쓴 것(명세 12 §5.1, §5.6). settings.json의 목록을 그대로 쓴다.
/// `space`가 든 config.set을 만드는 모든 경로가 <see cref="AddSpaceTo"/> 한 곳을 지난다(§5.4a). UI 스레드에서만 쓴다.
/// </summary>
public sealed class SpacePresetBook
{
    readonly List<SpacePreset> _presets;
    readonly Dictionary<string, SpacePoseSetting> _origins;   // 공간 id → 원본 위치(§5.1d). 기록이 없으면 없음
    readonly Dictionary<string, string> _last;                // 공간 id → 마지막에 쓴 공간 프리셋 id(§5.1e). 없으면 원본
    readonly List<PresetSetting> _synapsePresets;             // 지운 공간 프리셋을 가리키던 시냅스 프리셋을 원본으로 돌릴 때 쓴다(§5.3e)
    readonly Action _save;

    public SpacePresetBook(List<SpacePreset> presets, Dictionary<string, SpacePoseSetting> origins, Dictionary<string, string> last,
        FaceRangeSettings faceRange, List<PresetSetting> synapsePresets, Action save)
    {
        _presets = presets;
        _origins = origins;
        _last = last;
        FaceRange = faceRange;
        _synapsePresets = synapsePresets;
        _save = save;
    }

    /// <summary>목록·이름·지금 쓰는 것이 바뀌었을 때(줄 표시를 다시 맞춘다)</summary>
    public event Action? Changed;

    public FaceRangeSettings FaceRange { get; }

    public void Save() => _save();

    public void RaiseChanged() => Changed?.Invoke();

    public IEnumerable<SpacePreset> PresetsOf(string space) => _presets.Where(p => p.Space == space);

    public SpacePreset? Find(string id) => id == "" ? null : _presets.FirstOrDefault(p => p.Id == id);

    /// <summary>그 공간에서 지금 쓰는 공간 프리셋. 원본이거나 가리키는 것이 없으면 null</summary>
    public SpacePreset? Current(string space) =>
        _last.TryGetValue(space, out var id) && Find(id) is { } p && p.Space == space ? p : null;

    /// <summary>그 공간에서 지금 쓰는 것을 바꾼다(""은 원본). 다른 공간의 프리셋이거나 없으면 원본. 바뀌면 바로 저장한다</summary>
    public void SetCurrent(string space, string presetId)
    {
        if (presetId != "" && Find(presetId)?.Space != space) presetId = "";
        if (_last.GetValueOrDefault(space, "") == presetId) return;
        if (presetId == "") _last.Remove(space);
        else _last[space] = presetId;
        _save();
        Changed?.Invoke();
    }

    public SpacePoseSetting? OriginPose(string space) => _origins.GetValueOrDefault(space);

    /// <summary>원본 위치를 기록한다. 저장은 호출한 쪽이 한다</summary>
    public void SetOriginPose(string space, SpacePoseSetting pose) => _origins[space] = pose;

    /// <summary>"프리셋 N"(겹치지 않는 가장 작은 수)으로 공간 프리셋을 맨 끝에 더하고 바로 저장한다(§5.3c)</summary>
    public SpacePreset Add(string space, Dictionary<string, SpaceFace> faces, SpacePoseSetting pose)
    {
        var names = PresetsOf(space).Select(p => p.Name).ToHashSet();
        var n = 1;
        while (names.Contains($"프리셋 {n}")) n++;
        var preset = new SpacePreset { Name = $"프리셋 {n}", Space = space, Faces = faces, Pose = pose };
        _presets.Add(preset);
        _save();
        Changed?.Invoke();
        return preset;
    }

    /// <summary>공간 프리셋을 지운다. 쓰던 것이면 원본으로, 그것을 가리키던 시냅스 프리셋은 그 공간의 원본으로 돌리고 바로 저장한다(§5.3e)</summary>
    public void Delete(string id)
    {
        if (_presets.RemoveAll(p => p.Id == id) == 0) return;
        foreach (var key in _last.Where(kv => kv.Value == id).Select(kv => kv.Key).ToList()) _last.Remove(key);
        foreach (var p in _synapsePresets.Where(p => p.SpacePresetId == id)) p.SpacePresetId = "";
        _save();
        Changed?.Invoke();
    }

    /// <summary>시냅스 프리셋 줄의 공간 글자: `room`, `room › 왕좌의 방`(§5.5c)</summary>
    public string Describe(PresetSetting p) =>
        p.SpacePresetId != "" && Find(p.SpacePresetId) is { } sp && sp.Space == p.Space ? $"{p.Space} › {sp.Name}" : p.Space;

    /// <summary>`space`가 든 config.set의 내용을 채운다(명세 12 §5.4a). 편집할 수 있는 공간이면 면과 위치도 넣는다.
    /// list는 받은 공간 목록(못 받았으면 null). 목록을 모르면 공간 프리셋은 저장된 면 전부, 원본은 면 없이 보낸다(§5.4b)</summary>
    public void AddSpaceTo(JsonObject data, string space, IReadOnlyList<VishamosSpace>? list)
    {
        data["space"] = space;
        var faces = list?.FirstOrDefault(s => s.Id == space)?.Faces;
        if (list != null && faces is not { Count: > 0 }) return;   // 수정할 수 없는 공간(none, stage)은 공간만
        var faceJson = new JsonObject();
        if (Current(space) is { } preset)
        {
            foreach (var (id, face) in preset.Faces)
                if (faces == null || faces.Contains(id)) faceJson[id] = face.ToJson();
            if (faceJson.Count > 0) data["space_faces"] = faceJson;
            data["space_pose"] = preset.Pose.ToJson();
            return;
        }
        // 원본: 규약에 처음 상태로 되돌리는 방법이 없어 그림만 비운다(§5.4c). on은 마지막 상태로 남는다
        foreach (var id in faces ?? [])
            faceJson[id] = new JsonObject { ["image"] = null };
        if (faceJson.Count > 0) data["space_faces"] = faceJson;
        if (OriginPose(space) is { } pose) data["space_pose"] = pose.ToJson();
    }
}
