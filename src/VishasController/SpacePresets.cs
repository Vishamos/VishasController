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

/// <summary>소품 하나(Vishamos 규약 §2.8, 명세 12 §4.5). 범위를 벗어난 값은 Normalize가 자른다</summary>
public sealed class SpaceObject
{
    public const int MaxCount = 32;
    public const double PosLimit = 100;
    public const double SizeMin = 0.1;
    public const double SizeMax = 200;

    public string Uid { get; set; } = "";
    public string Preset { get; set; } = "";   // 소품 종류 id(space_objects.get의 id)
    public bool On { get; set; } = true;
    public string? Image { get; set; }         // null은 그림 없음
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Rx { get; set; }
    public double Ry { get; set; }
    public double Rz { get; set; }
    public double Size { get; set; } = 1;

    public SpaceObject Clone() => (SpaceObject)MemberwiseClone();

    /// <summary>규약의 uid 형식: 영문·숫자·_·-, 1∼32자</summary>
    public static bool ValidUid(string? uid) =>
        !string.IsNullOrEmpty(uid) && uid.Length <= 32 && uid.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-');

    public void Normalize()
    {
        Preset ??= "";
        if (string.IsNullOrEmpty(Image)) Image = null;
        X = Fix(X, -PosLimit, PosLimit, 0);
        Y = Fix(Y, -PosLimit, PosLimit, 0);
        Z = Fix(Z, -PosLimit, PosLimit, 0);
        Rx = Wrap(Rx);
        Ry = Wrap(Ry);
        Rz = Wrap(Rz);
        Size = Fix(Size, SizeMin, SizeMax, 1);
    }

    static double Fix(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    static double Wrap(double v) => double.IsFinite(v) ? ((Math.Round(v) + 180) % 360 + 360) % 360 - 180 : 0;

    /// <summary>space_objects_set의 한 항목(preset과 모든 값, 규약 §2.8)</summary>
    public JsonObject ToJson() => new()
    {
        ["preset"] = Preset, ["on"] = On, ["image"] = Image, ["x"] = X, ["y"] = Y, ["z"] = Z, ["rx"] = Rx, ["ry"] = Ry, ["rz"] = Rz, ["size"] = Size,
    };

    /// <summary>space_objects 부분 수정에 넣을 값 하나. 모르는 키는 null</summary>
    public JsonNode? ValueOf(string key) => key switch
    {
        "on" => On, "image" => Image, "x" => X, "y" => Y, "z" => Z, "rx" => Rx, "ry" => Ry, "rz" => Rz, "size" => Size, _ => null,
    };
}

/// <summary>공간 프리셋(명세 12 §5.1c): 한 공간의 배경 면 설정과 캐릭터 위치에 이름을 붙인 것</summary>
public sealed class SpacePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString();   // 바뀌지 않는 id
    public string Name { get; set; } = "";
    public string Space { get; set; } = "";
    public Dictionary<string, SpaceFace> Faces { get; set; } = new();   // 면 id → 여덟 값
    public SpacePoseSetting Pose { get; set; } = new();
    public List<SpaceObject> Objects { get; set; } = new();   // 소품(명세 12 §4.2). 배열 순서가 화면 목록 순서
    public int NextObjectNumber { get; set; } = 1;           // 다음 uid의 번호(o1, o2…). 지운 번호를 다시 쓰지 않는다(§4.5)
    public bool Favorite { get; set; }                       // 덱에 보이기(명세 16 §3.5)

    /// <summary>화면에 보일 소품 이름 "&lt;종류 id&gt; &lt;번호&gt;". 번호는 같은 종류 안의 순서(명세 12 §4.7). 공간 설정 팝업과 덱이 함께 쓴다</summary>
    public string ObjectName(int index) => $"{Objects[index].Preset} {Objects.Take(index + 1).Count(o => o.Preset == Objects[index].Preset)}";

    /// <summary>새 소품 uid를 정한다("o번호", 지금 있는 uid와 겹치면 건너뜀)</summary>
    public string NewUid()
    {
        string uid;
        do uid = $"o{NextObjectNumber++}";
        while (Objects.Any(o => o.Uid == uid));
        return uid;
    }

    public void Normalize()
    {
        if (string.IsNullOrEmpty(Id)) Id = Guid.NewGuid().ToString();
        Name ??= "";
        Space ??= "";
        Faces = Faces?.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
        foreach (var f in Faces.Values) f.Normalize();
        Pose ??= new();
        Pose.Normalize();
        // 형식이 틀린 uid·겹치는 uid·상한 넘는 소품은 버린다(규약 §2.8은 하나라도 틀리면 전체를 거부하므로)
        var seen = new HashSet<string>();
        Objects = Objects?.Where(o => o != null && SpaceObject.ValidUid(o.Uid) && seen.Add(o.Uid)).Take(SpaceObject.MaxCount).ToList() ?? new();
        foreach (var o in Objects) o.Normalize();
        var max = Objects.Select(o => o.Uid.Length > 1 && o.Uid[0] == 'o' && int.TryParse(o.Uid.AsSpan(1), out var n) ? n : 0).DefaultIfEmpty(0).Max();
        NextObjectNumber = Math.Max(Math.Max(NextObjectNumber, max + 1), 1);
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

/// <summary>공간 설정 팝업의 소품 슬라이더 범위(명세 12 §4.8). 모든 공간·소품에 같이 쓴다</summary>
public sealed class ObjectRangeSettings
{
    public const decimal PosLimit = 100m;
    public const decimal PosGap = 0.5m;
    public const decimal SizeMin = 0.1m;
    public const decimal SizeMax = 200m;
    public const decimal SizeGap = 0.5m;

    public FaceAxisRange X { get; set; } = DefaultPos();
    public FaceAxisRange Y { get; set; } = DefaultPos();
    public FaceAxisRange Z { get; set; } = DefaultPos();
    public FaceAxisRange Size { get; set; } = DefaultSize();

    static FaceAxisRange DefaultPos() => new() { Min = -10, Max = 10 };
    static FaceAxisRange DefaultSize() => new() { Min = 0.1m, Max = 10 };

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
        FaceRangeSettings faceRange, ObjectRangeSettings objectRange, List<PresetSetting> synapsePresets, Action save)
    {
        _presets = presets;
        _origins = origins;
        _last = last;
        FaceRange = faceRange;
        ObjectRange = objectRange;
        _synapsePresets = synapsePresets;
        _save = save;
    }

    /// <summary>목록·이름·지금 쓰는 것이 바뀌었을 때(줄 표시를 다시 맞춘다)</summary>
    public event Action? Changed;

    public FaceRangeSettings FaceRange { get; }

    public ObjectRangeSettings ObjectRange { get; }

    /// <summary>Vishamos의 소품 종류 id(space_objects.get 답, 명세 12 §4.10). 못 받았으면 null. 보낼 때 없는 종류의 소품을 거르는 데 쓴다(§4.12)</summary>
    public IReadOnlyList<string>? ObjectKinds { get; set; }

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
    public SpacePreset Add(string space, Dictionary<string, SpaceFace> faces, SpacePoseSetting pose, List<SpaceObject>? objects = null, int nextObjectNumber = 1)
    {
        var names = PresetsOf(space).Select(p => p.Name).ToHashSet();
        var n = 1;
        while (names.Contains($"프리셋 {n}")) n++;
        var preset = new SpacePreset { Name = $"프리셋 {n}", Space = space, Faces = faces, Pose = pose, Objects = objects ?? new(), NextObjectNumber = nextObjectNumber };
        _presets.Add(preset);
        _save();
        Changed?.Invoke();
        return preset;
    }

    /// <summary>만든 공간 프리셋을 맨 끝에 더해 저장한다(명세 15 §2.7). originPose가 있으면 원본 위치도 기록한다. 저장에 실패하면 되돌리고 false</summary>
    public bool TryAdd(SpacePreset preset, SpacePoseSetting? originPose, Func<bool> save)
    {
        var oldOrigin = OriginPose(preset.Space);
        _presets.Add(preset);
        if (originPose != null) SetOriginPose(preset.Space, originPose);
        if (!save())
        {
            _presets.Remove(preset);
            if (originPose != null && oldOrigin == null) _origins.Remove(preset.Space);
            else if (originPose != null) _origins[preset.Space] = oldOrigin!;
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>공간 프리셋의 이름·값을 바꿔 저장한다(명세 15 §2.8). 객체는 그대로 두고, 저장에 실패하면 되돌리고 false</summary>
    public bool TryReplace(SpacePreset preset, SpacePreset values, Func<bool> save)
    {
        var old = (preset.Name, preset.Faces, preset.Pose, preset.Objects, preset.NextObjectNumber);
        (preset.Name, preset.Faces, preset.Pose, preset.Objects, preset.NextObjectNumber) = (values.Name, values.Faces, values.Pose, values.Objects, values.NextObjectNumber);
        if (!save())
        {
            (preset.Name, preset.Faces, preset.Pose, preset.Objects, preset.NextObjectNumber) = old;
            return false;
        }
        Changed?.Invoke();
        return true;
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

    /// <summary>공간을 다시 연결했을 때(옛 id, 새 id). 저장하기 전에 알려 사용자 선택 값도 함께 바꾼다(§7.8)</summary>
    public event Action<string, string>? Relinked;

    /// <summary>저장된 설정이 가리키는 공간 id 전부(§7.4). 목록에 없는 것을 "매칭 안 됨"으로 보이는 데 쓴다</summary>
    public IReadOnlyList<string> StoredSpaces(DeckSettings deck) =>
        _presets.Select(p => p.Space)
            .Concat(_origins.Keys)
            .Concat(_last.Keys)
            .Concat(_synapsePresets.Select(p => p.Space))
            .Concat(deck.Spaces)
            .Concat(deck.SpaceOrigins)
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct()
            .ToList();

    /// <summary>§7.4의 저장 위치에서 from을 to로 모두 바꾸고 바로 저장한다(§7.6). Vishamos로는 보내지 않는다.
    /// to에 이미 설정이 있으면 덮어쓰지 않는다(§7.7)</summary>
    public void Relink(string from, string to, DeckSettings deck)
    {
        if (from == "" || to == "" || from == to) return;
        var keepLast = Current(to) != null;   // 프리셋을 옮기기 전에 본다. 가리키는 것이 없는 낡은 기록은 유지할 것이 없다
        // 공간 프리셋은 to에 있던 것 뒤에 오도록 목록 맨 뒤로 옮긴다
        var moved = _presets.Where(p => p.Space == from).ToList();
        _presets.RemoveAll(p => p.Space == from);
        foreach (var p in moved) p.Space = to;
        _presets.AddRange(moved);
        if (_origins.Remove(from, out var pose)) _origins.TryAdd(to, pose);
        if (_last.Remove(from, out var lastId) && !keepLast) _last[to] = lastId;
        foreach (var p in _synapsePresets.Where(p => p.Space == from)) p.Space = to;
        Rename(deck.Spaces, from, to);
        Rename(deck.SpaceOrigins, from, to);
        Relinked?.Invoke(from, to);
        _save();
        Changed?.Invoke();
    }

    /// <summary>즐겨찾기 목록의 id를 바꾼다. to가 이미 있으면 하나만 남긴다</summary>
    static void Rename(List<string> list, string from, string to)
    {
        var i = list.IndexOf(from);
        if (i < 0) return;
        if (list.Contains(to)) list.RemoveAt(i);
        else list[i] = to;
    }

    /// <summary>시냅스 프리셋 줄의 공간 글자: `room`, `room › 왕좌의 방`(§5.5c)</summary>
    public string Describe(PresetSetting p) =>
        p.SpacePresetId != "" && Find(p.SpacePresetId) is { } sp && sp.Space == p.Space ? $"{p.Space} › {sp.Name}" : p.Space;

    /// <summary>`space`가 든 config.set의 내용을 채운다(명세 12 §5.4a·§5.0c). 면·위치·소품을 넣는다.
    /// list는 받은 공간 목록(못 받았으면 null). 목록을 모르면 공간 프리셋은 저장된 면 전부, 원본은 면 없이 보낸다(§5.4b).
    /// fromPopup은 공간 설정 팝업에서 적용했을 때(투명 공간이 아닌 것을 안다)</summary>
    public void AddSpaceTo(JsonObject data, string space, IReadOnlyList<VishamosSpace>? list, bool fromPopup = false)
    {
        data["space"] = space;
        var faces = list?.FirstOrDefault(s => s.Id == space)?.Faces;
        // 면이 없는 공간은 공간 프리셋이 없고 팝업에서 적용한 것도 아니면 공간만 보낸다:
        // 투명 공간일 수 있어 보내면 거부 경고가 남는다(§5.0c)
        if (list != null && faces is not { Count: > 0 } && !fromPopup && !PresetsOf(space).Any()) return;
        var faceJson = new JsonObject();
        if (Current(space) is { } preset)
        {
            foreach (var (id, face) in preset.Faces)
                if (faces == null || faces.Contains(id)) faceJson[id] = face.ToJson();
            if (faceJson.Count > 0) data["space_faces"] = faceJson;
            data["space_pose"] = preset.Pose.ToJson();
            data["space_objects_set"] = ObjectsJson(preset);
            return;
        }
        // 원본: 면 값을 null로 보내 그 면을 처음 상태로 되돌린다(§5.4c, 규약 §2.7). JsonObject는 null 값도 그대로 쓴다
        foreach (var id in faces ?? [])
            faceJson[id] = null;
        if (faceJson.Count > 0) data["space_faces"] = faceJson;
        if (OriginPose(space) is { } pose) data["space_pose"] = pose.ToJson();
        if (list != null) data["space_objects_set"] = new JsonObject();   // 원본에는 소품이 없다: 모두 치운다(명세 12 §4.3). 목록을 모르면 투명 공간인지 몰라 보내지 않는다
    }

    /// <summary>space_objects_set에 넣을 소품 전체(§4.12). 종류 목록을 받았으면 목록에 없는 종류의 소품은 뺀다(저장값은 그대로)</summary>
    public JsonObject ObjectsJson(SpacePreset preset)
    {
        var json = new JsonObject();
        foreach (var o in preset.Objects)
            if (ObjectKinds == null || ObjectKinds.Contains(o.Preset)) json[o.Uid] = o.ToJson();
        return json;
    }
}
