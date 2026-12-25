using System.Text.Json;
using System.Text.Json.Nodes;
using VishasController.Net;

namespace VishasController;

/// <summary>마이크 상태(명세 14 §3.5). Off = 꺼짐(OBS에서 음소거), On = 켜짐</summary>
public enum MicState { Unknown, On, Off }

/// <summary>
/// OBS 마이크 입력(명세 14 §3): 대상 입력 저장, 음소거 상태 읽기·이벤트 반영, 음소거 바꾸기.
/// 상태는 이 클래스 한 곳에 두고 Changed로 알린다(방송 탭, 나중에 위젯이 같이 구독). 화면은 요청 결과가 아니라 OBS 이벤트로 바뀐다(§3.7).
/// 모든 멤버는 UI 스레드에서 쓴다(OBS 이벤트·연결 상태는 호출한 쪽이 UI 스레드로 넘긴다).
/// </summary>
public sealed class ObsMicControl
{
    readonly ObsConnection _obs;
    readonly ObsSettings _settings;
    readonly Action _save;
    readonly Action<string, LogLevel> _log;
    MicState _state;
    int _seq;   // 읽기 요청이 늦게 끝나 더 새 상태(이벤트·대상 변경·끊김)를 덮지 않게 하는 번호

    /// <summary>상태, 대상 입력 이름이 바뀌었을 때</summary>
    public event Action? Changed;

    public MicState State => _state;

    /// <summary>대상 입력의 inputUuid(§3.2). 고르지 않았으면 ""</summary>
    public string TargetUuid => _settings.MicInputUuid;

    /// <summary>대상 입력 이름(표시용)</summary>
    public string TargetName => _settings.MicInputName;

    public ObsMicControl(ObsConnection obs, ObsSettings settings, Action save, Action<string, LogLevel> log)
    {
        _obs = obs;
        _settings = settings;
        _save = save;
        _log = log;
    }

    /// <summary>OBS 연결 상태가 바뀌었을 때. 연결되면 한 번 읽고, 끊기면 모름(§3.4·§3.5)</summary>
    public void OnLink(ObsLink link)
    {
        if (link == ObsLink.Connected) { _ = ReadAsync(); return; }
        _seq++;
        SetState(MicState.Unknown);
    }

    /// <summary>OBS 이벤트 중 마이크 대상에 해당하는 것을 반영한다(§3.4·§3.6)</summary>
    public void OnEvent(string type, JsonElement data)
    {
        if (TargetUuid == "" || Str(data, "inputUuid") != TargetUuid) return;
        switch (type)
        {
            case "InputMuteStateChanged":
                if (data.TryGetProperty("inputMuted", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    _seq++;
                    var next = m.GetBoolean() ? MicState.Off : MicState.On;
                    if (next != _state) FileLog.Record(Module.Obs, next == MicState.Off ? "마이크 음소거" : "마이크 음소거 해제");
                    SetState(next);
                }
                break;
            case "InputNameChanged":
                if (Str(data, "inputName") is { Length: > 0 } name) Rename(name);
                break;
            case "InputRemoved":
                _seq++;
                SetState(MicState.Unknown);   // 저장 값은 둔다. 같은 입력이 다시 생기면 연결할 때 읽힌다
                break;
        }
    }

    /// <summary>드롭다운 목록(§3.1): OBS 입력 중 GetInputMute가 성공하는 것. 연결 안 됐거나 요청이 실패하면 예외</summary>
    public async Task<IReadOnlyList<ObsInputInfo>> ListInputsAsync()
    {
        var d = await _obs.RequestAsync("GetInputList", null, CancellationToken.None);
        var all = new List<ObsInputInfo>();
        if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("inputs", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var i in arr.EnumerateArray())
            {
                var uuid = Str(i, "inputUuid");
                if (!string.IsNullOrEmpty(uuid)) all.Add(new ObsInputInfo(uuid, Str(i, "inputName") ?? ""));
            }
        }
        var ok = await Task.WhenAll(all.Select(async i =>
        {
            try { await GetMutedAsync(i.Uuid); return true; }
            catch { return false; }   // 소리가 없는 입력(요청이 거절됨)은 목록에서 뺀다
        }));
        var list = all.Where((_, n) => ok[n]).ToList();
        if (list.FirstOrDefault(i => i.Uuid == TargetUuid) is { } target) Rename(target.Name);   // 이름이 바뀐 채 놓친 경우 바로잡는다
        return list;
    }

    /// <summary>대상 입력을 고른다(uuid ""는 고르지 않음). 저장하고 한 번 읽는다(§3.2·§3.4)</summary>
    public void Select(string uuid, string name)
    {
        _settings.MicInputUuid = uuid;
        _settings.MicInputName = name;
        _save();
        _state = MicState.Unknown;
        Changed?.Invoke();
        _ = ReadAsync();
    }

    /// <summary>음소거를 바꾼다(§3.7). 상태는 여기서 고치지 않고 InputMuteStateChanged로 바뀐다</summary>
    public async Task ToggleAsync()
    {
        if (_state == MicState.Unknown) return;
        try
        {
            await _obs.RequestAsync("SetInputMute", new JsonObject { ["inputUuid"] = TargetUuid, ["inputMuted"] = _state == MicState.On }, CancellationToken.None);
        }
        catch (Exception e)
        {
            _log($"마이크 음소거 바꾸기 실패 ({(e is ObsRequestException ? e.Message : e.GetType().Name)})", LogLevel.Warn);
        }
    }

    async Task ReadAsync()
    {
        var seq = ++_seq;
        var uuid = TargetUuid;
        var state = MicState.Unknown;
        if (uuid != "")
        {
            try { state = await GetMutedAsync(uuid) ? MicState.Off : MicState.On; }
            catch { /* 대상 입력이 OBS에 없거나 연결이 없음: 모름(§3.5) */ }
        }
        if (seq == _seq) SetState(state);
    }

    async Task<bool> GetMutedAsync(string uuid)
    {
        var d = await _obs.RequestAsync("GetInputMute", new JsonObject { ["inputUuid"] = uuid }, CancellationToken.None);
        return d.GetProperty("inputMuted").GetBoolean();   // 키가 없거나 형식이 다르면 예외 → 호출한 쪽이 모름으로 처리
    }

    void Rename(string name)
    {
        if (name == _settings.MicInputName) return;
        _settings.MicInputName = name;
        _save();
        Changed?.Invoke();
    }

    void SetState(MicState state)
    {
        if (state == _state) return;
        _state = state;
        Changed?.Invoke();
    }

    static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
