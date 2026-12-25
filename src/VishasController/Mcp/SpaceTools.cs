using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>
/// AI가 부르는 공간 꾸미기 도구(명세 15 §2). 모든 일을 UI 스레드에서 한다.
/// Vishamos·OBS 답을 기다린 뒤에는 연결·창·화면 상태를 다시 확인하고, 그 뒤 저장까지는 기다림 없이 한다.
/// </summary>
/// <param name="ui">UI 스레드</param>
/// <param name="vishamos">목록·지금 상태·공간 프리셋·보내기</param>
/// <param name="obs">송출 여부 확인</param>
/// <param name="dialogOpen">공간 설정 창이나 위치 창이 열려 있는지</param>
/// <param name="save">설정 파일 저장. 실패하면 false(창을 띄우지 않음)</param>
/// <param name="log">로그 탭에 한 줄. UI 스레드에서 부른다</param>
[McpServerToolType]
public sealed class SpaceTools(SynchronizationContext ui, VishamosControl vishamos, ObsConnection obs, Func<bool> dialogOpen, Func<bool> save, Action<string> log)
{
    static readonly TimeSpan ObsTimeout = TimeSpan.FromSeconds(5);
    const int MaxNameLength = 100;

    const string TransparentNote = "투명 공간이면 소품이 나오지 않음";

    [McpServerTool(Name = "list_space_assets", ReadOnly = true, OpenWorld = false)]
    [Description("배경 면과 소품에 쓸 그림 파일 이름(images)과 소품 종류(objects: id, image는 그림을 고를 수 있는지). 부를 때마다 Vishamos에서 새로 받는다.")]
    public Task<string> ListSpaceAssets(CancellationToken ct) => Run(async () =>
    {
        RequireLinked();
        var images = vishamos.RequestAndWaitAsync(VishamosAnswer.SpaceImages, ct);
        var objects = vishamos.RequestAndWaitAsync(VishamosAnswer.SpaceObjects, ct);
        if (!await images) throw new McpException("Vishamos가 그림 목록을 5초 안에 답하지 않았습니다");
        if (!await objects) throw new McpException("Vishamos가 소품 종류 목록을 5초 안에 답하지 않았습니다");
        return new
        {
            images = vishamos.SpaceImages ?? [],
            objects = (vishamos.ObjectKinds ?? []).Select(k => new { id = k.Id, image = k.Image }).ToList(),
        };
    }, ct);

    [McpServerTool(Name = "get_space_preset", ReadOnly = true, OpenWorld = false)]
    [Description("공간 프리셋 하나의 저장된 값. faces(면 id → on, image, x, y, z, size, repeat_x, repeat_y), pose(캐릭터 위치), objects(소품, 저장 순서). on_screen은 지금 화면에 나오는 것인지(모르면 null).")]
    public Task<string> GetSpacePreset([Description("list_spaces의 space_preset_id")] string id, CancellationToken ct) =>
        Run(() => Task.FromResult<object>(Content(FindPreset(id))), ct);

    [McpServerTool(Name = "create_space_preset", Destructive = false, OpenWorld = false)]
    [Description("공간 프리셋을 새로 만들어 저장한다. 적용하지는 않는다(적용은 apply_space_preset). source_id가 있으면 그 프리셋(같은 공간의 것)을 소품까지 복사하고, 없으면 공간 원본(소품 없음)에서 시작해 넣은 값만 바꾼다. 송출 중에도 된다. "
        + "새 공간 프리셋은 처음 만들 때만 내용을 채팅에 보여 사용자의 답을 받는다. 그 대화에서 만든 것은 송출 중이 아니면 묻지 않고 고쳐도 된다. "
        + "사용자가 지금 쓰는 것을 고치라고 하지 않았으면 있는 것을 고치지 말고 이 도구로 새로 만든다. 송출 중에는 새로 배치하지 않는다. 꼭 필요하면 저장만 하고 \"화면 확인 안 됨\"이라고 알린다. "
        + "답의 unconfirmed는 확인하지 못해 기본값으로 둔 항목이다.")]
    public Task<string> CreateSpacePreset([Description("공간 id(list_spaces의 space)")] string space,
        [Description("이름(100자까지)")] string name,
        [Description("복사할 공간 프리셋 id(같은 공간). 생략하면 원본에서 시작")] string? source_id = null,
        [Description("면 id(list_spaces의 faces) → 바꿀 값")] Dictionary<string, FaceInput>? faces = null,
        [Description("캐릭터 위치에서 바꿀 값")] PoseInput? pose = null,
        [Description("uid가 있으면 복사해 온 소품을 고치고, 없으면 새로 추가")] ObjectInput[]? objects = null,
        CancellationToken ct = default) => Run(async () =>
    {
        await PrepareAsync(ct);
        var info = FindSpace(space);
        RejectWhileDialogOpen();
        var newName = CheckName(name);
        var config = Config();
        RejectTransparentOnScreen(info, config);

        var draft = new SpacePreset { Space = space };
        var unconfirmed = new List<string>();
        SpacePoseSetting? originPose = null;
        if (source_id != null)
        {
            var source = FindPreset(source_id);
            if (source.Space != space) throw new McpException("source_id가 그 공간의 공간 프리셋이 아닙니다");
            CopyValues(source, draft);
        }
        else
        {
            // 원본에서 시작(§2.7a). 화면에 있고 원본을 쓰는 중일 때만 Vishamos의 값을 안다
            var live = config.Space == space && vishamos.Book.Current(space) == null;
            foreach (var face in info.Faces ?? [])
            {
                if (live && config.SpaceFaces?.GetValueOrDefault(face) is { } current) { draft.Faces[face] = current.Clone(); continue; }
                draft.Faces[face] = new SpaceFace();
                var given = faces?.GetValueOrDefault(face);
                if (given?.On == null) unconfirmed.Add($"faces.{face}.on");
                if (given?.ImageGiven != true) unconfirmed.Add($"faces.{face}.image");
            }
            if (live && config.SpacePose is { } now)
            {
                draft.Pose = SpacePoseSetting.From(now);
                if (vishamos.Book.OriginPose(space) == null) originPose = draft.Pose.Clone();   // 팝업의 "+ 추가"처럼 원본 위치를 기록한다(명세 12 §5.1d)
            }
            else if (vishamos.Book.OriginPose(space) is { } stored) draft.Pose = stored.Clone();
            else
            {
                if (pose?.X == null) unconfirmed.Add("pose.x");
                if (pose?.Y == null) unconfirmed.Add("pose.y");
                if (pose?.Z == null) unconfirmed.Add("pose.z");
                if (pose?.Yaw == null) unconfirmed.Add("pose.yaw");
            }
        }
        // 투명 공간인지 알 수 없는 공간(§2.11a). 더하기 전에 본다
        var unknownSpace = config.Space != space && info.Faces is not { Count: > 0 } && !vishamos.Book.PresetsOf(space).Any();

        Edit(draft, info, faces, pose, objects, null);
        draft.Name = newName;
        draft.Normalize();
        if (!vishamos.Book.TryAdd(draft, originPose, save)) throw new McpException("설정 파일에 저장하지 못해 만들지 않았습니다");
        log($"공간 프리셋을 만듦: {draft.Name}");
        var result = Content(draft);
        result["unconfirmed"] = new JsonArray(unconfirmed.Select(u => (JsonNode?)u).ToArray());
        if (unknownSpace) result["note"] = TransparentNote;
        return result;
    }, ct);

    [McpServerTool(Name = "update_space_preset", Destructive = true, OpenWorld = false)]
    [Description("있는 공간 프리셋에서 넣은 값만 바꿔 저장한다(면·소품 안의 값도 하나씩). 지금 화면에 나오는 프리셋이면 바로 Vishamos에 보낸다(sent). "
        + "그때 송출 중이거나 송출 여부를 모르면 live: true가 있어야 한다. 사용자가 지금 방송에 나가는 것을 고치라고 했을 때만 live: true를 넣는다. "
        + "원래 있던 프리셋은 사용자가 고치라고 할 때만, 바꿀 내용을 채팅에 보이고 답을 받은 뒤 고친다. 이 대화에서 만든 것은 송출 중이 아니면 묻지 않고 고쳐도 된다. 송출 중에는 새로 배치하지 않는다.")]
    public Task<string> UpdateSpacePreset([Description("list_spaces의 space_preset_id")] string id,
        [Description("새 이름. 생략하면 그대로")] string? name = null,
        [Description("면 id → 바꿀 값")] Dictionary<string, FaceInput>? faces = null,
        [Description("캐릭터 위치에서 바꿀 값")] PoseInput? pose = null,
        [Description("uid가 있으면 그 소품을 고치고, 없으면 새로 추가")] ObjectInput[]? objects = null,
        [Description("지울 소품 uid")] string[]? remove_objects = null,
        [Description("지금 방송에 나가는 것을 송출 중에 고치라고 사용자가 말했을 때만 true")] bool live = false,
        CancellationToken ct = default) => Run(async () =>
    {
        await PrepareAsync(ct);
        var streaming = await IsStreamingAsync(ct);
        ct.ThrowIfCancellationRequested();
        // 여기부터 저장까지 기다리지 않는다
        RequireLinked();
        var preset = FindPreset(id);
        var info = FindSpace(preset.Space);
        RejectWhileDialogOpen();
        var config = Config();
        RejectTransparentOnScreen(info, config);
        var onScreen = IsOnScreen(preset, config) == true;
        if (onScreen && streaming != false && !live)
            throw new McpException((streaming == true ? "송출 중이고" : "송출 여부를 모르고") + " 지금 화면에 나오는 프리셋이라 저장하지 않았습니다. 사용자가 방송에 나가는 것을 고치라고 했을 때만 live: true를 넣으세요");

        var draft = new SpacePreset { Id = preset.Id, Space = preset.Space };
        CopyValues(preset, draft);
        draft.Name = name == null ? preset.Name : CheckName(name);
        var unknownSpace = config.Space != preset.Space && info.Faces is not { Count: > 0 } && !vishamos.Book.PresetsOf(preset.Space).Any();
        Edit(draft, info, faces, pose, objects, remove_objects);
        draft.Normalize();
        if (!vishamos.Book.TryReplace(preset, draft, save)) throw new McpException("설정 파일에 저장하지 못해 바꾸지 않았습니다");
        log($"공간 프리셋을 고침: {preset.Name}");
        var result = Content(preset);
        result["sent"] = onScreen && await SendValuesAsync(preset.Space);
        if (unknownSpace) result["note"] = TransparentNote;
        return result;
    }, ct);

    [McpServerTool(Name = "apply_space_preset", Destructive = false, OpenWorld = false)]
    [Description("공간을 바꿔 공간 프리셋을 방송 화면에 적용한다. id를 생략하면 그 공간의 원본. 송출 중이거나 송출 여부를 모르면 거부한다(그때는 사용자가 적용한다). 공간만 바꾸고 시냅스 프리셋·OBS 장면·캐릭터는 바꾸지 않는다. "
        + "답의 previous_space, previous_space_preset_id로 전에 쓰던 것으로 되돌릴 수 있다. confirmed는 Vishamos가 5초 안에 바뀐 공간을 알렸는지다. "
        + "배치 순서: (1) 빈 배경을 적용해 찍고, 첫 소품을 놓아 다시 찍어 좌표의 방향과 크기를 확인한다. (2) 적용 → take_screenshot → 고치기를 반복한다. (3) 마지막 그림을 사용자에게 보인 뒤에만 완성이라고 한다. "
        + "(4) 끝나면 새 배경을 그대로 둘지 전에 쓰던 것으로 되돌릴지 묻는다.")]
    public Task<string> ApplySpacePreset([Description("공간 id(list_spaces의 space)")] string space,
        [Description("공간 프리셋 id. 생략하면 원본")] string? id = null,
        CancellationToken ct = default) => Run(async () =>
    {
        RequireLinked();
        var streaming = await IsStreamingAsync(ct);
        ct.ThrowIfCancellationRequested();
        // 여기부터 보내기까지 기다리지 않는다
        if (streaming == true) throw new McpException("송출 중이라 적용하지 않았습니다. 사용자가 적용해야 합니다");
        if (streaming == null) throw new McpException("OBS의 송출 여부를 알 수 없어 적용하지 않았습니다(OBS 연결을 확인하세요)");
        RequireLinked();
        FindSpace(space);
        var preset = string.IsNullOrEmpty(id) ? null : FindPreset(id);
        if (preset != null && preset.Space != space) throw new McpException("그 공간의 공간 프리셋이 아닙니다");
        RejectWhileDialogOpen();

        var previous = vishamos.Config?.Space;
        var previousPreset = previous == null ? null : vishamos.Book.Current(previous)?.Id ?? "";
        var answered = vishamos.WaitAnswerAsync(VishamosAnswer.Config, ct, () => vishamos.Config?.Space == space);
        if (!await vishamos.ChooseSpaceAsync(space, preset?.Id ?? "", record: false)) throw new McpException("Vishamos로 보내지 못했습니다(고른 것은 컨트롤러에 저장됐을 수 있음)");
        log(preset != null ? $"공간 프리셋 적용: {preset.Name}" : $"공간 원본 적용: {space}");
        return new { previous_space = previous, previous_space_preset_id = previousPreset, confirmed = await answered };
    }, ct);

    Task<string> Run(Func<Task<object>> work, CancellationToken ct) =>
        UiThread.RunAsync(ui, async () => JsonSerializer.Serialize(await work(), PresetTools.Json), ct);

    /// <summary>만들기·고치기에 필요한 연결·목록·지금 상태를 갖춘다. 없는 것만 받는다</summary>
    async Task PrepareAsync(CancellationToken ct)
    {
        RequireLinked();
        if (vishamos.Spaces == null && !await vishamos.RequestAndWaitAsync(VishamosAnswer.Spaces, ct)) throw new McpException("Vishamos의 공간 목록을 받지 못했습니다");
        if (vishamos.SpaceImages == null && !await vishamos.RequestAndWaitAsync(VishamosAnswer.SpaceImages, ct)) throw new McpException("Vishamos의 그림 목록을 받지 못했습니다");
        if (vishamos.ObjectKinds == null && !await vishamos.RequestAndWaitAsync(VishamosAnswer.SpaceObjects, ct)) throw new McpException("Vishamos의 소품 종류 목록을 받지 못했습니다");
        if (vishamos.Config?.Space == null && !await vishamos.RequestAndWaitAsync(VishamosAnswer.Config, ct)) throw new McpException("Vishamos의 지금 상태를 받지 못했습니다");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>OBS GetStreamStatus(§2.9a). 송출 중(다시 연결 중 포함)이면 true, 모르면 null</summary>
    async Task<bool?> IsStreamingAsync(CancellationToken ct)
    {
        try
        {
            var d = await obs.RequestAsync("GetStreamStatus", null, CancellationToken.None, ObsTimeout).WaitAsync(ObsTimeout, ct);
            if (Flag(d, "outputActive") is not { } active) return null;
            return active || Flag(d, "outputReconnecting") == true;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }

        static bool? Flag(JsonElement d, string key) =>
            d.ValueKind == JsonValueKind.Object && d.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    }

    /// <summary>화면에 나오는 공간 프리셋의 면·위치·소품을 한 config.set으로 보낸다(§2.8a)</summary>
    async Task<bool> SendValuesAsync(string space)
    {
        var data = new JsonObject();
        vishamos.Book.AddSpaceTo(data, space, vishamos.Spaces, fromPopup: true);   // 투명 공간이 아닌 것은 확인했다
        data.Remove("space");   // 지금 공간이라 값만 보낸다
        return await vishamos.SendSpaceValuesAsync(data);
    }

    void Edit(SpacePreset draft, VishamosSpace info, Dictionary<string, FaceInput>? faces, PoseInput? pose, ObjectInput[]? objects, string[]? remove)
    {
        var edit = new SpaceEdit(draft, info.Faces ?? [], vishamos.SpaceImages ?? throw NoLists(), vishamos.ObjectKinds ?? throw NoLists());
        edit.Faces(faces);
        edit.Pose(pose);
        edit.Objects(objects, remove);
        if (edit.Problems.Count > 0) throw new McpException("저장하지 않았습니다.\n" + string.Join("\n", edit.Problems));

        static McpException NoLists() => new("Vishamos의 그림·소품 목록이 없습니다. Vishamos를 켠 뒤 다시 하세요");
    }

    static void CopyValues(SpacePreset from, SpacePreset to)
    {
        to.Faces = from.Faces.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
        to.Pose = from.Pose.Clone();
        to.Objects = from.Objects.Select(o => o.Clone()).ToList();
        to.NextObjectNumber = from.NextObjectNumber;
    }

    /// <summary>§2.6의 내용</summary>
    JsonObject Content(SpacePreset p)
    {
        var faces = new JsonObject();
        foreach (var (id, face) in p.Faces) faces[id] = face.ToJson();
        var objects = new JsonArray();
        foreach (var o in p.Objects)
        {
            var item = new JsonObject { ["uid"] = o.Uid };
            foreach (var (key, value) in o.ToJson()) item[key] = value?.DeepClone();
            objects.Add((JsonNode)item);
        }
        return new JsonObject
        {
            ["id"] = p.Id, ["name"] = p.Name, ["space"] = p.Space, ["on_screen"] = vishamos.Config is { } c ? IsOnScreen(p, c) : null,
            ["faces"] = faces, ["pose"] = p.Pose.ToJson(), ["objects"] = objects,
        };
    }

    bool? IsOnScreen(SpacePreset p, VishamosConfig config) =>
        config.Space == null ? null : config.Space == p.Space && vishamos.Book.Current(p.Space) == p;

    void RequireLinked()
    {
        if (!vishamos.IsLinked) throw new McpException("Vishamos가 꺼져 있습니다. 켠 뒤 다시 하세요");
    }

    VishamosConfig Config() => vishamos.Config is { Space: not null } c ? c : throw new McpException("Vishamos의 지금 상태를 모릅니다");

    VishamosSpace FindSpace(string id)
    {
        if (vishamos.Spaces is not { } list) throw new McpException("Vishamos의 공간 목록을 받지 못했습니다");
        return list.FirstOrDefault(s => s.Id == id) ?? throw new McpException("그 공간이 Vishamos 목록에 없습니다");
    }

    SpacePreset FindPreset(string id) => vishamos.Book.Find(id ?? "") ?? throw new McpException("그 공간 프리셋이 없습니다");

    void RejectWhileDialogOpen()
    {
        if (dialogOpen()) throw new McpException("컨트롤러에서 공간 설정 창이나 위치 창이 열려 있습니다. 사용자가 창을 닫은 뒤 다시 하세요");
    }

    static void RejectTransparentOnScreen(VishamosSpace info, VishamosConfig config)
    {
        if (config.Space == info.Id && !info.Editable && !config.SpaceObjectsPresent) throw new McpException("지금 화면의 공간은 투명 공간이라 공간 프리셋을 쓸 수 없습니다");
    }

    static string CheckName(string? name)
    {
        var result = (name ?? "").Trim();
        if (result == "") throw new McpException("이름이 비었습니다");
        if (result.Length > MaxNameLength || result.Any(char.IsControl)) throw new McpException($"이름은 줄바꿈 없이 {MaxNameLength}자까지입니다");
        return result;
    }
}
