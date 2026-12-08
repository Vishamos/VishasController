using System.Diagnostics;
using System.Media;
using System.Text.Json;
using System.Text.Json.Nodes;
using VishasController.Detect;
using VishasController.Net;
using VishasController.UI;
using VishasController.UI.Tabs;
using LinkState = VishasController.Net.LinkState;   // WinForms에도 같은 이름이 있다

namespace VishasController;

/// <summary>
/// 트레이 상주 본체. 창 없이 시작하고, 시냅스 연결 상태를 아이콘 색으로,
/// 새 채팅과 상태 변화를 알림 풍선으로 알린다.
/// </summary>
public sealed class TrayContext : ApplicationContext
{
    static readonly TimeSpan BalloonGap = TimeSpan.FromSeconds(4);   // 채팅 알림 최소 간격 (몰아서 표시)
    static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(5);  // 이 시간 안에 RestartLimit번 꺼지면 다시 켜지 않는다(명세 03 §3.2)
    const int RestartLimit = 3;

    readonly AppSettings _settings;
    readonly SynchronizationContext _ui;
    readonly NotifyIcon _tray;
    readonly TrayIcons _icons = new();
    readonly MainForm _mainForm;
    readonly ToolStripMenuItem _balloonItem;
    readonly ToolStripMenuItem _statusAlertItem;
    readonly ToolStripMenuItem _soundItem;
    readonly System.Windows.Forms.Timer _balloonTimer;
    readonly ServerProcess _server;
    readonly ServerProcess _vishamosProcess;   // 컨트롤러가 띄운 Vishamos(명세 05 §1.10). 끄는 기능은 없다
    readonly Queue<DateTime> _crashTimes = new();   // 다시 켜는 종료 코드(1 등)로 끝난 시각

    SynapseClient? _client;
    readonly ObsConnection _obs = new();   // OBS 직접 연결(명세 08 §2)
    readonly DetectRunner _detect;         // 화면 감지 실행(명세 08 §5·§6)
    LinkState _link = LinkState.Stopped;
    string _linkDetail = "";
    ChzzkState _chzzk = ChzzkState.Unknown;
    bool _everRegistered;
    LinkState _settledLink = LinkState.Stopped;   // 접속 중·등록 중을 뺀 마지막 단계(409 재시도마다 풍선이 반복되지 않게)
    int _pendingChats;          // 알림 간격 동안 쌓인 채팅 수
    ChzzkChat? _pendingLast;
    bool _balloonIsAuth;        // 마지막으로 띄운 풍선이 치지직 연동 알림인지 (클릭하면 인증 URL을 연다)
    bool _exiting;
    ModuleSettingsForm? _synapseDialog;   // 열려 있는 시냅스 ⚙️ 창(서버 설정 답을 넣을 곳)
    ModuleSettingsForm? _vishamosDialog;  // 열려 있는 비샤모스 ⚙ 창(config.get 답을 넣을 곳)
    ModuleSettingsForm? _bodyDialog;      // 열려 있는 바디 ⚙️ 창(config.get 답과 다시 재기 상태를 넣을 곳)
    readonly BodyControl _bodyControl;    // 바디 ▶️/⏹️·다시 재기 상태(명세 05 §6)
    bool _shutdownSent;                   // server.shutdown을 보냈고 아직 끊기지 않음
    string? _phaseText;                   // 등록 전 시냅스 줄에 연결 글자 대신 보일 서버 상태(예: "서버 꺼짐", 명세 03 §2.9)
    Health _phaseHealth;
    bool _autoRunPending;                 // "컨트롤러가 켜지면 자동 실행": 첫 접속 결과를 기다리는 중(명세 03 §2.7)
    string? _authUrl;                     // 치지직 인증 URL(명세 03 §6.1). 화면·로그·알림에 쓰지 않는다
    readonly Dictionary<int, DeviceConn> _devices = new();   // 기기 연결 표: 연결 번호 → 연결(명세 01 §3.6·§3.7). 서버와 끊기면 비운다
    bool _deviceListReceived;             // 등록 뒤 client.list를 받았는지(전에는 기기 점이 노랑, 명세 03 §2.8)
    long _lastVishamosSend;               // 마지막으로 11에 보낸 시각(Environment.TickCount64). 직후의 404를 로그에 남기지 않으려는 것(명세 07 §2.4)
    static readonly long NotFoundWindowMs = 3000;

    public TrayContext()
    {
        _settings = AppSettings.Load();

        // MainForm(Control)을 먼저 만들면 UI 스레드의 SynchronizationContext가 설치된다
        _mainForm = new MainForm();
        _mainForm.ModuleSettingsRequested += OpenModuleSettings;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _bodyControl = new BodyControl(SendBodySetAsync, (text, level) => _mainForm.AddLog(Module.Body, text, level));
        _bodyControl.Changed += OnBodyChanged;
        _bodyControl.ConfigRequested += () => _ = SendBodyAsync(c => c.RequestBodyConfigAsync());   // 31이 연결되면 값을 받는다(명세 05 §6.1)
        _mainForm.ModuleToggleRequested += m => { if (m == Module.Body) _ = _bodyControl.ToggleAsync(); };   // 페이스 ▶️는 Mod-1
        _server = new ServerProcess(_ui);
        _server.Exited += OnServerExited;
        _vishamosProcess = new ServerProcess(_ui);
        _vishamosProcess.Exited += _ => Refresh();   // 프로세스가 끝나면 ⏻를 다시 켠다
        _mainForm.VishamosRunRequested += OnVishamosRun;
        _autoRunPending = _settings.Synapse.AutoRun;
        _mainForm.ModuleRunRequested += m => { if (m == Module.Synapse) OnSynapseRun(); };   // 바디·페이스 ⏻는 Proc-1
        _mainForm.ChzzkAuthRequested += OpenAuthUrl;
        _mainForm.ObsSettingsRequested += OpenObsSettings;
        _obs.LinkChanged += link =>
        {
            _ui.Post(_ => _mainForm.SetObs(link), null);
            if (link == ObsLink.Connected)
            {
                _ = RefreshObsScenesAsync();
                _ui.Post(_ => _ = SendObsSelectionAsync(), null);   // 연결되면 사용자 선택 값을 보낸다(명세 10 §2.3)
            }
            else
            {
                Interlocked.Increment(ref _obsSceneSeq);   // 늦게 온 목록이 끊긴 뒤 화면을 덮지 않게
                _ui.Post(_ => ApplyObsScenes([], null), null);
            }
        };
        _obs.EventReceived += (type, data) =>
        {
            // 장면 바뀜·이름 변경·추가·삭제는 목록을 다시 받아 반영한다(명세 08 §3.1, §3.7)
            if (type is "CurrentProgramSceneChanged" or "SceneNameChanged" or "SceneListChanged" or "SceneCreated" or "SceneRemoved")
                _ = RefreshObsScenesAsync();
        };
        _mainForm.PresetAddRequested += () => EditPreset(null);
        _mainForm.PresetEditRequested += EditPreset;
        _mainForm.PresetApplyRequested += ApplyPreset;
        // 켤 때 사용자 선택 값을 시작 프리셋 값으로 채운다(명세 10 §2.2)
        if (_settings.Presets.FirstOrDefault(p => p.Start) is { } startPreset)
        {
            _selection = NextSelection(startPreset);
            _lastAppliedPreset = startPreset;
            ApplyPresetWatch(startPreset);   // 감지는 첫 장면 목록을 받을 때 이 연결로 시작한다
        }
        UpdatePresetViews();
        _mainForm.VishamosCharacterChosen += OnVishamosCharacterChosen;
        _mainForm.VishamosSpaceChosen += OnVishamosSpaceChosen;
        _mainForm.VishamosWeaponChosen += OnVishamosWeaponChosen;
        _mainForm.VishamosOutfitChosen += OnVishamosOutfitChosen;
        _mainForm.SetPoseRange(_settings.PoseRange);
        _mainForm.PoseRangeChanged += () => SaveQuickSettings("위치");
        _mainForm.ObsDetectSettingsRequested += OpenDetectSettings;
        _mainForm.ObsMakeWatchRequested += OnObsMakeWatch;
        _mainForm.ObsSceneKindChosen += OnObsSceneKindChosen;
        _mainForm.ObsSceneWatchChosen += OnObsSceneWatchChosen;
        _obs.LogEmitted += text => _ui.Post(_ => _mainForm.AddLog(Module.Obs, text), null);
        _detect = new DetectRunner(_obs, SendDetectAsync, text => _ui.Post(_ => _mainForm.AddLog(Module.Obs, text), null));
        _detect.StatusChanged += text => _ui.Post(_ => _mainForm.SetObsDetectStatus(text), null);   // 백그라운드에서 불릴 수 있어 UI로 넘긴다
        _mainForm.VishamosConfigGetRequested += () => _ = SendVishamosAsync(c => c.RequestVishamosConfigAsync());
        _mainForm.VishamosConfigSetRequested += data => _ = SendVishamosAsync(c => c.SetVishamosConfigAsync(data));
        _mainForm.PresetKeyEditRequested += OpenKeyEdit;

        // 빠른 설정(명세 02 §1.2). 창 열기는 왼쪽 클릭과 같아 메뉴에 두지 않는다.
        _balloonItem = new ToolStripMenuItem("알림", null, (_, _) => ToggleBalloon())
        { Checked = _settings.ShowBalloon };
        _statusAlertItem = new ToolStripMenuItem("중요 경고", null, (_, _) => ToggleStatusAlerts())
        { Checked = _settings.ShowStatusAlerts };
        _soundItem = new ToolStripMenuItem("알림 소리", null, (_, _) => ToggleSound())
        { Checked = _settings.PlaySound };

        var menu = new TrayMenu();
        menu.Items.Add(_balloonItem);
        menu.Items.Add(_statusAlertItem);
        menu.Items.Add(_soundItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, async (_, _) => await ExitAsync());

        _tray = new NotifyIcon
        {
            Icon = _icons.Get(Health.Warning),
            Text = "VishasController",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _mainForm.ShowAndActivate(); };
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonIsAuth && _authUrl != null) OpenAuthUrl();
            else _mainForm.ShowAndActivate();   // 마지막에 보던 탭으로 연다(명세 02 §1.3)
        };

        _balloonTimer = new System.Windows.Forms.Timer { Interval = (int)BalloonGap.TotalMilliseconds };
        _balloonTimer.Tick += (_, _) => FlushPendingBalloon();

        StartClient();
        _obs.Start(_settings.Obs.Url, () => EnvFile.Get(EnvFile.ObsPasswordKey));
        Refresh();
    }

    int _obsSceneSeq;                                   // 가장 최근 목록 요청만 반영하려는 번호
    IReadOnlyList<ObsSceneInfo> _obsScenes = [];        // UI 스레드에서만 접근
    string? _obsProgramUuid;

    /// <summary>OBS 장면 목록을 받아 화면에 반영한다. 끊김 등으로 실패하면 다음 이벤트·연결 때 다시 한다.</summary>
    async Task RefreshObsScenesAsync()
    {
        var seq = Interlocked.Increment(ref _obsSceneSeq);
        try
        {
            var (scenes, program) = await _obs.GetSceneListAsync(CancellationToken.None);
            _ui.Post(_ => { if (seq == Volatile.Read(ref _obsSceneSeq)) ApplyObsScenes(scenes, program); }, null);
        }
        catch (Exception) { /* 연결 끊김·응답 없음 */ }
    }

    void ApplyObsScenes(IReadOnlyList<ObsSceneInfo> scenes, string? programUuid)
    {
        _obsScenes = scenes;
        _obsProgramUuid = programUuid;
        // 이름이 바뀐 장면은 저장된 표시 이름만 고친다(명세 08 §3.7)
        var renamed = false;
        foreach (var s in scenes)
            if (_settings.Obs.Scenes.TryGetValue(s.Uuid, out var set) && set.Name != s.Name) { set.Name = s.Name; renamed = true; }
        // 프리셋에 저장된 장면 이름도 따라 고친다(명세 10 §3.4a)
        var presetRenamed = false;
        foreach (var p in _settings.Presets)
            if (p.SceneUuid != "" && scenes.FirstOrDefault(s => s.Uuid == p.SceneUuid) is { } scene && scene.Name != p.SceneName)
            {
                p.SceneName = scene.Name;
                presetRenamed = true;
            }
        if (renamed || presetRenamed) SaveObsScenes();
        if (presetRenamed) UpdatePresetViews();
        _mainForm.SetObsScenes(_obsScenes, _obsProgramUuid, _settings.Obs.Scenes);
        _detect.Update(_obsProgramUuid, _settings.Obs.Scenes);
    }

    /// <summary>감지 키 누름·뗌을 Vishamos로 보낸다(백그라운드 스레드에서 불림). Synapse에 등록돼 있지 않으면 버린다(명세 08 §6.3)</summary>
    async Task<bool> SendDetectAsync(int rawcode, bool down)
    {
        var c = _client;
        if (c == null || _link != LinkState.Registered) return false;
        _lastVishamosSend = Environment.TickCount64;   // 11이 없어 오는 404는 로그에 남기지 않는다(명세 08 §6.4)
        return await c.SendDetectKeyAsync(rawcode, down);
    }

    PresetSetting? _lastAppliedPreset;   // 마지막으로 적용한 프리셋(Mod-19가 채운다, 명세 10 §3.3)

    IReadOnlyList<VishamosCharacter>? _characters;   // Vishamos 캐릭터 목록(명세 10 §1.5c). 메모리에만 두고, 연결이 끊기면 비운다. UI 스레드에서만 접근
    int _charactersRequestId;   // 요청마다 올려서 오래된 "답 없음" 확인을 버린다
    IReadOnlyList<VishamosSpace>? _spaces;   // Vishamos 공간 목록(명세 12 §1.1). 메모리에만 두고, 연결이 끊기면 비운다. UI 스레드에서만 접근
    int _spacesRequestId;

    PresetSetting? _selection;   // 사용자 선택 값(명세 10 §2.1). 저장하지 않는다. UI 스레드에서만 접근

    /// <summary>프리셋 목록의 적용 표시와 키 편집 버튼을 맞춘다(명세 10 §3.1a·§3.3)</summary>
    void UpdatePresetViews() => _mainForm.SetPresets(_settings.Presets, _lastAppliedPreset, CanEditKeys);

    /// <summary>쓰는 움직임(명세 10 §1.3b). 보내기·키 편집·키 저장이 모두 이것을 쓴다</summary>
    string EffectiveMotion(PresetSetting p) => VishamosMotion.Effective(p.Motion, _characters?.FirstOrDefault(c => c.Id == p.Character));

    /// <summary>키 편집 버튼을 켤 프리셋: 캐릭터가 있을 때(트래킹도 편집한다, 명세 10 §3.1a)</summary>
    bool CanEditKeys(PresetSetting p) => p.Character != "";

    /// <summary>공간 목록에서 ▶를 눌렀다: 확인 없이 space만 보내고 선택 값의 공간을 바꾼다. 프리셋은 고치지 않는다. 감지 상태는 다시 보내지 않는다.
    /// 위치 창이 열려 있으면 ▶를 누를 수 없고 창을 닫을 때 위치를 보내므로 여기서는 space만 보낸다(명세 12 §2.3)</summary>
    async void OnVishamosSpaceChosen(string id)
    {
        try
        {
            var client = _client;
            if (client == null || _link != LinkState.Registered || DeviceState(SynapseClient.VishamosSignature) == null) return;
            _selection ??= new PresetSetting { KeepWeapon = true };
            _selection.Space = id;
            UpdatePresetViews();
            _lastVishamosSend = Environment.TickCount64;
            if (!await client.SetVishamosConfigAsync(new System.Text.Json.Nodes.JsonObject { ["space"] = id }.ToJsonString()))
                _mainForm.AddLog(Module.Vishamos, "공간 전환을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"공간 전환 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>무기 목록에서 ▶를 눌렀다: 확인 없이 무기만 보내고 선택 값의 주무기·보조무기를 누른 뒤의 값으로 바꾼다. 프리셋은 고치지 않는다.
    /// 주무기 쪽이면 weapon과 sub_weapon을 함께, 보조무기 쪽이면 sub_weapon만 보낸다. 감지 키는 다시 누르지 않는다(명세 11 §1.4b·§1.4c)</summary>
    async void OnVishamosWeaponChosen(string? weapon, string? subWeapon, bool mainChosen)
    {
        try
        {
            var client = _client;
            if (client == null || _link != LinkState.Registered || DeviceState(SynapseClient.VishamosSignature) == null) return;
            _selection ??= new PresetSetting();
            _selection.Weapon = weapon;
            _selection.SubWeapon = subWeapon;
            _selection.KeepWeapon = false;
            UpdatePresetViews();
            var data = new System.Text.Json.Nodes.JsonObject();
            if (mainChosen) data["weapon"] = weapon;
            data["sub_weapon"] = subWeapon;
            _lastVishamosSend = Environment.TickCount64;
            if (!await client.SetVishamosConfigAsync(data.ToJsonString()))
                _mainForm.AddLog(Module.Vishamos, "무기 변경을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"무기 변경 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>의상 목록에서 ▶를 눌렀다: 확인 없이 outfit만 보내고 선택 값의 의상을 바꾼다. 프리셋은 고치지 않는다(명세 11 §1.4f)</summary>
    async void OnVishamosOutfitChosen(string id)
    {
        try
        {
            var client = _client;
            if (client == null || _link != LinkState.Registered || DeviceState(SynapseClient.VishamosSignature) == null) return;
            _selection ??= new PresetSetting { KeepWeapon = true };
            _selection.Outfit = id;
            _pendingSwitch = null;   // 늦게 온 전환 답의 의상이 방금 고른 의상을 덮지 않게
            _lastVishamosSend = Environment.TickCount64;
            if (!await client.SetVishamosConfigAsync(new JsonObject { ["outfit"] = id }.ToJsonString()))
                _mainForm.AddLog(Module.Vishamos, "의상 변경을 Vishamos로 보내지 못함", LogLevel.Warn);
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"의상 변경 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    (string Character, string Motion)? _sentBody;   // 이번 11 연결에서 마지막으로 보낸 캐릭터와 움직임. 이것과 같으면 Vishamos가 무기를 되돌리지 않는다(명세 10 §1.3e)

    (string Character, string Motion)? _pendingSwitch;   // 목록에서 전환을 보낸 캐릭터와 움직임. 그 config.get 답의 outfit으로 선택 값 의상을 맞춘다(명세 11 §1.2b)

    /// <summary>캐릭터 목록에서 줄을 골랐다: 확인 없이 character·motion만 보내고 선택 값의 캐릭터와 움직임을 바꾼다. 프리셋은 고치지 않는다(명세 11 §1.2b, 10 §2.4)</summary>
    async void OnVishamosCharacterChosen(string id, string motion)
    {
        try
        {
            if (_client == null || _link != LinkState.Registered || DeviceState(SynapseClient.VishamosSignature) == null) return;
            _selection ??= new PresetSetting { KeepWeapon = true };
            _selection.Character = id;
            _selection.Motion = motion;
            _selection.Outfit = "";   // 답이 오면 Vishamos가 고른 의상으로 맞춘다
            DropMissingWeapons(_selection);
            _pendingSwitch = (id, motion);
            _sentBody = (id, EffectiveMotion(_selection));
            UpdatePresetViews();
            _lastVishamosSend = Environment.TickCount64;
            // 키는 선택 값 그대로 함께 보낸다(공간은 뺀다, 명세 11 §1.2b·10 §2.3a)
            if (!await _client.SetVishamosConfigAsync(BuildCharacterData(_selection).ToJsonString()))
            {
                _pendingSwitch = null;
                _sentBody = null;
                _mainForm.AddLog(Module.Vishamos, "캐릭터 전환을 Vishamos로 보내지 못함", LogLevel.Warn);
                return;
            }
            _detect.ResendCurrent();   // Vishamos가 캐릭터를 바꾸면 감지 상태를 지우므로 다시 보낸다(명세 10 §2.7)
        }
        catch (Exception e) { _mainForm.AddLog(Module.Vishamos, $"캐릭터 전환 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>프리셋을 적용한 뒤의 사용자 선택 값. 무기가 "(현재 유지)"이거나 캐릭터가 비어 무기를 보내지 않는 프리셋이면 지금 선택 값의 무기를 이어받는다(명세 10 §1.3e)</summary>
    PresetSetting NextSelection(PresetSetting p)
    {
        var next = new PresetSetting
        {
            SceneUuid = p.SceneUuid, SceneName = p.SceneName, Character = p.Character, Motion = p.Motion, Outfit = p.Outfit, Space = p.Space,
            Weapon = p.Weapon, SubWeapon = p.SubWeapon,
            Keys = p.Keys?.Select(k => k.Clone()).ToList(),
        };
        if (!p.KeepWeapon && p.Character != "") return next;
        next.Weapon = _selection?.Weapon;
        next.SubWeapon = _selection?.SubWeapon;
        next.KeepWeapon = _selection?.KeepWeapon ?? true;
        DropMissingWeapons(next);
        return next;
    }

    /// <summary>선택 값의 캐릭터 목록에 없는 무기를 맨손·없음으로 바꾼다(명세 11 §1.2b). 캐릭터 목록을 모르면 그대로 둔다</summary>
    void DropMissingWeapons(PresetSetting s)
    {
        if (_characters?.FirstOrDefault(c => c.Id == s.Character) is not { } character) return;
        if (s.Weapon != null && !WeaponCombos.MainSets(character).Any(w => w.Weapon == s.Weapon)) s.Weapon = null;
        if (s.SubWeapon != null && !WeaponCombos.SubSets(character).Any(w => w.Weapon == s.SubWeapon)) s.SubWeapon = null;
    }

    /// <summary>▶: 사용자 선택 값을 프리셋 값으로 바꾸고 연결된 모듈에 보낸다(명세 10 §2.4·§2.5).</summary>
    void ApplyPreset(PresetSetting preset)
    {
        _selection = NextSelection(preset);
        _lastAppliedPreset = preset;
        UpdatePresetViews();
        if (ApplyPresetWatch(preset))   // 감시 장면 연결이 바뀌면 OBS 탭 표시와 감지를 새로 맞춘다(명세 10 §2.4b, 08 §7.7)
        {
            _mainForm.SetObsScenes(_obsScenes, _obsProgramUuid, _settings.Obs.Scenes);
            _detect.Update(_obsProgramUuid, _settings.Obs.Scenes);
        }
        _ = SendObsSelectionAsync();
        _ = SendVishamosSelectionAsync(preset.KeepWeapon);
    }

    /// <summary>프리셋에 감시 장면이 있고 프리셋 장면이 게임이면 그 게임 장면의 감시 장면 연결을 바꿔 저장한다(명세 10 §2.4b). 바뀌었으면 true</summary>
    bool ApplyPresetWatch(PresetSetting preset)
    {
        var scenes = _settings.Obs.Scenes;
        if (preset.WatchUuid == "" || !scenes.TryGetValue(preset.SceneUuid, out var game) || game.Kind != ObsSceneKind.Game
            || !scenes.TryGetValue(preset.WatchUuid, out var watcher) || watcher.Kind != ObsSceneKind.Watcher
            || game.Watch == preset.WatchUuid) return false;
        game.Watch = preset.WatchUuid;
        SaveObsScenes();
        return true;
    }

    /// <summary>OBS가 연결돼 있으면 선택한 장면으로 전환한다. 실패는 로그 탭에만 남긴다(명세 10 §2.9).</summary>
    async Task SendObsSelectionAsync()
    {
        var uuid = _selection?.SceneUuid;
        if (string.IsNullOrEmpty(uuid) || !_obs.IsConnected) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _obs.RequestAsync("SetCurrentProgramScene", new System.Text.Json.Nodes.JsonObject { ["sceneUuid"] = uuid }, cts.Token);
        }
        catch (ObsRequestException e) { _mainForm.AddLog(Module.Obs, $"프리셋 장면 전환 실패 (요청 {e.RequestType}, 코드 {e.Code})", LogLevel.Warn); }
        catch (Exception e) { _mainForm.AddLog(Module.Obs, $"프리셋 장면 전환 실패 ({e.GetType().Name})", LogLevel.Warn); }
    }

    /// <summary>캐릭터와 함께 보낼 config.set 내용(명세 10 §2.3a): character, motion(쓰는 움직임), game(항상 null), 키 목록(트래킹이면 set_keys만), weapon·sub_weapon(무기를 모르면 뺌, §1.3e), outfit(있을 때). 공간은 호출한 쪽이 더한다</summary>
    JsonObject BuildCharacterData(PresetSetting s)
    {
        var motion = EffectiveMotion(s);
        var data = new JsonObject { ["character"] = s.Character, ["motion"] = motion, ["game"] = null };
        KeyLists.AddTo(data, s.KeysOrDefault(), motion);
        if (!s.KeepWeapon)
        {
            data["weapon"] = s.Weapon;   // 맨손·없음은 null. character·motion을 바꾸면 Vishamos가 맨손으로 되돌리므로 함께 보낸다
            data["sub_weapon"] = s.SubWeapon;
        }
        if (s.Outfit != "") data["outfit"] = s.Outfit;
        return data;
    }

    /// <summary>Vishamos에 연결돼 있으면 character·game·키 목록 셋·outfit·space를 한 config.set으로 보내고, 감지 상태를 다시 보낸다(명세 10 §2.3a, §2.7).
    /// keepWeapon이면 캐릭터와 움직임이 그대로일 때 무기를 빼서, 키로 바꾼 무기도 유지한다(§1.3e)</summary>
    async Task SendVishamosSelectionAsync(bool keepWeapon = false)
    {
        var s = _selection;
        if (s == null || (s.Character == "" && s.Space == "")) return;
        if (_client == null || _link != LinkState.Registered || DeviceState(SynapseClient.VishamosSignature) == null) return;
        // 캐릭터가 비면 character·game·키·outfit은 보내지 않고 공간만 보낸다(명세 10 §1.6)
        var data = s.Character != "" ? BuildCharacterData(s) : new JsonObject();
        if (s.Character != "")
        {
            var body = (s.Character, EffectiveMotion(s));
            if (keepWeapon && _sentBody == body)
            {
                data.Remove("weapon");
                data.Remove("sub_weapon");
            }
            _sentBody = body;
        }
        if (s.Space != "") data["space"] = s.Space;
        _lastVishamosSend = Environment.TickCount64;
        if (!await _client.SetVishamosConfigAsync(data.ToJsonString()))
        {
            _sentBody = null;
            _mainForm.AddLog(Module.Vishamos, "프리셋 값을 Vishamos로 보내지 못함", LogLevel.Warn);
            return;
        }
        if (s.Character != "") _detect.ResendCurrent();   // Vishamos가 캐릭터를 바꾸면 감지 상태를 지우므로 다시 보낸다(공간만 바꾸면 지우지 않음)
    }

    /// <summary>characters.get을 보내고, 일정 시간 안에 답이 없으면 로그 탭에 남긴다(명세 10 §1.5c).</summary>
    async Task RequestCharactersAsync()
    {
        var id = ++_charactersRequestId;
        _lastVishamosSend = Environment.TickCount64;
        if (_client == null || !await _client.RequestVishamosCharactersAsync())
        {
            _mainForm.AddLog(Module.Vishamos, "캐릭터 목록을 요청하지 못함", LogLevel.Warn);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (id == _charactersRequestId && _characters == null && DeviceState(SynapseClient.VishamosSignature) != null)
            _mainForm.AddLog(Module.Vishamos, "캐릭터 목록 답이 없음", LogLevel.Warn);
    }

    /// <summary>spaces.get을 보내고, 일정 시간 안에 답이 없으면 로그 탭에 남긴다(명세 12 §1.1).</summary>
    async Task RequestSpacesAsync()
    {
        var id = ++_spacesRequestId;
        _lastVishamosSend = Environment.TickCount64;
        if (_client == null || !await _client.RequestVishamosSpacesAsync())
        {
            _mainForm.AddLog(Module.Vishamos, "공간 목록을 요청하지 못함", LogLevel.Warn);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (id == _spacesRequestId && _spaces == null && DeviceState(SynapseClient.VishamosSignature) != null)
            _mainForm.AddLog(Module.Vishamos, "공간 목록 답이 없음", LogLevel.Warn);
    }

    /// <summary>프리셋 편집 창을 연다. null이면 새로 추가한다(명세 10 §3.4).</summary>
    void EditPreset(PresetSetting? preset)
    {
        PresetSetting? copy = null;
        using (var form = new PresetEditForm(preset, _obsScenes.Where(s =>
            !(_settings.Obs.Scenes.TryGetValue(s.Uuid, out var set) && set.Kind == ObsSceneKind.Watcher)).ToList(), _characters,
            _settings.Obs.Scenes, _obsScenes.Where(s => _settings.Obs.Scenes.TryGetValue(s.Uuid, out var set) && set.Kind == ObsSceneKind.Watcher).ToList(), _spaces))   // 감시용 장면은 뺀다(명세 10 §3.4)
        {
            var result = form.ShowDialog(_mainForm);
            if (result == DialogResult.Abort && preset != null)
            {
                _settings.Presets.Remove(preset);
                if (_lastAppliedPreset == preset) _lastAppliedPreset = null;
            }
            else if (result is DialogResult.OK or DialogResult.Retry)
            {
                var target = preset ?? new PresetSetting();
                form.WriteTo(target);
                if (preset == null) _settings.Presets.Add(target);
                if (target == _lastAppliedPreset) _selection = NextSelection(target);   // 적용한 프리셋을 고치면 선택 값도 새 값으로. 바로 보내지는 않는다(명세 10 §2.4a)
                if (target.Start)   // "시작 시"는 하나만(명세 10 §2.2)
                    foreach (var other in _settings.Presets.Where(o => o != target)) other.Start = false;
                if (result == DialogResult.Retry)   // 복사: 고치던 내용을 원본에 저장한 뒤 키까지 복사해 끝에 더한다(명세 10 §3.4d)
                {
                    copy = target.Clone();
                    copy.Name = $"{target.Name} 복사";
                    copy.Start = false;
                    _settings.Presets.Add(copy);
                }
            }
            else return;
        }
        SaveObsScenes();
        UpdatePresetViews();
        if (copy != null) EditPreset(copy);
    }

    void OnObsSceneKindChosen(string uuid, ObsSceneKind kind)
    {
        var scenes = _settings.Obs.Scenes;
        if (!scenes.TryGetValue(uuid, out var set))
            scenes[uuid] = set = new ObsSceneSetting { Name = _obsScenes.FirstOrDefault(s => s.Uuid == uuid)?.Name ?? "" };
        set.Kind = kind;
        if (kind != ObsSceneKind.Game) set.Watch = null;
        if (kind != ObsSceneKind.Watcher)
            foreach (var other in scenes.Values.Where(o => o.Watch == uuid)) other.Watch = null;   // 감시용이 아니게 된 장면을 가리키던 연결을 푼다
        SaveObsScenes();
        _mainForm.SetObsScenes(_obsScenes, _obsProgramUuid, scenes);
        _detect.Update(_obsProgramUuid, scenes);
    }

    void OnObsSceneWatchChosen(string uuid, string? watchUuid)
    {
        if (!_settings.Obs.Scenes.TryGetValue(uuid, out var set) || set.Kind != ObsSceneKind.Game) return;
        set.Watch = watchUuid;
        SaveObsScenes();
        _mainForm.SetObsScenes(_obsScenes, _obsProgramUuid, _settings.Obs.Scenes);
        _detect.Update(_obsProgramUuid, _settings.Obs.Scenes);
    }

    bool _makingWatch;   // 감시 장면 만드는 중이면 다시 누른 것을 무시

    /// <summary>게임 장면의 "감시 장면 만들기"(명세 08 §3.5a): 소스 고르기 → OBS에 새 장면 만들기 → 종류·연결 설정.</summary>
    async void OnObsMakeWatch(string gameUuid)
    {
        if (_makingWatch) return;
        if (!_settings.Obs.Scenes.TryGetValue(gameUuid, out var gameSet) || gameSet.Kind != ObsSceneKind.Game) return;
        var gameName = _obsScenes.FirstOrDefault(s => s.Uuid == gameUuid)?.Name ?? gameSet.Name;
        _makingWatch = true;
        try
        {
            IReadOnlyList<ObsSourceItem> sources;
            try { sources = await ObsSceneBuilder.GetSourcesAsync(_obs, gameUuid, CancellationToken.None); }
            catch (Exception ex) { ShowWatchError(ex); return; }
            if (sources.Count == 0)
            {
                MessageBox.Show(_mainForm, "이 장면에 소스가 없습니다.", "감시 장면 만들기", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var form = new WatchSourceForm(gameName, sources);
            if (form.ShowDialog(_mainForm) != DialogResult.OK) return;

            ObsSceneInfo created;
            try { created = await ObsSceneBuilder.CreateWatchSceneAsync(_obs, gameUuid, gameName, form.Chosen, CancellationToken.None); }
            catch (Exception ex) { ShowWatchError(ex); return; }   // 만들다 만 장면은 빌더가 지웠다

            _settings.Obs.Scenes[created.Uuid] = new ObsSceneSetting { Name = created.Name, Kind = ObsSceneKind.Watcher };
            gameSet.Watch = created.Uuid;
            SaveObsScenes();
            _ = RefreshObsScenesAsync();   // OBS 장면 목록에 새 장면을 반영
            _mainForm.AddLog(Module.Obs, "감시 장면을 만들었습니다.");
        }
        finally { _makingWatch = false; }
    }

    void ShowWatchError(Exception ex)
    {
        // OBS 응답 글자·이름이 섞일 수 있어 예외 종류만 보여 준다(명세 08 §8).
        // 단 OBS 요청 실패는 요청 이름과 코드만 담은 우리 글자(ObsClient.RequestAsync)라 함께 보여 준다.
        var detail = ex is ObsRequestException ? ex.Message : ex.GetType().Name;
        MessageBox.Show(_mainForm, $"감시 장면을 만들지 못했습니다. ({detail})", "감시 장면 만들기",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void SaveObsScenes()
    {
        try { _settings.Save(); }
        catch (Exception ex)
        {
            // 경로가 섞일 수 있어 예외 종류만 보여 준다.
            MessageBox.Show(_mainForm, $"설정을 저장하지 못했습니다. ({ex.GetType().Name})", "OBS 장면",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>OBS 탭 감시용 장면의 "⚙ 감지 설정": 모달 창(명세 08 §7). 창이 열려 있는 동안만 실시간 점수를 낸다.</summary>
    void OpenDetectSettings(string sceneUuid)
    {
        var name = _obsScenes.FirstOrDefault(s => s.Uuid == sceneUuid)?.Name ?? "";
        // 창이 열려 있는 동안 감지를 멈춘다(동시 캡처 부담·편집 중 전송 방지). 닫으면 저장된 설정으로 이어 간다
        _detect.Suspend();
        try
        {
            using var form = new DetectSettingsForm(sceneUuid, name, _obs);
            form.ShowDialog(_mainForm);
        }
        finally { _detect.Resume(); }
    }

    /// <summary>OBS 탭 "⚙ 연결 설정":저장하면 끊고 바로 다시 연결한다(명세 08 §2.1·§2.4a).</summary>
    async void OpenObsSettings()
    {
        using var dialog = new ObsSettingsForm(_settings.Obs.Url);
        if (dialog.ShowDialog(_mainForm) != DialogResult.OK) return;
        try
        {
            _settings.Obs.Url = dialog.Url;
            _settings.Save();
            await _obs.RestartAsync(dialog.Url, () => EnvFile.Get(EnvFile.ObsPasswordKey));
        }
        catch (Exception ex)
        {
            // 파일 쓰기 실패 등. 경로·비밀번호가 섞일 수 있어 예외 종류만 보여 준다.
            MessageBox.Show(_mainForm, $"설정을 저장하지 못했습니다. ({ex.GetType().Name})", "OBS 연결 설정",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void ToggleBalloon()
    {
        _settings.ShowBalloon = !_settings.ShowBalloon;
        _balloonItem.Checked = _settings.ShowBalloon;
        SaveQuickSettings();
    }

    void ToggleStatusAlerts()
    {
        _settings.ShowStatusAlerts = !_settings.ShowStatusAlerts;
        _statusAlertItem.Checked = _settings.ShowStatusAlerts;
        SaveQuickSettings();
    }

    void ToggleSound()
    {
        _settings.PlaySound = !_settings.PlaySound;
        _soundItem.Checked = _settings.PlaySound;
        SaveQuickSettings();
    }

    /// <summary>빠른 설정·위치 창 슬라이더 범위 저장. 실패해도 바꾼 값은 앱을 끌 때까지 쓴다(명세 02 §1.5, 12 §2.4b)</summary>
    void SaveQuickSettings(string title = "빠른 설정")
    {
        try { _settings.Save(); }
        catch (Exception ex)
        {
            // 경로가 섞일 수 있어 예외 종류만 보여 준다. 메인 창이 숨어 있을 수 있어 부모 창은 지정하지 않는다.
            MessageBox.Show($"설정을 저장하지 못했습니다. ({ex.GetType().Name})", title,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ── 서버 연결 ───────────────────────────────────────────

    void StartClient()
    {
        if (!AppSettings.TryParseServerUrl(_settings.ServerUrl, out var uri))
        {
            _link = LinkState.Stopped;
            _linkDetail = "서버 주소가 올바르지 않음";
            _mainForm.AddLog(Module.Synapse, _linkDetail);
            return;
        }
        _client = new SynapseClient(uri, _ui);
        _client.LinkStateChanged += OnLinkStateChanged;
        _client.ChatReceived += OnChat;
        _client.ChzzkStateChanged += OnChzzkState;
        _client.ServerLogReceived += OnServerLog;
        _client.ServerConfigReceived += OnServerConfig;
        _client.ServerError += OnServerError;
        _client.VishamosLogReceived += _mainForm.AddVishamosLog;
        _client.VishamosConfigReceived += OnVishamosConfig;
        _client.BodyLogReceived += OnBodyLog;
        _client.BodyConfigReceived += OnBodyConfig;
        _client.VishamosCharactersReceived += OnVishamosCharacters;
        _client.VishamosSpacesReceived += OnVishamosSpaces;
        _client.ClientListReceived += OnClientList;
        _client.ClientStatusReceived += OnClientStatus;
        _client.Start();
    }

    void OnServerLog(ServerLog log) => _mainForm.AddLog(Module.Synapse, log.Text, log.Level, log.Time.LocalDateTime);   // 풍선은 띄우지 않는다(명세 03 §5.4)

    void OnServerError(int code, string msg)
    {
        if (code == 404 && Environment.TickCount64 - _lastVishamosSend < NotFoundWindowMs) return;   // 11로 보낸 직후의 404는 남기지 않는다(명세 07 §2.4). 연결 상태는 이것으로 판단하지 않는다
        _mainForm.AddLog(Module.Synapse, $"에러 {code} {msg}");   // 등록 뒤 서버 에러는 로그 탭에만(명세 01 §2.9)
    }

    void OnVishamosConfig(VishamosConfig config)
    {
        _mainForm.ApplyVishamosConfig(config);
        // 캐릭터와 움직임이 모두 맞는 답만 받는다(같은 체형에서 움직임만 바꿀 때 전환 전 답을 거르려고). 답에 motion이 없으면 캐릭터만 본다
        if (_pendingSwitch is { } pending && config.Character == pending.Character && (config.Motion == null || config.Motion == pending.Motion) && _selection != null)
        {
            _selection.Outfit = config.Outfit ?? "";   // 전환 뒤 Vishamos의 의상으로 선택 값을 맞춘다(명세 11 §1.2b)
            _pendingSwitch = null;
        }
        if (_vishamosDialog == null) return;
        _vishamosDialog.SetDeviceValue(MessageParser.ReconnectSecKey, config.ReconnectSec);
        _vishamosDialog.SetDeviceValue(MessageParser.RegisterTimeoutSecKey, config.RegisterTimeoutSec);
    }

    /// <summary>바디 로그(from 31)를 로그 탭 "바디"에 넣는다. 풍선은 없다(명세 05 §6.7). 결과 로그는 다시 재기 안내 글자에도 쓴다(§6.5)</summary>
    void OnBodyLog(DeviceLog log)
    {
        _mainForm.AddLog(Module.Body, log.Text, log.Level, log.Time.LocalDateTime);
        _bodyControl.OnLog(log.Message);
    }

    void OnBodyConfig(BodyConfig config)
    {
        _bodyControl.OnConfig(config);
        if (_bodyDialog == null) return;
        // 답에 키가 없거나 범위 밖이면 그 칸은 비활성이 된다(명세 05 §6.2). 고치던 칸은 덮지 않는다(§1.7a)
        _bodyDialog.SetDeviceValue(MessageParser.SeatRadiusMKey, config.SeatRadiusM);
        _bodyDialog.SetDeviceValue(MessageParser.DisconnectPauseMinKey, config.DisconnectPauseMin);
        _bodyDialog.SetDeviceValue(MessageParser.ReconnectSecKey, config.ReconnectSec);
        _bodyDialog.SetDeviceValue(MessageParser.RegisterTimeoutSecKey, config.RegisterTimeoutSec);
    }

    /// <summary>바디 상태가 바뀌었을 때: 줄의 ▶️/⏹️와 열려 있는 ⚙️ 창의 다시 재기 버튼을 맞춘다</summary>
    void OnBodyChanged()
    {
        _mainForm.SetBodyToggle(_bodyControl.ToggleOn, _bodyControl.ToggleEnabled);
        _bodyDialog?.SetCalibration(_bodyControl.CalibrateEnabled, _bodyControl.CalibrateText);
    }

    bool BodyLinked() => _client != null && _link == LinkState.Registered && DeviceState(SynapseClient.BodySignature) != null;

    /// <summary>바디에 config.get·config.set을 보낸다. 31 연결이 없으면 보내지 않는다(명세 05 §6.1)</summary>
    async Task SendBodyAsync(Func<SynapseClient, Task<bool>> send)
    {
        if (!BodyLinked()) return;
        _lastVishamosSend = Environment.TickCount64;   // 11·31 공통: 보낸 직후의 404를 로그에 남기지 않는다
        if (!await send(_client!)) _mainForm.AddLog(Module.Body, "바디 설정 요청을 보내지 못함", LogLevel.Warn);
    }

    /// <summary>BodyControl이 쓰는 config.set 보내기. 실패는 BodyControl이 로그에 남기므로 여기서는 결과만 돌려준다</summary>
    Task<bool> SendBodySetAsync(string dataJson)
    {
        if (!BodyLinked()) return Task.FromResult(false);
        _lastVishamosSend = Environment.TickCount64;
        return _client!.SetBodyConfigAsync(dataJson);
    }

    void OnVishamosCharacters(IReadOnlyList<VishamosCharacter> list)
    {
        _characters = list;
        _mainForm.SetVishamosCharacters(list);
        UpdatePresetViews();
    }

    void OnVishamosSpaces(IReadOnlyList<VishamosSpace> list)
    {
        _spaces = list;
        _mainForm.SetVishamosSpaces(list);
    }

    /// <summary>
    /// 일부러 끊고 다시 접속한다(명세 01 §2.9·§2.9a). 끊김·재연결 풍선을 띄우지 않고, 끊는 동안 🟢가 남지 않게 먼저 "접속 중"으로 둔다(§2.9b).
    /// log가 있으면 로그 탭에 한 줄 남긴다.
    /// </summary>
    async Task RestartClientAsync(string? log)
    {
        var old = _client;
        _client = null;
        _link = LinkState.Connecting;   // 새 클라이언트의 첫 "접속 중"이 등록됨→끊김으로 보이지 않게 한다
        _linkDetail = "";
        ClearDevices();
        _everRegistered = false;
        _settledLink = LinkState.Stopped;
        _chzzk = ChzzkState.Unknown;
        _authUrl = null;
        if (log != null) _mainForm.AddLog(Module.Synapse, log);
        Refresh();
        if (old != null)
        {
            // 멈추기 전에 올려 둔 이벤트가 나중에 UI 스레드에서 돌아도 받지 않게 모두 뗀다
            old.LinkStateChanged -= OnLinkStateChanged;
            old.ChatReceived -= OnChat;
            old.ChzzkStateChanged -= OnChzzkState;
            old.ServerLogReceived -= OnServerLog;
            old.ServerConfigReceived -= OnServerConfig;
            old.ServerError -= OnServerError;
            old.VishamosLogReceived -= _mainForm.AddVishamosLog;
            old.VishamosConfigReceived -= OnVishamosConfig;
            old.BodyLogReceived -= OnBodyLog;
            old.BodyConfigReceived -= OnBodyConfig;
            old.VishamosCharactersReceived -= OnVishamosCharacters;
            old.VishamosSpacesReceived -= OnVishamosSpaces;
            old.ClientListReceived -= OnClientList;
            old.ClientStatusReceived -= OnClientStatus;
            await old.StopAsync();
        }
        StartClient();
        Refresh();
    }

    void OnLinkStateChanged(LinkState state, string detail)
    {
        var prev = _link;
        _link = state;
        _linkDetail = detail;

        if (state != LinkState.Registered)
        {
            _chzzk = ChzzkState.Unknown;   // 서버와 끊기면 치지직 상태도 알 수 없다
            _authUrl = null;               // 인증 URL도 버린다(명세 03 §6.1)
            ClearDevices();                // 기기 연결 표도 비운다. 다시 등록하면 client.list로 받는다(명세 01 §3.4)
        }

        bool shutDown = prev == LinkState.Registered && state != LinkState.Registered && _shutdownSent;
        if (shutDown)
        {
            // 서버 끄기를 보낸 뒤 끊긴 것은 의도한 종료라 끊김 풍선을 띄우지 않는다(명세 03 §4.2).
            // _shutdownSent는 남겨 두어, 띄운 서버가 끝나도 다시 켜지 않게 한다(다음 등록·실행 때 지움)
            SetPhase("서버 꺼짐", Health.Error);
        }
        else if (prev == LinkState.Registered && state != LinkState.Registered && state != LinkState.Stopped)
            ShowBalloon("서버 연결 끊김", "다시 접속하는 동안 채팅을 받지 못합니다.", ToolTipIcon.Warning, status: true);
        else if (state == LinkState.Registered && _everRegistered)
            ShowBalloon("서버 다시 연결됨", "끊긴 동안의 채팅은 받지 못했습니다.", ToolTipIcon.Info, status: true);
        else if (state == LinkState.Unsupported && prev != LinkState.Unsupported)
            ShowBalloon("서버가 컨트롤러를 지원하지 않음", "서버에 시그니처 41이 아직 없습니다. 1분마다 다시 시도합니다.", ToolTipIcon.Error, status: true);

        // 등록 거부(403·409)는 이 상태로 바뀌는 순간 한 번만 알린다(명세 03 §1.6)
        if (state is LinkState.Forbidden or LinkState.Conflict && _settledLink != state)
            ShowBalloon("서버 등록 거부", Describe().server, ToolTipIcon.Error, status: true);
        if (state is not (LinkState.Connecting or LinkState.Registering)) _settledLink = state;

        if (state == LinkState.Registered)
        {
            _everRegistered = true;
            _phaseText = null;
            _shutdownSent = false;
            _detect.ResendCurrent();   // 다시 연결되면 현재 확정 값을 한 번 보낸다(명세 08 §6.3)
        }
        // 403·409는 재시도 예정("· 60초 후 다시 시도")까지 로그에 남긴다(명세 01 §2.7·§2.8, 03 §4). 이 설명은 고정 글자라 주소가 섞이지 않는다
        _mainForm.AddLog(Module.Synapse, state is LinkState.Forbidden or LinkState.Conflict ? detail : LinkText());
        // 자동 실행: 먼저 접속해 보고 첫 접속이 실패했을 때만 서버를 띄운다(명세 03 §2.7). 거부(403·409·404)는 실패로 보지 않는다
        if (_autoRunPending && state is not (LinkState.Connecting or LinkState.Registering))
        {
            _autoRunPending = false;
            if (state == LinkState.Waiting) StartServer();
        }
        if (_synapseDialog != null && (prev == LinkState.Registered) != (state == LinkState.Registered))
        {
            _synapseDialog.SetDeviceLinked(state == LinkState.Registered);
            if (state == LinkState.Registered) _ = RequestServerConfigAsync();
        }
        Refresh();
    }

    /// <summary>등록 전 시냅스 줄에 보일 서버 상태를 정하고 로그에 남긴다. 등록되면 지워진다.</summary>
    void SetPhase(string text, Health health)
    {
        if (_phaseText != text) _mainForm.AddLog(Module.Synapse, text);   // 끊김과 종료 코드가 둘 다 "서버 꺼짐"을 정할 수 있다
        _phaseText = text;
        _phaseHealth = health;
    }

    // ── 서버 실행·종료 코드 (명세 03 §2·§3) ─────────────────

    void StartServer()
    {
        if (_server.IsRunning) return;
        var folder = _settings.Synapse.Path;
        if (folder.Length == 0) return;   // 폴더가 비었으면 아무것도 하지 않는다(명세 03 §2.5)
        _shutdownSent = false;
        var failure = _server.Start(folder);
        if (failure == null) SetPhase("서버 시작 중", Health.Warning);
        else SetPhase(failure, Health.Error);
        Refresh();
    }

    /// <summary>비샤모스 ⏻: 설정의 실행 경로로 Vishamos를 실행한다. 실패하면 로그와 메시지 상자(명세 05 §1.10).</summary>
    void OnVishamosRun()
    {
        var path = _settings.Vishamos.Path;
        if (path.Length == 0) return;
        var failure = _vishamosProcess.StartExecutable(path);   // 사유에는 경로를 넣지 않는다
        if (failure != null)
        {
            _mainForm.AddLog(Module.Vishamos, $"Vishamos 실행 실패: {failure}", LogLevel.Error);
            MessageBox.Show(_mainForm, failure, "Vishamos 실행", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Refresh();
    }

    void OnServerExited(int code)
    {
        _mainForm.AddLog(Module.Synapse, $"서버 종료 코드 {code}");   // 명세 03 §3.4

        // 0, 또는 서버 끄기를 보낸 뒤: 다시 켜지 않는다(명세 03 §3.1·§4.2)
        if (code == 0 || _shutdownSent)
        {
            SetPhase("서버 꺼짐", Health.Error);
        }
        else if (code is >= 2 and <= 5)
        {
            var text = code switch
            {
                2 => "서버 시작 실패: .env 로드 실패",
                3 => "서버 시작 실패: 설정 파일 읽기 실패",
                4 => "서버 시작 실패: 포트 사용 중(이미 실행 중일 수 있음)",   // 접속 시도는 계속한다
                _ => "서버 시작 실패",
            };
            SetPhase(text, Health.Error);
            ShowBalloon("서버 시작 실패", text, ToolTipIcon.Error, status: true);
        }
        else
        {
            // 1과 그 밖의 코드: 다시 켠다. 5분 안에 3번 끝나면 멈춘다(명세 03 §3.2)
            var now = DateTime.UtcNow;
            _crashTimes.Enqueue(now);
            while (_crashTimes.Peek() < now - RestartWindow) _crashTimes.Dequeue();
            if (_crashTimes.Count >= RestartLimit)
            {
                _crashTimes.Clear();
                SetPhase("서버가 계속 꺼짐", Health.Error);
                ShowBalloon("서버가 계속 꺼짐", "5분 안에 3번 꺼져 다시 켜지 않습니다. 시냅스 로그를 확인해 주세요.", ToolTipIcon.Error, status: true);
            }
            else
            {
                StartServer();
                return;   // StartServer가 Refresh한다
            }
        }
        Refresh();
    }

    // ── 서버 명령 (명세 03 §4) ──────────────────────────────

    /// <summary>시냅스 ⏻: 등록 전에는 서버 실행, 등록 뒤에는 확인 창을 거쳐 서버 끄기(명세 05 §1.1·§4.1).</summary>
    void OnSynapseRun()
    {
        if (_link != LinkState.Registered) { StartServer(); return; }
        // 방송 중 잘못 누르면 채팅이 끊기므로 확인 창을 거친다
        var answer = MessageBox.Show(_mainForm, "서버를 끕니다. 방송 중이면 채팅을 받지 못하게 됩니다.\n서버를 끌까요?", "서버 끄기",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes) _ = ShutdownServerAsync();
    }

    async Task ShutdownServerAsync()
    {
        if (_client == null || _link != LinkState.Registered) return;
        _shutdownSent = true;
        Refresh();   // 끊길 때까지 ⏻ 비활성
        bool sent = await _client.SendShutdownAsync();
        if (!sent) _shutdownSent = false;
        _mainForm.AddLog(Module.Synapse, sent ? "서버 끄기 요청 보냄" : "서버 끄기 요청을 보내지 못함");
        if (!sent) Refresh();
    }

    async Task RequestServerConfigAsync()
    {
        if (_client == null) return;
        if (!await _client.RequestConfigAsync()) _mainForm.AddLog(Module.Synapse, "서버 설정 요청을 보내지 못함");
    }

    // ── 기기 연결 상태 (명세 01 §3.6∼§3.8, 명세 03 §2.6∼§2.8) ──

    void ClearDevices()
    {
        _devices.Clear();
        _deviceListReceived = false;
    }

    /// <summary>client.list: 표를 통째로 바꾼다.</summary>
    void OnClientList(IReadOnlyList<DeviceConn> conns)
    {
        var had = DeviceState(SynapseClient.VishamosSignature) != null;
        _devices.Clear();
        foreach (var c in conns) _devices[c.Index] = c;
        _deviceListReceived = true;
        ResendDetectIfVishamosAppeared(had);
        Refresh();
    }

    /// <summary>11 연결이 없다가 생겼을 때만 감지 확정 값을 한 번 다시 보낸다(명세 08 §6.3a). index가 여럿이어도 "하나라도 있음"으로만 본다</summary>
    void ResendDetectIfVishamosAppeared(bool had)
    {
        if (DeviceState(SynapseClient.VishamosSignature) == null)   // 연결이 끊기면 목록을 비운다(명세 10 §1.5c)
        {
            _characters = null;
            _mainForm.SetVishamosCharacters(null);
            UpdatePresetViews();
            _spaces = null;
            _mainForm.SetVishamosSpaces(null);
            return;
        }
        if (had) return;
        _sentBody = null;   // 다시 켜진 Vishamos는 맨손이므로 선택 값의 무기를 보낸다(명세 10 §1.3e)
        _ = RequestCharactersAsync();
        _ = RequestSpacesAsync();
        // 연결되면 사용자 선택 값을 먼저 보내고 감지 상태를 다시 보낸다(명세 10 §2.3, §2.7)
        if (_selection is { Character.Length: > 0 } or { Space.Length: > 0 }) _ = SendVishamosSelectionAsync();
        if (_selection is not { Character.Length: > 0 }) _detect.ResendCurrent();
    }

    /// <summary>client.status: connected·delay면 넣거나 바꾸고, disconnected면 뺀다. reason은 쓰지 않는다.</summary>
    void OnClientStatus(DeviceConn conn)
    {
        var had = DeviceState(SynapseClient.VishamosSignature) != null;
        if (conn.State == DeviceLinkState.Disconnected) _devices.Remove(conn.Index);
        else _devices[conn.Index] = conn;
        ResendDetectIfVishamosAppeared(had);
        Refresh();
    }

    /// <summary>한 시그니처의 연결을 합친다: 하나라도 connected면 Connected, 아니고 delay가 있으면 Delay, 없으면 null(명세 03 §2.7).</summary>
    DeviceLinkState? DeviceState(int signature)
    {
        DeviceLinkState? result = null;
        foreach (var d in _devices.Values)
        {
            if (d.Signature != signature) continue;
            if (d.State == DeviceLinkState.Connected) return DeviceLinkState.Connected;
            result = DeviceLinkState.Delay;
        }
        return result;
    }

    /// <summary>기기 점 색(명세 03 §2.8): 시냅스 미등록 🔴, 등록 뒤 client.list 전 🟡, 그 뒤 연결됨 🟢 / 지연 🟡 / 없음 🔴.</summary>
    Health DeviceHealth(int signature) =>
        _link != LinkState.Registered ? Health.Error
        : !_deviceListReceived ? Health.Warning
        : DeviceState(signature) switch
        {
            DeviceLinkState.Connected => Health.Ok,
            DeviceLinkState.Delay => Health.Warning,
            _ => Health.Error,
        };

    VishamosLink VishamosLinkState() =>
        _link != LinkState.Registered ? VishamosLink.NotLinked
        : !_deviceListReceived ? VishamosLink.Checking
        : DeviceState(SynapseClient.VishamosSignature) switch
        {
            DeviceLinkState.Connected => VishamosLink.Connected,
            DeviceLinkState.Delay => VishamosLink.Delay,
            _ => VishamosLink.Offline,
        };

    /// <summary>프리셋의 키 편집 창을 연다(명세 11 §2.1·§2.2). 연결과 관계없이 열린다. 저장하면 프리셋에 넣고 settings.json에 저장한다</summary>
    void OpenKeyEdit(PresetSetting preset)
    {
        using var form = new KeyEditForm(preset, _characters?.FirstOrDefault(c => c.Id == preset.Character), EffectiveMotion(preset), keys => SavePresetKeys(preset, keys), DetectKeyNames(preset));
        form.ShowDialog(_mainForm);
    }

    /// <summary>감지 키 코드 → "묶음: 항목" 이름(명세 11 §2.8). 감시 장면은 프리셋의 값, 비었으면 그 게임 장면에 연결된 것. 없거나 읽지 못하면 빈 표</summary>
    Dictionary<int, string> DetectKeyNames(PresetSetting preset)
    {
        var names = new Dictionary<int, string>();
        var watch = preset.WatchUuid;
        if (watch == "" && _settings.Obs.Scenes.TryGetValue(preset.SceneUuid, out var game)) watch = game.Watch ?? "";
        if (watch == "" || DetectStore.Load(watch) is not { } cfg) return names;
        foreach (var g in cfg.Groups)
        {
            foreach (var i in g.Items) if (i.Key is { } k) names[k] = $"{g.Name}: {i.Name}";
            if (g.NoneKey is { } n) names[n] = $"{g.Name}: 없음";
        }
        return names;
    }

    /// <summary>키 편집 창의 저장. 파일 저장에 실패하면 프리셋을 되돌리고 false(명세 11 §2.12). 마지막으로 적용한 프리셋이면 선택 값도 바꾸고 키를 바로 보낸다(명세 10 §2.4c)</summary>
    bool SavePresetKeys(PresetSetting preset, List<PresetKey> keys)
    {
        var old = preset.Keys;
        preset.Keys = keys;
        try { _settings.Save(); }
        catch (Exception ex)
        {
            preset.Keys = old;
            _mainForm.AddLog(Module.Vishamos, $"프리셋 키를 저장하지 못함 ({ex.GetType().Name})", LogLevel.Warn);   // 경로가 섞일 수 있어 예외 종류만
            return false;
        }
        if (preset != _lastAppliedPreset || _selection == null) return true;
        _selection.Keys = keys.Select(k => k.Clone()).ToList();
        // 선택 값의 캐릭터나 쓰는 움직임이 프리셋과 다르면(캐릭터 탭에서 전환) 보내지 않는다
        var motion = EffectiveMotion(preset);
        if (_selection.Character == preset.Character && preset.Character != "" && EffectiveMotion(_selection) == motion)
            _ = SendVishamosAsync(c => c.SetVishamosConfigAsync(KeyLists.ToJson(_selection.KeysOrDefault(), motion)));
        return true;
    }

    /// <summary>Vishamos에 config.get·config.set을 보낸다. 11 연결이 없으면 보내지 않는다(명세 07 §2.5).</summary>
    async Task SendVishamosAsync(Func<SynapseClient, Task<bool>> send)
    {
        if (_client == null || _link != LinkState.Registered || DeviceState(SynapseClient.VishamosSignature) == null) return;
        _lastVishamosSend = Environment.TickCount64;
        if (!await send(_client)) _mainForm.AddLog(Module.Vishamos, "비샤모스 설정 요청을 보내지 못함");
    }

    /// <summary>서버 config.get 답. config.set 뒤에도 이 답이 최종 값이다(명세 03 §4.4).</summary>
    void OnServerConfig(int minutes)
    {
        _mainForm.AddLog(Module.Synapse, $"서버 자동 종료 시간: {minutes}분");
        _synapseDialog?.SetDeviceValue(ModuleSettingsForm.ShutdownKey, minutes);
    }

    void OnChzzkState(ChzzkState state, string authUrl)
    {
        var prev = _chzzk;
        _chzzk = state;

        // 인증 URL: 새로 오면 바꾸고, auth_required를 벗어나면 버린다(명세 03 §6.1). URL 없는 auth_required는 기억한 것을 둔다
        bool newAuthUrl = false;
        if (state != ChzzkState.AuthRequired) _authUrl = null;
        else if (authUrl.Length > 0 && authUrl != _authUrl)
        {
            _authUrl = authUrl;
            newAuthUrl = true;
            _mainForm.AddLog(Module.Chzzk, "인증 URL 받음");   // URL은 쓰지 않는다(명세 03 §6.4)
        }
        if (prev != state)
        {
            _mainForm.AddLog(Module.Chzzk, "상태: " + MessageParser.StateValue(state));
            switch (state)
            {
                case ChzzkState.Disconnected:
                    ShowBalloon("치지직 연결 끊김", "서버가 다시 연결하는 중입니다. 이 동안의 채팅은 받지 못합니다.", ToolTipIcon.Warning, status: true);
                    break;
                case ChzzkState.AuthRequired when !newAuthUrl:   // URL이 같이 왔으면 아래 연동 풍선 하나만
                    ShowBalloon("치지직 재로그인 필요", "서버 PC에서 콘솔에 나온 인증 URL로 로그인해 주세요.", ToolTipIcon.Error, status: true);
                    break;
                case ChzzkState.Disabled:
                    ShowBalloon("치지직 연동 꺼짐", "서버가 치지직 연동을 하지 않고 있습니다. 서버 설정을 확인한 뒤 서버를 다시 켜 주세요.", ToolTipIcon.Error, status: true);
                    break;
                case ChzzkState.Connected when prev is ChzzkState.Disconnected or ChzzkState.AuthRequired:
                    ShowBalloon("치지직 다시 연결됨", "채팅을 다시 받습니다.", ToolTipIcon.Info, status: true);
                    break;
            }
        }
        // 자동으로 브라우저를 열지 않는다. 풍선이나 "치지직 연동" 버튼을 누르면 연다(명세 03 §6.2)
        if (newAuthUrl)
            ShowBalloon("치지직 연동 필요", "이 알림이나 치지직 탭의 \"치지직 연동\" 버튼을 누르면 로그인 페이지가 열립니다.",
                ToolTipIcon.Error, status: true, auth: true);
        Refresh();
    }

    /// <summary>기억한 인증 URL을 검사해 기본 브라우저로 연다(명세 03 §6.3). URL은 로그에 쓰지 않는다.</summary>
    void OpenAuthUrl()
    {
        if (_authUrl == null) return;
        if (!MessageParser.TryParseAuthUrl(_authUrl, out var uri))
        {
            _mainForm.AddLog(Module.Chzzk, "인증 URL 형식이 올바르지 않음");
            return;
        }
        try
        {
            // https인 것을 확인한 해석 결과만 셸로 넘긴다(기본 브라우저가 연다)
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            _mainForm.AddLog(Module.Chzzk, $"브라우저를 열지 못함 ({ex.GetType().Name})");
        }
    }

    // ── 채팅 알림 ───────────────────────────────────────────

    void OnChat(ChzzkChat chat)
    {
        _mainForm.AddChat(chat);
        if (_mainForm.IsBeingWatched) return;   // 보고 있으면 알릴 필요 없음

        if (!_balloonTimer.Enabled)
        {
            // 첫 채팅은 바로 알리고, 이후 BalloonGap 동안 온 것은 모아서 한 번에
            ShowChatBalloon(chat, 1);
            _balloonTimer.Start();
        }
        else
        {
            _pendingChats++;
            _pendingLast = chat;
        }
    }

    void FlushPendingBalloon()
    {
        if (_pendingChats == 0 || _pendingLast == null || _mainForm.IsBeingWatched)   // 그 사이 보기 시작했으면 알리지 않는다
        {
            _pendingChats = 0;
            _pendingLast = null;
            _balloonTimer.Stop();
            return;
        }
        ShowChatBalloon(_pendingLast, _pendingChats);
        _pendingChats = 0;
        _pendingLast = null;
    }

    void ShowChatBalloon(ChzzkChat last, int count)
    {
        var title = count == 1 ? $"{last.Nickname}" : $"새 채팅 {count}개";
        var role = last.RoleLabel.Length > 0 ? $"[{last.RoleLabel}] " : "";
        var body = count == 1 ? role + last.DisplayContent : $"{role}{last.Nickname}: {last.DisplayContent}";
        ShowBalloon(title, body, ToolTipIcon.None, status: false);
    }

    /// <param name="status">true면 상태 알림("중요 경고" 설정), false면 채팅 알림("알림" 설정)</param>
    /// <param name="auth">true면 누를 때 치지직 인증 URL을 여는 풍선</param>
    void ShowBalloon(string title, string text, ToolTipIcon icon, bool status, bool auth = false)
    {
        if (_exiting) return;
        if (status ? !_settings.ShowStatusAlerts : !_settings.ShowBalloon) return;
        if (text.Length > 200) text = text[..200] + "…";
        _tray.ShowBalloonTip(5000, title, text.Length == 0 ? " " : text, icon);
        _balloonIsAuth = auth;
        if (_settings.PlaySound) SystemSounds.Asterisk.Play();
    }

    // ── 표시 갱신 ───────────────────────────────────────────

    void Refresh()
    {
        var (serverText, chzzkText) = Describe();

        // 트레이 아이콘 색은 시냅스 점 색 그대로다(명세 02 §2.4·§2.7, 명세 03 §2.9)
        var synapseHealth = _link != LinkState.Registered && _phaseText != null ? _phaseHealth : _link switch
        {
            LinkState.Registered => Health.Ok,
            LinkState.Unsupported or LinkState.Forbidden or LinkState.Conflict => Health.Error,
            LinkState.Stopped => _client == null ? Health.Error : Health.Warning,   // 클라이언트 없음 = 주소 형식 오류, 있으면 시작 전
            LinkState.Waiting => Health.Error,   // 재접속 대기
            _ => Health.Warning,
        };
        _tray.Icon = _icons.Get(synapseHealth);

        var tip = $"VishasController\n서버: {serverText}\n치지직: {chzzkText}";
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;

        // ⏻ 실행: 등록되지 않았고 띄운 서버가 살아 있지 않을 때만. 끄기: 등록됐고 끄기를 아직 보내지 않았을 때만(명세 05 §2.6)
        bool runEnabled = _link == LinkState.Registered
            ? !_shutdownSent
            : _link is not (LinkState.Forbidden or LinkState.Conflict) && !_server.IsRunning;
        _mainForm.SetSynapse(synapseHealth, SynapseText(), _link == LinkState.Registered, runEnabled);
        _mainForm.SetChzzkAuth(_authUrl != null);

        var chzzkTabHealth = _link != LinkState.Registered ? Health.Error
            : _chzzk == ChzzkState.Unknown ? Health.Warning   // 상태 대기
            : ChzzkHealth(_chzzk);
        _mainForm.SetChzzk(chzzkTabHealth);

        _mainForm.SetDevices(DeviceHealth(SynapseClient.BodySignature), DeviceHealth(SynapseClient.FaceSignature));
        // 바디: 연결이 생기면 값을 받고, 없어지면 받은 값을 버린다. 열려 있는 ⚙️ 창은 칸을 막는다(명세 05 §6.1, §1.7)
        var bodyLinked = BodyLinked();
        _bodyControl.SetLinked(bodyLinked);
        _bodyDialog?.SetDeviceLinked(bodyLinked);
        var vishamosLink = VishamosLinkState();
        _mainForm.SetVishamosLink(vishamosLink, _devices.Values.Count(d => d.Signature == SynapseClient.VishamosSignature));
        // ⏻ 실행: 경로가 쓸 수 있고, 11이 연결돼 있지 않고, 띄운 프로세스가 살아 있지 않을 때만(명세 05 §1.10)
        _mainForm.SetVishamosRunEnabled(vishamosLink is not (VishamosLink.Connected or VishamosLink.Delay)
            && !_vishamosProcess.IsRunning && ServerProcess.IsUsableExecutable(_settings.Vishamos.Path));
        // 열려 있는 비샤모스 ⚙ 창: 연결이 생기면 값을 다시 읽고, 없어지면 칸을 막는다(명세 05 §1.7)
        if (_vishamosDialog != null && _vishamosDialog.SetDeviceLinked(vishamosLink is VishamosLink.Connected or VishamosLink.Delay))
            _ = SendVishamosAsync(c => c.RequestVishamosConfigAsync());
    }

    static Health ChzzkHealth(ChzzkState s) => s switch
    {
        ChzzkState.Connected => Health.Ok,
        ChzzkState.Disconnected or ChzzkState.AuthRequired or ChzzkState.Disabled => Health.Error,
        _ => Health.Warning,
    };

    (string server, string chzzk) Describe()
    {
        string server = _link switch
        {
            LinkState.Stopped => string.IsNullOrEmpty(_linkDetail) ? "중지" : _linkDetail,
            LinkState.Connecting => "접속 중",
            LinkState.Registering => "등록 중",
            LinkState.Registered => "연결됨",
            LinkState.Waiting => WaitingText(),
            LinkState.Unsupported => "41 미지원(서버 업데이트 필요)",
            LinkState.Forbidden => "같은 PC 주소(localhost)로 접속해야 함",
            LinkState.Conflict => "다른 컨트롤러가 이미 연결됨",
            _ => "",
        };
        string chzzk = _chzzk switch
        {
            ChzzkState.Connected => "채팅 받는 중",
            ChzzkState.Disconnected => "재연결 중(채팅 못 받음)",
            ChzzkState.AuthRequired => "재로그인 필요",
            ChzzkState.Disabled => "연동 꺼짐",
            _ => _link == LinkState.Registered ? "상태 대기" : "-",
        };
        return (server, chzzk);
    }

    /// <summary>시냅스 줄 글자. 등록 전에는 서버 상태(서버 꺼짐 등)가 있으면 그것을, 없으면 연결 단계 글자를 쓴다.</summary>
    string SynapseText() => _link != LinkState.Registered && _phaseText != null ? _phaseText : LinkText();

    /// <summary>
    /// 시냅스 줄·로그에 쓰는 연결 단계 글자. 접속 중 설명(주소)과 끊긴 이유(예외 문구에 호스트가 섞일 수 있음)는 넣지 않는다.
    /// </summary>
    string LinkText()
    {
        switch (_link)
        {
            case LinkState.Registered:
                return "연결됨";
            case LinkState.Connecting:
                return "접속 중";
            default:
                return Describe().server;
        }
    }

    /// <summary>
    /// 재접속 대기 글자. 설명은 "{이유} · N초 후 다시 접속" 형식인데, 이유(예외 문구)에 서버 호스트가 섞일 수 있어
    /// 트레이 툴팁·시냅스 줄·로그 어디에도 이유는 쓰지 않는다(CLAUDE.md 안전 규칙 1).
    /// </summary>
    string WaitingText()
    {
        int i = _linkDetail.LastIndexOf(" · ", StringComparison.Ordinal);
        return i >= 0 ? "연결 끊김" + _linkDetail[i..] : "연결 끊김";
    }

    // ── 설정·종료 ───────────────────────────────────────────

    async void OpenModuleSettings(Module module)
    {
        try
        {
            var current = _settings.ModuleOf(module);
            bool isSynapse = module == Module.Synapse;
            bool isVishamos = module == Module.Vishamos;
            bool isBody = module == Module.Body;
            bool vishamosLinked = VishamosLinkState() is VishamosLink.Connected or VishamosLink.Delay;
            using var dlg = new ModuleSettingsForm(module, current, isSynapse ? _settings.ServerUrl : null,
                isVishamos ? vishamosLinked : isBody ? BodyLinked() : _link == LinkState.Registered);
            DialogResult result;
            if (isSynapse)
            {
                _synapseDialog = dlg;
                if (_link == LinkState.Registered) _ = RequestServerConfigAsync();   // 창을 열 때 서버 값을 받는다(명세 03 §4.4)
                try { result = dlg.ShowDialog(_mainForm); }
                finally { _synapseDialog = null; }
            }
            else if (isVishamos)
            {
                _vishamosDialog = dlg;
                _ = SendVishamosAsync(c => c.RequestVishamosConfigAsync());   // 창을 열 때 값을 받는다(명세 07 §2.1 ④). 연결이 없으면 보내지 않는다
                try { result = dlg.ShowDialog(_mainForm); }
                finally { _vishamosDialog = null; }
            }
            else if (isBody)
            {
                _bodyDialog = dlg;
                dlg.CalibrateClicked += () => _ = _bodyControl.CalibrateAsync();   // [확인]과 상관없이 바로 보낸다(명세 05 §6.4)
                _bodyControl.ResetResult();   // 지난 결과 글자는 지우고 시작한다
                OnBodyChanged();
                _ = SendBodyAsync(c => c.RequestBodyConfigAsync());   // 창을 열 때 값을 받는다(명세 05 §6.1). 연결이 없으면 보내지 않는다
                try { result = dlg.ShowDialog(_mainForm); }
                finally { _bodyDialog = null; }
            }
            else result = dlg.ShowDialog(_mainForm);
            if (result != DialogResult.OK) return;

            // 바뀐 경우만 보낸다. 답(config.get)은 OnServerConfig·ApplyVishamosConfig가 받는다
            var changed = dlg.ChangedDeviceValues;
            if (isSynapse && changed.TryGetValue(ModuleSettingsForm.ShutdownKey, out var minutes)
                && _client != null && !await _client.SetShutdownMinutesAsync((int)minutes))
                _mainForm.AddLog(Module.Synapse, "서버 설정을 보내지 못함");
            if (isVishamos && changed.Count > 0)
            {
                var data = JsonSerializer.Serialize(changed);
                await SendVishamosAsync(c => c.SetVishamosConfigAsync(data));
            }

            if (isBody && changed.Count > 0)
            {
                var bodyData = JsonSerializer.Serialize(changed);
                await SendBodyAsync(c => c.SetBodyConfigAsync(bodyData));
            }

            current.Path = dlg.ExecutablePath;
            if (module is Module.Body or Module.Face) current.AutoActivate = dlg.AutoActivate;   // 시냅스·비샤모스 창에는 체크박스가 없다
            if (!isVishamos) current.AutoRun = dlg.AutoRun;   // 저장만 한다. 실제 자동 실행은 Proc-1. 비샤모스는 자동 실행이 없다
            bool urlChanged = module == Module.Synapse && dlg.ServerUrl != _settings.ServerUrl;
            if (urlChanged) _settings.ServerUrl = dlg.ServerUrl;
            _settings.Save();
            if (isVishamos) Refresh();   // 실행 경로가 바뀌면 ⏻ 활성 여부가 달라진다
            // 등록 거부 상태에서 확인을 누르면 주소가 같아도 60초를 기다리지 않고 바로 다시 접속한다(명세 03 §1.7)
            bool retryNow = module == Module.Synapse && _link is LinkState.Forbidden or LinkState.Conflict;
            // 등록된 상태에서 주소를 바꿨으면 지금 다시 접속할지 묻는다. 등록 전이면 묻지 않고 바로 다시 접속(명세 01 §2.9a). 창에 주소는 쓰지 않는다
            if (urlChanged && _link == LinkState.Registered && _client != null && AppSettings.TryParseServerUrl(_settings.ServerUrl, out var nextUri))
            {
                _client.SetNextUri(nextUri);   // 아니오면 끊긴 뒤 다시 접속할 때부터 새 주소를 쓴다(앱을 다시 켜면 저장한 주소로 접속)
                var answer = MessageBox.Show(_mainForm,
                    "서버 주소가 바뀌었습니다. 지금 다시 접속할까요?\n(아니오: 지금 연결을 유지하고 다음 접속부터 새 주소를 씁니다)",
                    "서버 주소 변경", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }
            if (urlChanged || retryNow) await RestartClientAsync(urlChanged ? "서버 주소 바뀜, 다시 접속" : null);
        }
        catch (Exception ex)
        {
            // 설정 파일 쓰기 실패 등. 경로·주소가 섞일 수 있어 예외 종류만 보여 준다.
            MessageBox.Show(_mainForm, $"설정을 저장하지 못했습니다. ({ex.GetType().Name})", "설정",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _balloonTimer.Stop();
        _bodyControl.Dispose();   // 대기 중인 타이머를 멈춘다
        await _detect.StopAsync();   // 대기 상태를 보낼 수 있게 서버 연결보다 먼저 멈춘다
        if (_client != null) await _client.StopAsync();
        await _obs.StopAsync();
        _server.Detach();   // 서버는 끄지 않는다(명세 03 §4.3)
        _vishamosProcess.Detach();   // Vishamos도 끄지 않는다(명세 05 §1.9)
        _tray.Visible = false;
        _tray.Dispose();
        _icons.Dispose();
        _mainForm.Dispose();
        ExitThread();
    }
}
