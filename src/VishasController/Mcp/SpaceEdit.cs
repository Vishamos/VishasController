using System.Text.Json;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>
/// 받은 값을 공간 프리셋 복사본에 적용하며 검사한다(명세 15 §2.11). 범위 밖 값은 자르지 않고 문제로 모은다.
/// 하나라도 문제가 있으면 호출한 쪽이 복사본을 버린다.
/// </summary>
/// <param name="preset">고칠 복사본</param>
/// <param name="faceIds">그 공간의 면 id(spaces.get)</param>
/// <param name="images">그림 목록(space_images.get)</param>
/// <param name="kinds">소품 종류 목록(space_objects.get)</param>
sealed class SpaceEdit(SpacePreset preset, IReadOnlyList<string> faceIds, IReadOnlyList<string> images, IReadOnlyList<VishamosObjectKind> kinds)
{
    public List<string> Problems { get; } = new();

    public void Faces(Dictionary<string, FaceInput>? faces)
    {
        foreach (var (id, input) in faces ?? new())
        {
            var at = $"faces.{id}";
            if (!faceIds.Contains(id)) { Problems.Add($"{at}: 이 공간에 없는 면입니다"); continue; }
            if (input == null) { Problems.Add($"{at}: 값이 비었습니다"); continue; }
            Unknown(at, input.Unknown);
            if (!preset.Faces.TryGetValue(id, out var face)) preset.Faces[id] = face = new SpaceFace();
            face.On = input.On ?? face.On;
            if (input.ImageGiven) face.Image = Image(at, input.Image, face.Image);
            face.X = Number($"{at}.x", input.X, face.X, -SpaceFace.PosLimit, SpaceFace.PosLimit);
            face.Y = Number($"{at}.y", input.Y, face.Y, -SpaceFace.PosLimit, SpaceFace.PosLimit);
            face.Z = Number($"{at}.z", input.Z, face.Z, -SpaceFace.PosLimit, SpaceFace.PosLimit);
            face.Size = Number($"{at}.size", input.Size, face.Size, SpaceFace.SizeMin, SpaceFace.SizeMax);
            face.RepeatX = Repeat($"{at}.repeat_x", input.RepeatX, face.RepeatX);
            face.RepeatY = Repeat($"{at}.repeat_y", input.RepeatY, face.RepeatY);
        }
    }

    public void Pose(PoseInput? input)
    {
        if (input == null) return;
        Unknown("pose", input.Unknown);
        var limit = (double)AxisRange.Limit;
        var pose = preset.Pose;
        pose.X = Number("pose.x", input.X, pose.X, -limit, limit);
        pose.Y = Number("pose.y", input.Y, pose.Y, -limit, limit);
        pose.Z = Number("pose.z", input.Z, pose.Z, -limit, limit);
        pose.Yaw = Number("pose.yaw", input.Yaw, pose.Yaw, -180, 180);
    }

    /// <summary>remove를 먼저 지운 뒤 objects를 차례로 고치거나 더한다</summary>
    public void Objects(ObjectInput[]? objects, string[]? remove)
    {
        var removed = new HashSet<string>();
        foreach (var uid in remove ?? [])
        {
            if (preset.Objects.RemoveAll(o => o.Uid == uid) == 0 && !removed.Contains(uid ?? "")) Problems.Add($"remove_objects {uid}: 없는 uid입니다");
            removed.Add(uid ?? "");
        }

        var seen = new HashSet<string>();
        var added = new List<SpaceObject>();
        for (var i = 0; i < (objects?.Length ?? 0); i++)
        {
            var at = $"objects {i + 1}번";
            if (objects![i] is not { } input) { Problems.Add($"{at}: 빈 항목입니다"); continue; }
            Unknown(at, input.Unknown);
            SpaceObject target;
            if (input.Uid is { } uid)
            {
                at = $"objects {i + 1}번(uid {uid})";
                if (preset.Objects.FirstOrDefault(o => o.Uid == uid) is not { } found) { Problems.Add($"{at}: 없는 uid입니다"); continue; }
                if (!seen.Add(uid)) { Problems.Add($"{at}: 같은 uid가 두 번 있습니다"); continue; }
                if (input.Preset != null && input.Preset != found.Preset) { Problems.Add($"{at}: 소품 종류는 바꿀 수 없습니다(지우고 추가하세요)"); continue; }
                target = found;
            }
            else
            {
                if (input.Preset is not { Length: > 0 } kind || !kinds.Any(k => k.Id == kind)) { Problems.Add($"{at}: preset이 없거나 소품 종류 목록에 없습니다"); continue; }
                target = new SpaceObject { Preset = kind };
                added.Add(target);
            }
            Change(at, target, input);
        }

        if (preset.Objects.Count + added.Count > SpaceObject.MaxCount) { Problems.Add($"소품은 {SpaceObject.MaxCount}개까지입니다"); return; }
        foreach (var o in added)
        {
            o.Uid = preset.NewUid();
            preset.Objects.Add(o);
        }
    }

    void Change(string at, SpaceObject o, ObjectInput input)
    {
        o.On = input.On ?? o.On;
        var image = input.ImageGiven ? Image(at, input.Image, o.Image) : o.Image;
        if (image != null && image != o.Image && kinds.FirstOrDefault(k => k.Id == o.Preset) is not { Image: true })
            Problems.Add($"{at}: 그림을 고를 수 없는 소품입니다");
        o.Image = image;
        o.X = Number($"{at}.x", input.X, o.X, -SpaceObject.PosLimit, SpaceObject.PosLimit);
        o.Y = Number($"{at}.y", input.Y, o.Y, -SpaceObject.PosLimit, SpaceObject.PosLimit);
        o.Z = Number($"{at}.z", input.Z, o.Z, -SpaceObject.PosLimit, SpaceObject.PosLimit);
        o.Rx = Number($"{at}.rx", input.Rx, o.Rx, -180, 180);
        o.Ry = Number($"{at}.ry", input.Ry, o.Ry, -180, 180);
        o.Rz = Number($"{at}.rz", input.Rz, o.Rz, -180, 180);
        o.Size = Number($"{at}.size", input.Size, o.Size, SpaceObject.SizeMin, SpaceObject.SizeMax);
    }

    /// <summary>받은 그림 이름(null은 없음). 목록에 없는 이름은 지금 값과 같을 때만 받는다</summary>
    string? Image(string at, string? name, string? current)
    {
        if (name != null && name != current && !images.Contains(name)) Problems.Add($"{at}.image: 그림 목록에 없는 파일입니다");
        return name;
    }

    double Number(string at, double? input, double current, double min, double max)
    {
        if (input is not { } v) return current;
        if (double.IsFinite(v) && v >= min && v <= max) return v;
        Problems.Add($"{at}: {min}∼{max} 범위를 벗어났습니다");
        return current;
    }

    int Repeat(string at, double? input, int current)
    {
        if (input is not { } v) return current;
        if (v >= 1 && v <= SpaceFace.RepeatMax && v == Math.Floor(v)) return (int)v;
        Problems.Add($"{at}: 1∼{SpaceFace.RepeatMax}의 정수여야 합니다");
        return current;
    }

    void Unknown(string at, Dictionary<string, JsonElement>? unknown)
    {
        if (unknown is { Count: > 0 }) Problems.Add($"{at}: 모르는 이름입니다 ({string.Join(", ", unknown.Keys)})");
    }
}
