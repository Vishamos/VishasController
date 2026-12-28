using System.Diagnostics;
using System.Text.Json.Nodes;
using VishasController.Net;
using VishasController.UI;
using VishasController.UI.Tabs;

namespace VishasController;

/// <summary>기다릴 수 있는 Vishamos의 답</summary>
public enum VishamosAnswer { Config, Spaces, SpaceImages, SpaceObjects }

/// <summary>
/// Vishamos(11) 제어: 사용자 선택 값, 캐릭터·공간 목록, 목록에서 고른 것과 프리셋 값 보내기(명세 10·11·12).
/// 모든 메서드는 UI 스레드에서 부른다. 비샤모스 ⚙ 창 열기와 Vishamos 실행(⏻)은 TrayContext가 맡는다.
/// </summary>
public sealed class VishamosControl : IModuleControl
{
    readonly MainForm _mainForm;
    readonly SynapseControl _synapse;
    readonly Func<SynapseClient?> _linkedClient;   // 시냅스에 등록돼 있고 11이 연결돼 있으면 클라이언트, 아니면 null(명세 07 §2.5)
    readonly Action _markSent;                     // 11로 보낸 시각을 남긴다. 직후의 404를 로그에 남기지 않으려는 것(명세 07 §2.4)
    readonly Action _resendDetect;                 // 감지 상태를 다시 보낸다(명세 10 §2.7)
    readonly List<ColorPreset> _colorPresets;      // 설정의 색 프리셋 목록 그대로(명세 13 §5.1)
    readonly List<PresetSetting> _presets;         // 설정의 시냅스 프리셋 목록 그대로. 지운 색 프리셋을 원본으로 돌릴 때 쓴다(명세 13 §5.3)
    readonly Action _saveSettings;                // 설정 파일에 저장한다(실패는 호출한 쪽이 알린다)

    VishamosConfig? _config;   // 마지막 config.get 답. 11 연결이 없어지면 null. 지금 쓰는 색 프리셋인지 가릴 때만 쓴다(명세 13 §2.2)

    bool _colorSendFailLogged;   // 편집 창을 여는 동안 색 보내기 실패를 한 번만 로그에 남긴다

    int _charactersRequestId;   // 요청마다 올려서 오래된 "답 없음" 확인을 버린다
    int _spacesRequestId;
    int _imagesRequestId;
    int _objectsRequestId;
    int _objectsAnswers;   // 받은 소품 종류 목록 답 수(그림 목록과 같은 방식)
    int _imagesAnswers;   // 받은 그림 목록 답 수. 5초 안에 늘지 않았으면 답 없음으로 로그를 남긴다
    (string Character, string Motion)? _sentBody;   // 이번 11 연결에서 마지막으로 보낸 캐릭터와 움직임. 이것과 같으면 Vishamos가 무기를 되돌리지 않는다(명세 10 §1.3e)
    (string Character, string Motion)? _pendingSwitch;   // 목록에서 전환을 보낸 캐릭터와 움직임. 그 config.get 답의 outfit으로 선택 값 의상을 맞춘다(명세 11 §1.2b)

    /// <summary>프리셋 목록 표시를 다시 맞춰야 할 때</summary>
    public event Action? Changed;

    public VishamosControl(MainForm mainForm, SynapseControl synapse, Action markSent, Action resendDetect, List<ColorPreset> colorPresets, List<PresetSetting> presets, Action saveSettings, SpacePresetBook spaceBook)
    {
        _presets = presets;
        _mainForm = mainForm;
        Book = spaceBook;
        Book.Changed += () =>
        {
            _mainForm.RefreshVishamosSpaces();
            Changed?.Invoke();   // 시냅스 프리셋 줄의 공간 글자
        };
        Book.Relinked += (from, to) =>
        {
            if (Selection?.Space == from) Selection.Space = to;   // 다음 접속 때 옛 id를 보내지 않게(명세 12 §7.8)
        };
        _mainForm.SetSpacePresetBook(spaceBook);
        _synapse = synapse;
        _linkedClient = () => synapse.LinkedClient(SynapseClient.VishamosSignature);
        _markSent = markSent;
        _resendDetect = resendDetect;
        _colorPresets = colorPresets;
        _saveSettings = saveSettings;
        PushColorView();
    }

    /// <summary>색 프리셋 목록(명세 13 §5.1)</summary>
    public IReadOnlyList<ColorPreset> ColorPresets => _colorPresets;

    /// <summary>색 프리셋을 더하거나(같은 id가 없으면 맨 끝) 고쳐서 바로 저장한다(명세 13 §5.1)</summary>
    public void SaveColorPreset(ColorPreset preset)
    {
        var i = _colorPresets.FindIndex(c => c.Id == preset.Id);
        if (i >= 0) _colorPresets[i] = preset;
        else _colorPresets.Add(preset);
        _saveSettings();
        PushColorView();
    }

    /// <summary>색 프리셋을 지우고 바로 저장한다. 선택 값과 시냅스 프리셋이 그 색 프리셋을 가리키면 같은 의상의 원본으로 돌린다(명세 13 §5.1, §4.2, §5.3)</summary>
    public void DeleteColorPreset(string id)
    {
        if (_colorPresets.RemoveAll(c => c.Id == id) == 0) return;
        if (Selection != null && Selection.ColorPresetId == id) Selection.ColorPresetId = "";
        foreach (var p in _presets.Where(p => p.ColorPresetId == id)) p.ColorPresetId = "";
        _saveSettings();
        PushColorView();
    }

    /// <summary>색 프리셋 편집 창을 연다(명세 13 §2). id가 ""이면 그 캐릭터·의상으로 새로 만든다. 연결과 관계없이 열린다.
    /// 지금 쓰는 색 프리셋(선택 값이 그것이고 답의 character·outfit이 맞음, 11 연결 있음)이면 바꾼 값을 바로 보내고, 취소하면 열 때 값을 다시 보낸다.
    /// 저장·삭제는 바로 설정 파일에 저장한다</summary>
    public void EditColorPreset(string id, string character, string outfit)
    {
        var existing = id == "" ? null : _colorPresets.FirstOrDefault(c => c.Id == id);
        if (id != "" && existing == null) return;
        var isNew = existing == null;
        var work = existing != null ? CloneColorPreset(existing) : new ColorPreset { Character = character, Outfit = outfit };
        var original = CloneColorPreset(work);
        bool live = !isNew && Selection?.ColorPresetId == work.Id && _config?.Character == work.Character && _config.Outfit == work.Outfit && _linkedClient() != null;
        var eyes = Characters?.FirstOrDefault(c => c.Id == work.Character)?.Eyes ?? [];
        _colorSendFailLogged = false;
        using var form = new ColorPresetEditForm(work, isNew, eyes, ColorItemsOf(work), live ? p => _ = SendColorsAsync(p) : null);
        DialogResult result;
        ColorEditorOpen = true;
        try { result = form.ShowDialog(_mainForm); }
        finally { ColorEditorOpen = false; }
        if (result == DialogResult.OK && form.Result is { } saved) SaveColorPreset(saved);
        else if (result == DialogResult.Abort) DeleteColorPreset(work.Id);
        else if (result == DialogResult.Cancel && live && form.PreviewSent) _ = SendColorsAsync(original);   // §2.2 취소
    }

    /// <summary>색 프리셋 편집 창이 열려 있는지(명세 15 §5.4c)</summary>
    public bool ColorEditorOpen { get; private set; }

    static ColorPreset CloneColorPreset(ColorPreset p) => new()
    {
        Id = p.Id, Name = p.Name, Character = p.Character, Outfit = p.Outfit, Colors = new(p.Colors),
        Shade = p.Shade, Rim = p.Rim, Outline = p.Outline, Eye = p.Eye, Favorite = p.Favorite,
    };

    /// <summary>그 색 프리셋의 캐릭터·의상의 색 항목 이름(명세 13 §1.2b). 캐릭터 목록을 못 받았으면 빈 목록(§2.6)</summary>
    IReadOnlyList<string> ColorItemsOf(ColorPreset p) => Characters?.FirstOrDefault(c => c.Id == p.Character)?.ColorItemsOf(p.Outfit) ?? [];

    /// <summary>편집 중인 색 프리셋의 colors·toon_colors·eye만 보낸다(명세 13 §2.2a). 실패는 창을 여는 동안 한 번만 로그에 남긴다</summary>
    async Task SendColorsAsync(ColorPreset preset)
    {
        try
        {
            var client = _linkedClient();
            var data = new JsonObject();
            preset.AddTo(data, ColorItemsOf(preset));
            _markSent();
            if (client != null && await client.SetVishamosConfigAsync(data.ToJsonString())) return;
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"의상 색 보내기 실패 ({e.GetType().Name})", LogLevel.Warn); return; }
        if (_colorSendFailLogged) return;
        _colorSendFailLogged = true;
        _mainForm.AddLog(Module.Vishamos, "의상 색을 Vishamos로 보내지 못함", LogLevel.Warn);
    }

    /// <summary>의상 하위 탭에 색 프리셋 목록과 선택 값의 색 프리셋 id를 알린다</summary>
    void PushColorView() => _mainForm.SetVishamosColorPresets(_colorPresets, Selection?.ColorPresetId ?? "");

    /// <summary>Vishamos 캐릭터 목록(명세 10 §1.5c). 메모리에만 두고, 연결이 끊기면 비운다</summary>
    public IReadOnlyList<VishamosCharacter>? Characters { get; private set; }

    /// <summary>Vishamos 공간 목록(명세 12 §1.1). 메모리에만 두고, 연결이 끊기면 비운다</summary>
    public IReadOnlyList<VishamosSpace>? Spaces { get; private set; }

    /// <summary>config.get 답의 Vishamos 버전(명세 15 §4.7a). 옛 빌드거나 연결이 없으면 null</summary>
    public string? Version { get; private set; }

    /// <summary>사용자 선택 값(명세 10 §2.1). 저장하지 않는다</summary>
    public PresetSetting? Selection { get; private set; }

    /// <summary>프리셋을 사용자 선택 값으로 삼는다. 보내지는 않는다(명세 10 §2.2·§2.4)</summary>
    public void SelectPreset(PresetSetting p)
    {
        Selection = NextSelection(p);
        if (p.Space != "") Book.SetCurrent(p.Space, p.SpacePresetId);   // 그 공간에서 지금 쓰는 것이 프리셋 값이 된다(명세 12 §5.5b)
        PushColorView();
    }

    /// <summary>덱에서 장면을 골랐다: 선택 값의 장면만 바꾼다. 프리셋은 고치지 않고, 보내는 일은 호출한 쪽이 한다(명세 16 §2.3)</summary>
    public void SelectScene(string uuid, string name)
    {
        Selection ??= new PresetSetting { KeepWeapon = true };
        Selection.SceneUuid = uuid;
        Selection.SceneName = name;
    }

    /// <summary>쓰는 움직임(명세 10 §1.3b). 보내기·키 편집·키 저장이 모두 이것을 쓴다</summary>
    public string EffectiveMotion(PresetSetting p) => VishamosMotion.Effective(p.Motion, Characters?.FirstOrDefault(c => c.Id == p.Character));

    /// <summary>공간 프리셋 목록과 공간별 원본 위치·마지막에 쓴 것(명세 12 §5)</summary>
    public SpacePresetBook Book { get; }

    /// <summary>Vishamos 배경 그림 목록(명세 12 §5.3f). 메모리에만 두고, 연결이 끊기면 비운다</summary>
    public IReadOnlyList<string>? SpaceImages { get; private set; }

    /// <summary>Vishamos 소품 종류 목록(명세 12 §4.10). 메모리에만 두고, 연결이 끊기면 비운다. 소품 id 목록은 Book.ObjectKinds에도 넣는다</summary>
    public IReadOnlyList<VishamosObjectKind>? ObjectKinds { get; private set; }

    /// <summary>공간 목록에서 ▶를 눌렀거나 공간 설정 팝업에서 프리셋을 골랐다: 확인 없이 space(면·위치·소품도, 명세 12 §5.4a·§5.0c)만 보내고
    /// 선택 값의 공간을 바꾼다. presetId가 있으면(""은 원본) 그 공간에서 쓰는 것을 먼저 바꾼다. 시냅스 프리셋은 고치지 않는다. 감지 상태는 다시 보내지 않는다.
    /// 위치 창이 열려 있으면 ▶를 누를 수 없고 창을 닫을 때 위치를 보내므로 여기서는 space만 보낸다(명세 12 §2.3)</summary>
    /// <param name="record">false면 조작 기록을 남기지 않는다(MCP는 로그 탭 줄로 남긴다)</param>
    public async Task<bool> ChooseSpaceAsync(string id, string? presetId = null, bool fromPopup = false, bool record = true)
    {
        try
        {
            var client = _linkedClient();
            if (client == null) return false;
            if (presetId != null) Book.SetCurrent(id, presetId);
            Selection ??= new PresetSetting { KeepWeapon = true };
            Selection.Space = id;
            Selection.SpacePresetId = Book.Current(id)?.Id ?? "";
            Changed?.Invoke();
            _markSent();
            var data = new JsonObject();
            Book.AddSpaceTo(data, id, Spaces, fromPopup);
            if (await client.SetVishamosConfigAsync(data.ToJsonString()))
            {
                if (record) Record($"공간 변경: {id}{(Book.Current(id) is { } used ? $" › {used.Name}" : " (원본)")}",
                    "공간", Book.Current(id) is { } space ? $"{id} / {space.Name}" : id);
                return true;
            }
            _mainForm.AddLog(Module.Vishamos, "공간 전환을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"공간 전환 실패 ({e.GetType().Name})", LogLevel.Warn); }
        return false;
    }

    /// <summary>화면에 나오는 공간 프리셋의 값을 보낸다(명세 15 §2.8a). 보냈으면 true</summary>
    public async Task<bool> SendSpaceValuesAsync(JsonObject data)
    {
        try
        {
            if (_linkedClient() is { } client)
            {
                _markSent();
                if (await client.SetVishamosConfigAsync(data.ToJsonString())) return true;
            }
            _mainForm.AddLog(Module.Vishamos, "공간 값을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"공간 값 보내기 실패 ({e.GetType().Name})", LogLevel.Warn); }
        return false;
    }

    /// <summary>답을 받을 때마다(MCP 도구가 기다린다)</summary>
    event Action<VishamosAnswer>? Answered;

    /// <summary>그 답이 올 때까지 최대 5초 기다린다. match가 있으면 맞는 답만. 부른 즉시 듣기 시작하므로 보내기 전에 부른다</summary>
    public async Task<bool> WaitAnswerAsync(VishamosAnswer what, CancellationToken ct, Func<bool>? match = null)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void On(VishamosAnswer answer)
        {
            if (answer == what && match?.Invoke() != false) arrived.TrySetResult();
        }
        Answered += On;
        try
        {
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            return true;
        }
        catch (TimeoutException) { return false; }
        finally { Answered -= On; }
    }

    /// <summary>config.get이나 목록을 요청하고 답이 오면 바로 true. 11 연결이 없거나 보내지 못하거나 5초 안에 답이 없으면 false</summary>
    public async Task<bool> RequestAndWaitAsync(VishamosAnswer what, CancellationToken ct)
    {
        var client = _linkedClient();
        if (client == null) return false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var answered = WaitAnswerAsync(what, stop.Token);
        _markSent();
        var sent = await (what switch
        {
            VishamosAnswer.Spaces => client.RequestVishamosSpacesAsync(),
            VishamosAnswer.SpaceImages => client.RequestVishamosSpaceImagesAsync(),
            VishamosAnswer.SpaceObjects => client.RequestVishamosSpaceObjectsAsync(),
            _ => client.RequestVishamosConfigAsync(),
        });
        if (sent) return await answered;
        stop.Cancel();
        return false;
    }

    /// <summary>11이 연결돼 있어 보낼 수 있는지</summary>
    public bool IsLinked => _linkedClient() != null;

    /// <summary>마지막 config.get 답. 11 연결이 없어지면 null</summary>
    public VishamosConfig? Config => _config;

    /// <summary>덱의 상호작용 버튼: space_interact만 따로 보낸다. uid·action이 null이면 해제(JSON null, 명세 12 §6.6).
    /// 선택 값은 바꾸지 않고, 보내지 못하면 로그만 남긴다(명세 16 §4.10)</summary>
    public async Task InteractAsync(string? uid, string? action)
    {
        try
        {
            var client = _linkedClient();
            var data = new JsonObject { ["space_interact"] = uid == null ? null : new JsonObject { ["uid"] = uid, ["action"] = action } };
            if (client != null)
            {
                _markSent();
                if (await client.SetVishamosConfigAsync(data.ToJsonString()))
                {
                    Record(uid == null ? "상호작용 해제" : $"상호작용: {uid} {action}");
                    return;
                }
            }
            _mainForm.AddLog(Module.Vishamos, "상호작용을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"상호작용 보내기 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>무기 목록에서 ▶를 눌렀다: 확인 없이 무기만 보내고 선택 값의 주무기·보조무기를 누른 뒤의 값으로 바꾼다. 프리셋은 고치지 않는다.
    /// 주무기 쪽이면 weapon과 sub_weapon을 함께, 보조무기 쪽이면 sub_weapon만 보낸다. 감지 키는 다시 누르지 않는다(명세 11 §1.4b·§1.4c)</summary>
    public async Task ChooseWeaponAsync(string? weapon, string? subWeapon, bool mainChosen)
    {
        try
        {
            var client = _linkedClient();
            if (client == null) return;
            Selection ??= new PresetSetting();
            Selection.Weapon = weapon;
            Selection.SubWeapon = subWeapon;
            Selection.KeepWeapon = false;
            Changed?.Invoke();
            var data = new JsonObject();
            if (mainChosen) data["weapon"] = weapon;
            data["sub_weapon"] = subWeapon;
            _markSent();
            if (await client.SetVishamosConfigAsync(data.ToJsonString())) Record($"무기 변경: {Describe(data)}", "무기", WeaponText(weapon, subWeapon));
            else _mainForm.AddLog(Module.Vishamos, "무기 변경을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"무기 변경 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>의상 탭에서 원본 ▶를 눌렀다: 확인 없이 outfit만 보내고 선택 값의 의상을 바꾸며 색 프리셋을 비운다(Vishamos가 색·눈을 원래 값으로 돌린다). 프리셋은 고치지 않는다(명세 13 §3.2)</summary>
    public async Task ChooseOutfitAsync(string id)
    {
        try
        {
            var client = _linkedClient();
            if (client == null) return;
            Selection ??= new PresetSetting { KeepWeapon = true };
            Selection.Outfit = id;
            Selection.ColorPresetId = "";
            _pendingSwitch = null;   // 늦게 온 전환 답의 의상이 방금 고른 의상을 덮지 않게
            PushColorView();
            _markSent();
            if (await client.SetVishamosConfigAsync(new JsonObject { ["outfit"] = id }.ToJsonString())) Record($"의상 변경: {id}", "의상", id);
            else _mainForm.AddLog(Module.Vishamos, "의상 변경을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"의상 변경 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>의상 탭에서 색 프리셋 ▶를 눌렀다: outfit·colors·toon_colors·eye를 한 config.set으로 보내고 선택 값의 의상과 색 프리셋을 바꾼다. 프리셋은 고치지 않는다(명세 13 §3.3)</summary>
    public async Task ChooseColorPresetAsync(string presetId)
    {
        try
        {
            var client = _linkedClient();
            if (client == null) return;
            if (_colorPresets.FirstOrDefault(c => c.Id == presetId) is not { } preset) return;
            Selection ??= new PresetSetting { KeepWeapon = true };
            Selection.Outfit = preset.Outfit;
            Selection.ColorPresetId = preset.Id;
            _pendingSwitch = null;
            PushColorView();
            var data = new JsonObject { ["outfit"] = preset.Outfit };
            preset.AddTo(data, ColorItemsOf(preset));   // 처리 순서상 outfit 다음에 색(규약 §2)
            _markSent();
            if (await client.SetVishamosConfigAsync(data.ToJsonString())) Record($"의상 색 변경: {preset.Outfit}, 색 프리셋 {preset.Name}", "의상", $"{preset.Outfit} / {preset.Name}");
            else _mainForm.AddLog(Module.Vishamos, "의상 색 변경을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"의상 색 변경 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>캐릭터 목록에서 줄을 골랐다: 확인 없이 character·motion만 보내고 선택 값의 캐릭터와 움직임을 바꾼다. 프리셋은 고치지 않는다(명세 11 §1.2b, 10 §2.4)</summary>
    public async Task ChooseCharacterAsync(string id, string motion)
    {
        try
        {
            var client = _linkedClient();
            if (client == null) return;
            Selection ??= new PresetSetting { KeepWeapon = true };
            Selection.Character = id;
            Selection.Motion = motion;
            Selection.Outfit = "";   // 답이 오면 Vishamos가 고른 의상으로 맞춘다
            Selection.ColorPresetId = "";   // 색 프리셋은 한 캐릭터의 한 의상에만 맞는다(명세 13 §4.2)
            PushColorView();
            DropMissingWeapons(Selection);
            _pendingSwitch = (id, motion);
            _sentBody = (id, EffectiveMotion(Selection));
            Changed?.Invoke();
            _markSent();
            // 키는 선택 값 그대로 함께 보낸다(공간은 뺀다, 명세 11 §1.2b·10 §2.3a)
            if (!await client.SetVishamosConfigAsync(BuildCharacterData(Selection).ToJsonString()))
            {
                _pendingSwitch = null;
                _sentBody = null;
                _mainForm.AddLog(Module.Vishamos, "캐릭터 전환을 Vishamos로 보내지 못함", LogLevel.Warn);
                return;
            }
            Record($"캐릭터 변경: {id} ({EffectiveMotion(Selection)})", "캐릭터", id);
            _resendDetect();   // Vishamos가 캐릭터를 바꾸면 감지 상태를 지우므로 다시 보낸다(명세 10 §2.7)
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"캐릭터 전환 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>프리셋을 적용한 뒤의 사용자 선택 값. 무기가 "(현재 유지)"이거나 캐릭터가 비어 무기를 보내지 않는 프리셋이면 지금 선택 값의 무기를 이어받는다(명세 10 §1.3e)</summary>
    PresetSetting NextSelection(PresetSetting p)
    {
        var next = new PresetSetting
        {
            SceneUuid = p.SceneUuid, SceneName = p.SceneName, Character = p.Character, Motion = p.Motion, Outfit = p.Outfit, ColorPresetId = p.ColorPresetId, Space = p.Space, SpacePresetId = p.SpacePresetId,
            Weapon = p.Weapon, SubWeapon = p.SubWeapon, Gesture = p.Gesture,
            Keys = p.Keys?.Select(k => k.Clone()).ToList(),
            States = p.States?.Select(s => s.Clone()).ToList(),
        };
        if (!p.KeepWeapon && p.Character != "") return next;
        next.Weapon = Selection?.Weapon;
        next.SubWeapon = Selection?.SubWeapon;
        next.KeepWeapon = Selection?.KeepWeapon ?? true;
        DropMissingWeapons(next);
        return next;
    }

    /// <summary>선택 값의 캐릭터 목록에 없는 무기를 맨손·없음으로 바꾼다(명세 11 §1.2b). 캐릭터 목록을 모르면 그대로 둔다</summary>
    void DropMissingWeapons(PresetSetting s)
    {
        if (Characters?.FirstOrDefault(c => c.Id == s.Character) is not { } character) return;
        if (s.Weapon != null && !WeaponCombos.MainSets(character).Any(w => w.Weapon == s.Weapon)) s.Weapon = null;
        if (s.SubWeapon != null && !WeaponCombos.SubSets(character).Any(w => w.Weapon == s.SubWeapon)) s.SubWeapon = null;
    }

    /// <summary>마지막으로 캐릭터와 함께 보낸 시작 무기(보내지 않았으면 null). 키만 다시 보낼 때 같은 states를 만든다(명세 11 §2.35c)</summary>
    (string? Main, string? Sub)? _startWeapon;

    /// <summary>적용한 프리셋의 키를 저장했을 때 보낼 config.set 내용(명세 10 §2.4c)</summary>
    public string BuildKeysData(PresetSetting s, string motion) => KeyLists.ToJson(s.KeysOrDefault(), s.States, motion, _startWeapon);

    /// <summary>캐릭터와 함께 보낼 config.set 내용(명세 10 §2.3a): character, motion(쓰는 움직임), game(항상 null), 키 목록(트래킹이면 set_keys만), weapon·sub_weapon(무기를 모르면 뺌, §1.3e), outfit(있을 때), 애니메이터면 states(명세 11 §2.35). sendWeapon이 false면 시작 무기를 보내지 않는다. 공간은 호출한 쪽이 더한다</summary>
    JsonObject BuildCharacterData(PresetSetting s, bool sendWeapon = true)
    {
        var motion = EffectiveMotion(s);
        var data = new JsonObject { ["character"] = s.Character, ["motion"] = motion, ["game"] = null, ["gesture"] = s.Gesture };
        KeyLists.AddTo(data, s.KeysOrDefault(), motion);
        _startWeapon = sendWeapon && !s.KeepWeapon ? (s.Weapon, s.SubWeapon) : null;
        // 맨손·없음은 null. character·motion을 바꾸면 Vishamos가 맨손으로 되돌리므로 함께 보낸다. "기본" 상태가 무기를 맡으면 최상위에는 넣지 않는다
        var inStates = motion == VishamosMotion.Animator && KeyLists.AddStates(data, s.States, _startWeapon);
        if (!inStates && _startWeapon is { } start)
        {
            data["weapon"] = start.Main;
            data["sub_weapon"] = start.Sub;
        }
        if (s.Outfit != "") data["outfit"] = s.Outfit;
        // 색 프리셋이 있으면 색도 함께 보낸다. Vishamos가 character·motion·outfit이 바뀔 때 색을 원래 값으로 돌리므로 처리 순서상 마지막에 다시 칠한다(명세 13 §4.1)
        if (s.ColorPresetId != "" && _colorPresets.FirstOrDefault(c => c.Id == s.ColorPresetId) is { } preset) preset.AddTo(data, ColorItemsOf(preset));
        return data;
    }

    /// <summary>Vishamos에 연결돼 있으면 character·game·키 목록 셋·outfit·space를 한 config.set으로 보내고, 감지 상태를 다시 보낸다(명세 10 §2.3a, §2.7).
    /// keepWeapon이면 캐릭터와 움직임이 그대로일 때 무기를 빼서, 키로 바꾼 무기도 유지한다(§1.3e)</summary>
    public async Task SendSelectionAsync(bool keepWeapon = false)
    {
        var s = Selection;
        if (s == null || (s.Character == "" && s.Space == "")) return;
        var client = _linkedClient();
        if (client == null)
        {
            Record("Vishamos 연결이 없어 선택 값을 보내지 않음");
            return;
        }
        // 캐릭터가 비면 character·game·키·outfit은 보내지 않고 공간만 보낸다(명세 10 §1.6)
        var data = new JsonObject();
        if (s.Character != "")
        {
            var body = (s.Character, EffectiveMotion(s));
            data = BuildCharacterData(s, sendWeapon: !(keepWeapon && _sentBody == body));
            _sentBody = body;
        }
        if (s.Space != "") Book.AddSpaceTo(data, s.Space, Spaces);   // 면·위치·소품도(명세 12 §5.4a·§5.0c)
        _markSent();
        if (!await client.SetVishamosConfigAsync(data.ToJsonString()))
        {
            _sentBody = null;
            _mainForm.AddLog(Module.Vishamos, "프리셋 값을 Vishamos로 보내지 못함", LogLevel.Warn);
            return;
        }
        Record($"선택 값 보냄: {Describe(data)}");
        if (s.Character != "") _resendDetect();   // Vishamos가 캐릭터를 바꾸면 감지 상태를 지우므로 다시 보낸다(공간만 바꾸면 지우지 않음)
    }

    long _charactersAsked;   // characters.get을 보낸 때(명세 03 §4.1k)

    /// <summary>characters.get을 보내고, 일정 시간 안에 답이 없으면 로그 탭에 남긴다(명세 10 §1.5c).</summary>
    async Task RequestCharactersAsync()
    {
        var id = ++_charactersRequestId;
        _charactersAsked = Stopwatch.GetTimestamp();
        _markSent();
        var client = _linkedClient();
        if (client == null || !await client.RequestVishamosCharactersAsync())
        {
            _mainForm.AddLog(Module.Vishamos, "캐릭터 목록을 요청하지 못함", LogLevel.Warn);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (id == _charactersRequestId && Characters == null && _linkedClient() != null)
            _mainForm.AddLog(Module.Vishamos, "캐릭터 목록 답이 없음", LogLevel.Warn);
    }

    /// <summary>spaces.get을 보내고, 일정 시간 안에 답이 없으면 로그 탭에 남긴다(명세 12 §1.1).</summary>
    async Task RequestSpacesAsync()
    {
        var id = ++_spacesRequestId;
        _markSent();
        var client = _linkedClient();
        if (client == null || !await client.RequestVishamosSpacesAsync())
        {
            _mainForm.AddLog(Module.Vishamos, "공간 목록을 요청하지 못함", LogLevel.Warn);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (id == _spacesRequestId && Spaces == null && _linkedClient() != null)
            _mainForm.AddLog(Module.Vishamos, "공간 목록 답이 없음", LogLevel.Warn);
    }

    /// <summary>space_images.get을 보내고, 5초 안에 답이 없으면 로그 탭에 남긴다(이전 목록은 유지, 명세 12 §5.3f)</summary>
    public async Task RequestSpaceImagesAsync()
    {
        var id = ++_imagesRequestId;
        var answers = _imagesAnswers;
        _markSent();
        var client = _linkedClient();
        if (client == null || !await client.RequestVishamosSpaceImagesAsync())
        {
            _mainForm.AddLog(Module.Vishamos, "배경 그림 목록을 요청하지 못함", LogLevel.Warn);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (id == _imagesRequestId && answers == _imagesAnswers && _linkedClient() != null)
            _mainForm.AddLog(Module.Vishamos, "배경 그림 목록 답이 없음", LogLevel.Warn);
    }

    /// <summary>space_objects.get을 보내고, 5초 안에 답이 없으면 로그 탭에 남긴다(이전 목록은 유지, 명세 12 §4.10)</summary>
    public async Task RequestSpaceObjectsAsync()
    {
        var id = ++_objectsRequestId;
        var answers = _objectsAnswers;
        _markSent();
        var client = _linkedClient();
        if (client == null || !await client.RequestVishamosSpaceObjectsAsync())
        {
            _mainForm.AddLog(Module.Vishamos, "소품 종류 목록을 요청하지 못함", LogLevel.Warn);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (id == _objectsRequestId && answers == _objectsAnswers && _linkedClient() != null)
            _mainForm.AddLog(Module.Vishamos, "소품 종류 목록 답이 없음", LogLevel.Warn);
    }

    public void OnSpaceObjects(IReadOnlyList<VishamosObjectKind> list)
    {
        _objectsAnswers++;
        ObjectKinds = list;
        Book.ObjectKinds = list.Select(k => k.Id).ToList();
        _mainForm.SetSpaceObjects(list);
        Answered?.Invoke(VishamosAnswer.SpaceObjects);
    }

    public void OnSpaceImages(IReadOnlyList<string> list)
    {
        _imagesAnswers++;
        SpaceImages = list;
        _mainForm.SetSpaceImages(list);
        Answered?.Invoke(VishamosAnswer.SpaceImages);
    }

    /// <summary>Vishamos config.get 답(config.set 뒤의 답 포함). 비샤모스 ⚙ 창의 칸은 호출한 쪽이 맞춘다</summary>
    public void OnConfig(VishamosConfig config)
    {
        _config = config;
        Version = config.Version;
        _mainForm.ApplyVishamosConfig(config);
        // 캐릭터와 움직임이 모두 맞는 답만 받는다(같은 체형에서 움직임만 바꿀 때 전환 전 답을 거르려고). 답에 motion이 없으면 캐릭터만 본다
        if (_pendingSwitch is { } pending && config.Character == pending.Character && (config.Motion == null || config.Motion == pending.Motion) && Selection != null)
        {
            Selection.Outfit = config.Outfit ?? "";   // 전환 뒤 Vishamos의 의상으로 선택 값을 맞춘다(명세 11 §1.2b)
            _pendingSwitch = null;
        }
        // 답의 outfit이 선택 값의 색 프리셋 의상과 다르면 색 프리셋을 비운다(명세 13 §4.2)
        if (Selection is { ColorPresetId.Length: > 0 } sel && config.Outfit != null
            && _colorPresets.FirstOrDefault(c => c.Id == sel.ColorPresetId) is { } cp && cp.Outfit != config.Outfit)
        {
            sel.ColorPresetId = "";
            PushColorView();
        }
        Answered?.Invoke(VishamosAnswer.Config);
        if (SettingsDialog == null) return;
        SettingsDialog.SetDeviceValue(MessageParser.ReconnectSecKey, config.ReconnectSec);
        SettingsDialog.SetDeviceValue(MessageParser.RegisterTimeoutSecKey, config.RegisterTimeoutSec);
    }

    public void OnCharacters(IReadOnlyList<VishamosCharacter> list)
    {
        Record($"[시간] 캐릭터 목록 답 {ListTimer.Ms(_charactersAsked)}");
        // 동작 이름은 애니메이터를 지원하는 캐릭터만 따로 받는다(명세 10 §1.5d-1)
        list = list.Select(c => c.Supports(VishamosMotion.Animator) && c.Sets is { Count: > 0 } ? c with { ActionsPending = true } : c).ToList();
        Characters = list;
        _mainForm.SetVishamosCharacters(list);
        Changed?.Invoke();
        _ = LoadActionsAsync(list);
    }

    int _actionsRun;   // 새 characters.get 답이나 연결 끊김마다 올려, 하던 받기를 그만둔다
    (string Character, int Set, TaskCompletionSource<IReadOnlyList<(string Layer, string State)>> Answer)? _actionsWait;

    /// <summary>무기마다 actions.get을 하나씩 보내 모두 끝나면 Characters를 한 번에 바꾼다(명세 10 §1.5d-1·§1.5d-2).
    /// 화면의 목록은 동작 이름을 쓰지 않으므로 다시 채우지 않는다(고른 상태를 되돌리지 않게). 키 편집 창과 MCP는 열 때·부를 때 Characters를 읽는다</summary>
    async Task LoadActionsAsync(IReadOnlyList<VishamosCharacter> list)
    {
        var run = ++_actionsRun;
        var start = Stopwatch.GetTimestamp();
        var missed = 0;
        var loaded = new List<VishamosCharacter>();
        foreach (var c in list)
        {
            if (!c.ActionsPending)
            {
                loaded.Add(c);
                continue;
            }
            var sets = new List<VishamosCharacterSet>();
            foreach (var s in c.Sets!)
            {
                var actions = await RequestActionsAsync(c.Id, s.Set);
                if (run != _actionsRun) return;
                if (actions == null) missed++;
                sets.Add(s with { Actions = actions ?? [] });
            }
            loaded.Add(c with { Sets = sets, ActionsPending = false });
        }
        Characters = loaded;
        Record($"[시간] 동작 목록 받기 {list.Where(c => c.ActionsPending).Sum(c => c.Sets!.Count)}번 {ListTimer.Ms(start)}");
        if (missed > 0) _mainForm.AddLog(Module.Vishamos, $"동작 목록을 {missed}개 받지 못함", LogLevel.Warn);
    }

    /// <summary>actions.get 하나를 보내고 답을 기다린다. 보내지 못했거나 5초 안에 답이 없으면 null</summary>
    async Task<IReadOnlyList<(string Layer, string State)>?> RequestActionsAsync(string character, int set)
    {
        var client = _linkedClient();
        if (client == null) return null;
        var answer = new TaskCompletionSource<IReadOnlyList<(string Layer, string State)>>();
        _actionsWait = (character, set, answer);
        _markSent();
        var timeout = Task.Delay(TimeSpan.FromSeconds(5));
        if (!await client.RequestVishamosActionsAsync(character, set)) return null;
        return await Task.WhenAny(answer.Task, timeout) == answer.Task ? answer.Task.Result : null;
    }

    /// <summary>기다리는 요청과 character·set이 맞지 않는 답은 버린다</summary>
    public void OnActions(string character, int set, IReadOnlyList<(string Layer, string State)> actions)
    {
        if (_actionsWait is { } wait && wait.Character == character && wait.Set == set) wait.Answer.TrySetResult(actions);
    }

    public void OnSpaces(IReadOnlyList<VishamosSpace> list)
    {
        Spaces = list;
        _mainForm.SetVishamosSpaces(list);
        Changed?.Invoke();   // 시냅스 프리셋 줄의 "매칭 안 됨"
        Answered?.Invoke(VishamosAnswer.Spaces);
    }

    /// <summary>기기 연결 표가 바뀌었을 때. 11 연결이 없어지면 목록을 비우고(명세 10 §1.5c), 없다가 생겼을 때만 목록을 요청하고 선택 값·감지 상태를 보낸다(명세 08 §6.3a).
    /// index가 여럿이어도 "하나라도 있음"으로만 본다</summary>
    public void OnDevicesChanged(bool linked, bool had)
    {
        if (!linked)
        {
            _config = null;
            Version = null;
            _actionsRun++;
            Characters = null;
            _mainForm.SetVishamosCharacters(null);
            Spaces = null;
            _mainForm.SetVishamosSpaces(null);
            Changed?.Invoke();   // 두 목록을 비운 뒤에 프리셋 줄을 다시 그린다
            SpaceImages = null;
            _mainForm.SetSpaceImages(null);
            ObjectKinds = null;
            Book.ObjectKinds = null;
            _mainForm.SetSpaceObjects(null);
            return;
        }
        if (had) return;
        _sentBody = null;   // 다시 켜진 Vishamos는 맨손이므로 선택 값의 무기를 보낸다(명세 10 §1.3e)
        _ = RequestCharactersAsync();
        _ = RequestSpacesAsync();
        _ = RequestSpaceObjectsAsync();   // 덱의 상호작용 칸이 종류의 상호작용을 알아야 한다(명세 16 §4.9)
        // 연결되면 사용자 선택 값을 먼저 보내고 감지 상태를 다시 보낸다(명세 10 §2.3, §2.7)
        if (Selection is { Character.Length: > 0 } or { Space.Length: > 0 }) _ = SendSelectionAsync();
        if (Selection is not { Character.Length: > 0 }) _resendDetect();
        _ = SendAsync(c => c.RequestVishamosConfigAsync());   // 버전을 받는다(명세 15 §4.7a). 보낼 값이 덮이지 않게 config.set 뒤에 보낸다
    }

    /// <summary>Vishamos에 config.get·config.set을 보낸다. 11 연결이 없으면 보내지 않는다(명세 07 §2.5).</summary>
    public async Task SendAsync(Func<SynapseClient, Task<bool>> send)
    {
        var client = _linkedClient();
        if (client == null) return;
        _markSent();
        if (!await send(client)) _mainForm.AddLog(Module.Vishamos, "비샤모스 설정 요청을 보내지 못함");
    }

    // ── 조작 기록 (명세 03 §4.1c) ───────────────────────────

    static void Record(string text) => FileLog.Record(Module.Vishamos, text);

    /// <summary>바꾸기를 보냈을 때(종류, 이름). 방송 타임라인에 적는다(명세 17 §2.2)</summary>
    public event Action<string, string>? Performed;

    /// <summary>조작 기록을 남기고 같은 자리에서 타임라인에도 알린다</summary>
    void Record(string text, string kind, string name)
    {
        Record(text);
        Performed?.Invoke(kind, name);
    }

    // 조합의 표시 이름. 캐릭터 목록에 없으면 id로 적는다
    string WeaponText(string? weapon, string? subWeapon) =>
        WeaponCombos.Build(Characters?.FirstOrDefault(c => c.Id == Selection?.Character))
            .FirstOrDefault(x => x.Weapon == weapon && x.SubWeapon == subWeapon)?.Text
        ?? (subWeapon == null ? weapon ?? "맨손" : $"{weapon ?? "맨손"} + {subWeapon}");

    /// <summary>보낸 config.set의 항목. 짧은 값은 함께 적고, 키 목록·색·면·소품 같은 것은 키 이름만 적는다</summary>
    static string Describe(JsonObject data) => string.Join(", ", data.Where(kv => kv.Key != "game").Select(kv =>
        kv.Key is "character" or "motion" or "outfit" or "weapon" or "sub_weapon" or "space" or "gesture"
            ? $"{kv.Key}={kv.Value?.ToString() ?? "없음"}" : kv.Key));

    // ── 모듈 공통 ───────────────────────────────────────────

    bool _wasLinked;   // 연결·끊김을 한 번씩만 기록하려는 직전 값. 서버가 끊겨 표가 비는 경우도 UpdateView에서 잡힌다

    /// <summary>열려 있는 비샤모스 ⚙ 창(config.get 답을 넣을 곳)</summary>
    public ModuleSettingsForm? SettingsDialog { get; set; }

    /// <summary>비샤모스 연결 상태(명세 03 §2.6, 명세 07 §1.2)</summary>
    public VishamosLink Link =>
        !_synapse.Registered ? VishamosLink.NotLinked
        : !_synapse.DeviceListReceived ? VishamosLink.Checking
        : _synapse.DeviceState(SynapseClient.VishamosSignature) switch
        {
            DeviceLinkState.Connected => VishamosLink.Connected,
            DeviceLinkState.Delay => VishamosLink.Delay,
            _ => VishamosLink.Offline,
        };

    public void Attach(SynapseClient client)
    {
        client.VishamosLogReceived += _mainForm.AddVishamosLog;
        client.VishamosConfigReceived += OnConfig;
        client.VishamosCharactersReceived += OnCharacters;
        client.VishamosActionsReceived += OnActions;
        client.VishamosSpacesReceived += OnSpaces;
        client.VishamosSpaceImagesReceived += OnSpaceImages;
        client.VishamosSpaceObjectsReceived += OnSpaceObjects;
    }

    public void Detach(SynapseClient client)
    {
        client.VishamosLogReceived -= _mainForm.AddVishamosLog;
        client.VishamosConfigReceived -= OnConfig;
        client.VishamosCharactersReceived -= OnCharacters;
        client.VishamosActionsReceived -= OnActions;
        client.VishamosSpacesReceived -= OnSpaces;
        client.VishamosSpaceImagesReceived -= OnSpaceImages;
        client.VishamosSpaceObjectsReceived -= OnSpaceObjects;
    }

    /// <summary>서버와 끊겨도 여기서는 비우지 않는다. 목록·답은 기기 연결 표에서 11이 없어질 때 OnDevicesChanged가 비운다(지금 동작 그대로)</summary>
    public void Clear() { }

    public string? UpdateView()
    {
        var link = Link;
        var linked = link is VishamosLink.Connected or VishamosLink.Delay;
        if (linked != _wasLinked)
        {
            _wasLinked = linked;
            Record(linked ? "연결됨" : "연결 끊김");
        }
        _mainForm.SetVishamosLink(link, _synapse.DeviceCount(SynapseClient.VishamosSignature));
        // 열려 있는 비샤모스 ⚙ 창: 연결이 생기면 값을 다시 읽고, 없어지면 칸을 막는다(명세 05 §1.7)
        if (SettingsDialog != null && SettingsDialog.SetDeviceLinked(link is VishamosLink.Connected or VishamosLink.Delay))
            _ = SendAsync(c => c.RequestVishamosConfigAsync());
        return null;
    }
}
