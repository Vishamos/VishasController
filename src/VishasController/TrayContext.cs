using System.Diagnostics;
using System.Media;
using System.Text.Json;
using VishasController.Detect;
using VishasController.Mcp;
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
    readonly AppSettings _settings;
    readonly SynchronizationContext _ui;
    readonly NotifyIcon _tray;
    readonly TrayIcons _icons = new();
    readonly MainForm _mainForm;
    readonly ToolStripMenuItem _balloonItem;
    readonly ToolStripMenuItem _statusAlertItem;
    readonly ToolStripMenuItem _soundItem;
    readonly ServerProcess _vishamosProcess;   // 컨트롤러가 띄운 Vishamos(명세 05 §1.10). 끄는 기능은 없다

    SynapseClient? _client;
    readonly ObsConnection _obs = new();   // OBS 직접 연결(명세 08 §2)
    readonly DetectRunner _detect;         // 화면 감지 실행(명세 08 §5·§6)
    readonly ObsMicControl _obsMic;        // OBS 마이크 입력·음소거 상태(명세 14 §3). 위젯도 이 상태를 구독한다(Mod-53)
    readonly TimelineControl _timeline;    // 방송·녹화 상태와 타임라인 CSV(명세 17)
    readonly WidgetForm _widget;           // 송출컴 위젯(명세 14 §4). 마이크·방송 정보 상태를 구독해 보여 주기만 한다
    readonly ToolStripMenuItem _widgetItem;
    enum BalloonAuth { None, Chzzk, Youtube }
    BalloonAuth _balloonAuth;  // 마지막으로 띄운 풍선이 어느 연동 알림인지 (클릭하면 그 인증 URL을 연다)
    bool _exiting;
    readonly SynapseControl _synapse;     // 서버 연결 단계·기기 연결 표·서버 실행과 명령(명세 01·03)
    readonly ChzzkControl _chzzk;         // 치지직 상태·인증 URL·채팅 알림(명세 03 §5·§6)
    readonly BodyControl _bodyControl;    // 바디 ▶️/⏹️·다시 재기 상태(명세 05 §6)
    readonly VishamosControl _vishamos;   // Vishamos 선택 값·목록·보내기(명세 10·11·12)
    readonly BroadcastControl _broadcast; // 치지직 방송 정보(상태·시청자 수·제목·카테고리, 적용). 위젯도 이 상태를 구독한다(Mod-53, 명세 14 §2)
    readonly YoutubeControl _youtube;     // 유튜브 로그인 상태·인증 URL(명세 14 §6)
    readonly IModuleControl[] _modules;   // 위 모듈. 이벤트 달기·떼기, 상태 비우기, 화면 맞추기를 같은 때 부른다
    readonly McpHost _mcp;                // AI가 키 세팅에 쓰는 MCP 서버(명세 15)
    readonly System.Windows.Forms.Timer _aliveTimer = new() { Interval = 60_000 };   // 켜져 있던 시각을 1분마다 남긴다(명세 10 §2.2b)
    long _lastVishamosSend;               // 마지막으로 11에 보낸 시각(Environment.TickCount64). 직후의 404를 로그에 남기지 않으려는 것(명세 07 §2.4)

    public TrayContext()
    {
        _settings = AppSettings.Load();

        // MainForm(Control)을 먼저 만들면 UI 스레드의 SynchronizationContext가 설치된다
        _mainForm = new MainForm(_settings.Window, () => SaveQuickSettings("창 위치·크기"));
        _mainForm.ModuleSettingsRequested += OpenModuleSettings;
        _mainForm.SetDeck(_settings.Deck);
        _mainForm.FavoritesChanged += () => SaveQuickSettings("즐겨찾기");
        _mainForm.ObsSceneFavoriteClicked += OnObsSceneFavoriteClicked;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        // 로그 파일을 쓰지 못하면 로그 탭에 한 번만 알린다(명세 03 §4.1g)
        FileLog.OnFailure(type => _ui.Post(_ => { if (!_exiting) _mainForm.AddLog(Module.App, $"로그 파일을 쓰지 못함 ({type})", LogLevel.Warn); }, null));
        if (FileLog.UsesSettingsDir) _mainForm.AddLog(Module.App, "앱 폴더에 로그를 쓸 수 없어 설정 폴더에 적음", LogLevel.Warn);
        _timeline = new TimelineControl(_obs, (text, level) => _mainForm.AddLog(Module.Obs, text, level));
        _timeline.Changed += () => _mainForm.SetTimeline(_timeline.Broadcasting, _timeline.LastMarkerText);
        _mainForm.TimelineMarkerRequested += _timeline.Mark;
        _mainForm.TimelineFolderRequested += _timeline.OpenFolder;
        _synapse = new SynapseControl(_mainForm, _settings, _ui, ShowBalloon, Refresh,
            () => _detect!.ResendCurrent(),   // 다시 연결되면 현재 확정 값을 한 번 보낸다(명세 08 §6.3). _detect는 아래에서 만든다
            () => _lastVishamosSend);
        _chzzk = new ChzzkControl(_mainForm, () => _synapse.Registered, ShowBalloon, Refresh);
        _bodyControl = new BodyControl(SendBodySetAsync, (text, level) => _mainForm.AddLog(Module.Body, text, level), _mainForm, BodyLinked);
        _bodyControl.Changed += OnBodyChanged;
        _bodyControl.ConfigRequested += () => _ = SendBodyAsync(c => c.RequestBodyConfigAsync());   // 31이 연결되면 값을 받는다(명세 05 §6.1)
        _mainForm.ModuleToggleRequested += m => { if (m == Module.Body) _ = _bodyControl.ToggleAsync(); };   // 페이스 ▶️는 Mod-1
        _vishamos = new VishamosControl(_mainForm, _synapse, () => _lastVishamosSend = Environment.TickCount64, () => _detect!.ResendCurrent(),   // _detect는 아래에서 만든다. 생성자 안에서는 부르지 않는다
            _settings.ColorPresets, _settings.Presets, () => SaveQuickSettings("색 프리셋"),
            new SpacePresetBook(_settings.SpacePresets, _settings.SpaceOrigins, _settings.SpaceLast, _settings.FaceRange, _settings.ObjectRange, _settings.Presets, () => SaveQuickSettings("공간 프리셋")));
        _vishamos.Changed += UpdatePresetViews;
        _vishamos.Performed += _timeline.Add;
        _broadcast = new BroadcastControl(_settings.Broadcast, () => _synapse.Registered, () => SaveQuickSettings("방송 정보"),
            (text, level) => _mainForm.AddLog(Module.Obs, text, level));
        _broadcast.Changed += () => _mainForm.SetBroadcast(_broadcast);
        _mainForm.SetBroadcast(_broadcast);   // 저장된 카테고리를 처음부터 보인다
        _mainForm.BroadcastSearchRequested += q => _ = _broadcast.SearchAsync(q);
        _mainForm.BroadcastApplyRequested += (title, kind, game) => _ = _broadcast.ApplyAsync(title, kind, game);
        _mainForm.BroadcastCategoryAssigned += _broadcast.Assign;
        _youtube = new YoutubeControl(_mainForm, (title, text) => ShowBalloon(title, text, ToolTipIcon.Error, true, BalloonAuth.Youtube), Refresh);
        _mainForm.YoutubeAuthRequested += _youtube.OpenAuthUrl;
        _modules = [_synapse, _chzzk, _bodyControl, _vishamos, _broadcast, _youtube];
        _vishamosProcess = new ServerProcess(_ui);
        _vishamosProcess.Exited += _ => Refresh();   // 프로세스가 끝나면 ⏻를 다시 켠다
        _mainForm.VishamosRunRequested += OnVishamosRun;
        _mainForm.ModuleRunRequested += m => { if (m == Module.Synapse) _synapse.OnRunClicked(); };   // 바디·페이스 ⏻는 Proc-1
        _mainForm.ChzzkAuthRequested += _chzzk.OpenAuthUrl;
        _mainForm.ObsSettingsRequested += OpenObsSettings;
        _obsMic = new ObsMicControl(_obs, _settings.Obs, SaveObsScenes, (text, level) => _mainForm.AddLog(Module.Obs, text, level));
        _obsMic.Changed += () => _mainForm.SetObsMic(_obsMic.State, _obsMic.TargetUuid, _obsMic.TargetName);
        _mainForm.SetObsMic(_obsMic.State, _obsMic.TargetUuid, _obsMic.TargetName);   // 저장된 대상 이름을 처음부터 보인다
        _mainForm.ObsMicListRequested += OnObsMicListRequested;
        _mainForm.ObsMicChosen += (uuid, name) => _obsMic.Select(uuid, name);
        _mainForm.ObsMicToggleRequested += () => _ = _obsMic.ToggleAsync();
        _widget = new WidgetForm(_settings.Widget, () => SaveQuickSettings("위젯"), (text, level) => _mainForm.AddLog(Module.Obs, text, level));
        _obsMic.Changed += UpdateWidget;
        _broadcast.Changed += UpdateWidget;
        UpdateWidget();
        _obs.LinkChanged += link =>
        {
            _ui.Post(_ => _mainForm.SetObs(link), null);
            _ui.Post(_ => _obsMic.OnLink(link), null);
            _ui.Post(_ => _timeline.OnLink(link), null);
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
            else if (type is "InputMuteStateChanged" or "InputNameChanged" or "InputRemoved")
                _ui.Post(_ => _obsMic.OnEvent(type, data), null);   // 마이크 상태는 이벤트로만 바뀐다(명세 14 §3.4)
            else if (type is "StreamStateChanged" or "RecordStateChanged")
            {
                var at = Stopwatch.GetTimestamp();   // 경과는 받은 때를 기준으로 센다(명세 17 §3.4)
                _ui.Post(_ => _timeline.OnEvent(type, data, at), null);
            }
        };
        _mainForm.PresetAddRequested += () => EditPreset(null);
        _mainForm.PresetEditRequested += EditPreset;
        _mainForm.PresetApplyRequested += ApplyPreset;
        _mainForm.DeckSceneChosen += uuid =>
        {
            _vishamos.SelectScene(uuid, _obsScenes.FirstOrDefault(s => s.Uuid == uuid)?.Name ?? "");
            _ = SendObsSelectionAsync("장면 전환 실패");
        };
        // 켤 때 사용자 선택 값을 시작 프리셋 값으로 채운다(명세 10 §2.2). 꺼진 지 10분 이내면 마지막으로 적용한 프리셋이 먼저다(§2.2a)
        var lastPreset = LastAlive.IsRecent() ? _settings.Presets.FirstOrDefault(p => p.Last) : null;
        LastAlive.Write();   // 위에서 읽은 뒤에 쓴다
        _aliveTimer.Tick += (_, _) => LastAlive.Write();
        _aliveTimer.Start();
        var startPreset = lastPreset ?? _settings.Presets.FirstOrDefault(p => p.Start);
        SetLastApplied(startPreset);
        if (startPreset != null)
        {
            FileLog.Record(Module.Synapse, $"켤 때 프리셋 선택: {startPreset.Name} ({(lastPreset != null ? "마지막 적용" : "시작 시")})");
            _vishamos.SelectPreset(startPreset);
            ApplyPresetWatch(startPreset);   // 감지는 첫 장면 목록을 받을 때 이 연결로 시작한다
        }
        UpdatePresetViews();
        _mainForm.VishamosCharacterChosen += (id, motion) => _ = _vishamos.ChooseCharacterAsync(id, motion);
        _mainForm.VishamosSpaceChosen += id => _ = _vishamos.ChooseSpaceAsync(id);
        _mainForm.VishamosInteractionChosen += (uid, action) => _ = _vishamos.InteractAsync(uid, action);
        _mainForm.VishamosSpacePresetChosen += (space, preset, fromPopup) => _ = _vishamos.ChooseSpaceAsync(space, preset, fromPopup);
        _mainForm.VishamosSpaceImagesRequested += () => _ = _vishamos.RequestSpaceImagesAsync();
        _mainForm.VishamosSpaceObjectsRequested += () => _ = _vishamos.RequestSpaceObjectsAsync();
        _mainForm.VishamosWeaponChosen += (weapon, subWeapon, mainChosen) => _ = _vishamos.ChooseWeaponAsync(weapon, subWeapon, mainChosen);
        _mainForm.VishamosOutfitChosen += id => _ = _vishamos.ChooseOutfitAsync(id);
        _mainForm.VishamosColorPresetChosen += id => _ = _vishamos.ChooseColorPresetAsync(id);
        _mainForm.VishamosColorPresetEditRequested += (id, character, outfit) => _vishamos.EditColorPreset(id, character, outfit);
        _mainForm.SetPoseRange(_settings.PoseRange);
        _mainForm.PoseRangeChanged += () => SaveQuickSettings("위치");
        _mainForm.ObsDetectSettingsRequested += OpenDetectSettings;
        _mainForm.ObsMakeWatchRequested += OnObsMakeWatch;
        _mainForm.ObsSceneKindChosen += OnObsSceneKindChosen;
        _mainForm.ObsSceneWatchChosen += OnObsSceneWatchChosen;
        _obs.LogEmitted += text => _ui.Post(_ => _mainForm.AddLog(Module.Obs, text), null);
        _detect = new DetectRunner(_obs, SendDetectAsync, text => _ui.Post(_ => _mainForm.AddLog(Module.Obs, text), null));
        _detect.StatusChanged += text => _ui.Post(_ => _mainForm.SetObsDetectStatus(text), null);   // 백그라운드에서 불릴 수 있어 UI로 넘긴다
        _detect.Confirmed += text =>
        {
            var at = Stopwatch.GetTimestamp();
            _ui.Post(_ => _timeline.Add("감지", text, at), null);
        };
        _mainForm.VishamosConfigGetRequested += () => _ = _vishamos.SendAsync(c => c.RequestVishamosConfigAsync());
        _mainForm.VishamosConfigSetRequested += data => _ = _vishamos.SendAsync(c => c.SetVishamosConfigAsync(data));
        _mainForm.PresetKeyEditRequested += OpenKeyEdit;

        // 빠른 설정(명세 02 §1.2). 창 열기는 왼쪽 클릭과 같아 메뉴에 두지 않는다.
        _balloonItem = new ToolStripMenuItem("알림", null, (_, _) => ToggleBalloon())
        { Checked = _settings.ShowBalloon };
        _statusAlertItem = new ToolStripMenuItem("중요 경고", null, (_, _) => ToggleStatusAlerts())
        { Checked = _settings.ShowStatusAlerts };
        _soundItem = new ToolStripMenuItem("알림 소리", null, (_, _) => ToggleSound())
        { Checked = _settings.PlaySound };

        _widgetItem = new ToolStripMenuItem("위젯", null, (_, _) => ToggleWidget())
        { Checked = _settings.Widget.Visible };

        var menu = new TrayMenu();
        menu.Items.Add(_balloonItem);
        menu.Items.Add(_statusAlertItem);
        menu.Items.Add(_soundItem);
        menu.Items.Add(_widgetItem);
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
            if (_balloonAuth == BalloonAuth.Chzzk && _chzzk.HasAuthUrl) _chzzk.OpenAuthUrl();
            else if (_balloonAuth == BalloonAuth.Youtube && _youtube.HasAuthUrl) _youtube.OpenAuthUrl();
            else _mainForm.ShowAndActivate();   // 마지막에 보던 탭으로 연다(명세 02 §1.3)
        };

        if (_settings.Widget.Visible) _widget.ShowWidget();   // 저장된 켬 상태를 잇는다(명세 14 §4.6)

        StartClient();
        _obs.Start(_settings.Obs.Url, () => EnvFile.Get(EnvFile.ObsPasswordKey));
        Action<string, LogLevel> mcpLog = (text, level) => _ui.Post(_ => { if (!_exiting) _mainForm.AddLog(Module.Mcp, text, level); }, null);   // 웹 서버 스레드에서 불린다
        _mcp = new McpHost(
            new PresetTools(_ui, _settings.Presets, _vishamos, () => _lastAppliedPreset, () => _presetEditing > 0,
                SavePresetKeys, AddPreset, _settings.Deck, () => _mainForm.SpaceDialogOpen, SaveFavorite, text => _mainForm.AddLog(Module.Mcp, text)),
            new SpaceTools(_ui, _vishamos, _obs, () => _mainForm.SpaceDialogOpen, SaveSpacePresets, text => _mainForm.AddLog(Module.Mcp, text)),
            new ScreenshotTools(_ui, _obs, _settings.Presets, () => _settings.Obs.ScreenshotFolder, mcpLog),
            mcpLog);
        _mcp.Start(EnvFile.Get(EnvFile.McpTokenKey));
        Refresh();
    }

    /// <summary>마이크·방송 정보 상태가 바뀌면 위젯에 넘긴다. 같은 값이면 위젯이 다시 그리지 않는다(명세 14 §4.8)</summary>
    void UpdateWidget() => _widget.SetState(_obsMic.State, _broadcast.Status, _broadcast.Registered);

    void ToggleWidget()
    {
        _settings.Widget.Visible = !_settings.Widget.Visible;
        _widgetItem.Checked = _settings.Widget.Visible;
        if (_settings.Widget.Visible) _widget.ShowWidget();
        else _widget.Hide();
        SaveQuickSettings("위젯");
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
        if (programUuid != null && programUuid != _obsProgramUuid)
            FileLog.Record(Module.Obs, $"방송 장면: {scenes.FirstOrDefault(s => s.Uuid == programUuid)?.Name}");
        if (programUuid != null) _timeline.Scene(programUuid, scenes.FirstOrDefault(s => s.Uuid == programUuid)?.Name ?? programUuid);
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
        if (c == null || !_synapse.Registered) return false;
        _lastVishamosSend = Environment.TickCount64;   // 11이 없어 오는 404는 로그에 남기지 않는다(명세 08 §6.4)
        return await c.SendDetectKeyAsync(rawcode, down);
    }

    PresetSetting? _lastAppliedPreset;   // 마지막으로 적용한 프리셋(명세 10 §3.3). SetLastApplied로 바꾼다

    /// <summary>마지막으로 적용한 프리셋을 바꾸고, 저장된 표시(Last)가 달라지면 settings.json에 저장한다(명세 10 §2.2b)</summary>
    void SetLastApplied(PresetSetting? preset)
    {
        _lastAppliedPreset = preset;
        var changed = false;
        foreach (var p in _settings.Presets)
            if (p.Last != (p == preset)) { p.Last = p == preset; changed = true; }
        if (changed) SaveQuickSettings("프리셋");
    }

    /// <summary>프리셋 목록의 적용 표시와 키 편집 버튼을 맞춘다(명세 10 §3.1a·§3.3)</summary>
    void UpdatePresetViews() => _mainForm.SetPresets(_settings.Presets, _lastAppliedPreset, CanEditKeys);

    /// <summary>키 편집 버튼을 켤 프리셋: 캐릭터가 있을 때(트래킹도 편집한다, 명세 10 §3.1a)</summary>
    bool CanEditKeys(PresetSetting p) => p.Character != "";

    /// <summary>▶: 사용자 선택 값을 프리셋 값으로 바꾸고 연결된 모듈에 보낸다(명세 10 §2.4·§2.5).</summary>
    void ApplyPreset(PresetSetting preset, string from)
    {
        FileLog.Record(Module.Synapse, $"프리셋 적용: {preset.Name} ({from})");   // 보낸 항목은 보내는 곳에서 이어 적는다
        _timeline.Add("프리셋", preset.Name);   // 함께 바뀌는 의상·공간은 따로 적지 않는다(명세 17 §2.2a)
        _vishamos.SelectPreset(preset);
        SetLastApplied(preset);
        UpdatePresetViews();
        if (ApplyPresetWatch(preset))   // 감시 장면 연결이 바뀌면 OBS 탭 표시와 감지를 새로 맞춘다(명세 10 §2.4b, 08 §7.7)
        {
            _mainForm.SetObsScenes(_obsScenes, _obsProgramUuid, _settings.Obs.Scenes);
            _detect.Update(_obsProgramUuid, _settings.Obs.Scenes);
        }
        _ = SendObsSelectionAsync();
        _ = _vishamos.SendSelectionAsync(preset.KeepWeapon);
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
    async Task SendObsSelectionAsync(string failText = "프리셋 장면 전환 실패")
    {
        var uuid = _vishamos.Selection?.SceneUuid;
        if (string.IsNullOrEmpty(uuid)) return;
        var name = _obsScenes.FirstOrDefault(s => s.Uuid == uuid)?.Name ?? _vishamos.Selection?.SceneName;
        if (!_obs.IsConnected)
        {
            FileLog.Record(Module.Obs, $"OBS 연결이 없어 장면을 보내지 않음: {name}");
            return;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _obs.RequestAsync("SetCurrentProgramScene", new System.Text.Json.Nodes.JsonObject { ["sceneUuid"] = uuid }, cts.Token);
            FileLog.Record(Module.Obs, $"장면 전환 보냄: {name}");
        }
        catch (ObsRequestException e) { _mainForm.AddLog(Module.Obs, $"{failText} (요청 {e.RequestType}, 코드 {e.Code})", LogLevel.Warn); }
        catch (Exception e) { _mainForm.AddLog(Module.Obs, $"{failText} ({e.GetType().Name})", LogLevel.Warn); }
    }

    int _presetEditing;   // 열려 있는 프리셋·키 편집 창 수. 모달 창이 떠 있어도 UI 스레드의 메시지는 처리되므로, 그동안 MCP 저장을 막는 데 쓴다(명세 15 §4.9)

    /// <summary>프리셋 편집 창을 연다. null이면 새로 추가한다(명세 10 §3.4).</summary>
    void EditPreset(PresetSetting? preset)
    {
        _presetEditing++;
        try { ShowPresetEdit(preset); }
        finally { _presetEditing--; }
    }

    /// <summary>MCP로 만든 프리셋을 목록 끝에 더해 저장한다. 파일 저장에 실패하면 목록에서 빼고 false(명세 15 §4.4·§4.9)</summary>
    bool AddPreset(PresetSetting preset)
    {
        _settings.Presets.Add(preset);
        try { _settings.Save(); }
        catch (Exception ex)
        {
            _settings.Presets.Remove(preset);
            _mainForm.AddLog(Module.Mcp, $"프리셋을 저장하지 못함 ({ex.GetType().Name})", LogLevel.Warn);   // 경로가 섞일 수 있어 예외 종류만
            return false;
        }
        UpdatePresetViews();
        return true;
    }

    /// <summary>MCP로 바꾼 즐겨찾기를 저장하고 덱과 탭의 ☆를 맞춘다. 실패는 창을 띄우지 않고 로그에 남긴다(명세 15 §5.4)</summary>
    bool SaveFavorite()
    {
        try { _settings.Save(); }
        catch (Exception ex)
        {
            _mainForm.AddLog(Module.Mcp, $"즐겨찾기를 저장하지 못함 ({ex.GetType().Name})", LogLevel.Warn);   // 경로가 섞일 수 있어 예외 종류만
            return false;
        }
        UpdatePresetViews();
        _mainForm.RefreshFavorites();
        return true;
    }

    /// <summary>MCP의 공간 프리셋 저장. 실패는 창을 띄우지 않고 로그에 남긴다(명세 15 §2.11)</summary>
    bool SaveSpacePresets()
    {
        try { _settings.Save(); return true; }
        catch (Exception ex)
        {
            _mainForm.AddLog(Module.Mcp, $"공간 프리셋을 저장하지 못함 ({ex.GetType().Name})", LogLevel.Warn);   // 경로가 섞일 수 있어 예외 종류만
            return false;
        }
    }

    void ShowPresetEdit(PresetSetting? preset)
    {
        PresetSetting? copy = null;
        using (var form = new PresetEditForm(preset, _obsScenes.Where(s =>
            !(_settings.Obs.Scenes.TryGetValue(s.Uuid, out var set) && set.Kind == ObsSceneKind.Watcher)).ToList(), _vishamos.Characters,
            _settings.Obs.Scenes, _obsScenes.Where(s => _settings.Obs.Scenes.TryGetValue(s.Uuid, out var set) && set.Kind == ObsSceneKind.Watcher).ToList(), _vishamos.Spaces, _vishamos.ColorPresets, _vishamos.Book))   // 감시용 장면은 뺀다(명세 10 §3.4)
        {
            var result = form.ShowDialog(_mainForm);
            if (result == DialogResult.Abort && preset != null)
            {
                _settings.Presets.Remove(preset);
                if (_lastAppliedPreset == preset) _lastAppliedPreset = null;
                FileLog.Record(Module.Synapse, $"프리셋 삭제: {preset.Name}");
            }
            else if (result is DialogResult.OK or DialogResult.Retry)
            {
                var target = preset ?? new PresetSetting();
                form.WriteTo(target);
                if (preset == null) _settings.Presets.Add(target);
                FileLog.Record(Module.Synapse, $"프리셋 {(preset == null ? "추가" : "편집")}: {target.Name}");
                if (target == _lastAppliedPreset) _vishamos.SelectPreset(target);   // 적용한 프리셋을 고치면 선택 값도 새 값으로. 바로 보내지는 않는다(명세 10 §2.4a)
                if (target.Start)   // "시작 시"는 하나만(명세 10 §2.2)
                    foreach (var other in _settings.Presets.Where(o => o != target)) other.Start = false;
                if (result == DialogResult.Retry)   // 복사: 고치던 내용을 원본에 저장한 뒤 키까지 복사해 끝에 더한다(명세 10 §3.4d)
                {
                    copy = target.CopyAs($"{target.Name} 복사");
                    _settings.Presets.Add(copy);
                    FileLog.Record(Module.Synapse, $"프리셋 추가(복사): {copy.Name}");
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

    /// <summary>장면 목록의 ☆(명세 16 §3.2a). 설정이 없는 장면은 만든다</summary>
    void OnObsSceneFavoriteClicked(string uuid)
    {
        var scenes = _settings.Obs.Scenes;
        if (!scenes.TryGetValue(uuid, out var set))
            scenes[uuid] = set = new ObsSceneSetting { Name = _obsScenes.FirstOrDefault(s => s.Uuid == uuid)?.Name ?? "" };
        set.Favorite = !set.Favorite;
        SaveObsScenes();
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

    /// <summary>방송 탭 마이크 입력 드롭다운을 열 때 목록을 새로 받는다(명세 14 §3.1). 연결이 없으면 있던 목록을 그대로 둔다.</summary>
    async void OnObsMicListRequested()
    {
        if (!_obs.IsConnected) return;
        try { _mainForm.SetObsMicInputs(await _obsMic.ListInputsAsync()); }
        catch (Exception ex)
        {
            _mainForm.AddLog(Module.Obs, $"마이크 입력 목록을 받지 못함 ({(ex is ObsRequestException ? ex.Message : ex.GetType().Name)})", LogLevel.Warn);
        }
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
        using var dialog = new ObsSettingsForm(_settings.Obs.Url, _settings.Obs.ScreenshotFolder);
        if (dialog.ShowDialog(_mainForm) != DialogResult.OK) return;
        try
        {
            _settings.Obs.Url = dialog.Url;
            _settings.Obs.ScreenshotFolder = dialog.ScreenshotFolder;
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
            _synapse.OnInvalidUrl();
            return;
        }
        _client = new SynapseClient(uri, _ui);
        _client.LinkStateChanged += OnLinkStateChanged;
        _client.ClientListReceived += OnClientList;
        _client.ClientStatusReceived += OnClientStatus;
        foreach (var m in _modules) m.Attach(_client);
        _client.Start();
    }

    /// <summary>바디 상태가 바뀌었을 때: 줄의 ▶️/⏹️와 열려 있는 ⚙️ 창의 다시 재기 버튼을 맞춘다</summary>
    void OnBodyChanged()
    {
        _mainForm.SetBodyToggle(_bodyControl.ToggleOn, _bodyControl.ToggleEnabled);
        _bodyControl.SettingsDialog?.SetCalibration(_bodyControl.CalibrateEnabled, _bodyControl.CalibrateText);
    }

    bool BodyLinked() => _synapse.LinkedClient(SynapseClient.BodySignature) != null;

    /// <summary>바디에 config.get·config.set을 보낸다. 31 연결이 없으면 보내지 않는다(명세 05 §6.1)</summary>
    async Task SendBodyAsync(Func<SynapseClient, Task<bool>> send)
    {
        var client = _synapse.LinkedClient(SynapseClient.BodySignature);
        if (client == null) return;
        _lastVishamosSend = Environment.TickCount64;   // 11·31 공통: 보낸 직후의 404를 로그에 남기지 않는다
        if (!await send(client)) _mainForm.AddLog(Module.Body, "바디 설정 요청을 보내지 못함", LogLevel.Warn);
    }

    /// <summary>BodyControl이 쓰는 config.set 보내기. 실패는 BodyControl이 로그에 남기므로 여기서는 결과만 돌려준다</summary>
    Task<bool> SendBodySetAsync(string dataJson)
    {
        var client = _synapse.LinkedClient(SynapseClient.BodySignature);
        if (client == null) return Task.FromResult(false);
        _lastVishamosSend = Environment.TickCount64;
        return client.SetBodyConfigAsync(dataJson);
    }

    /// <summary>
    /// 일부러 끊고 다시 접속한다(명세 01 §2.9·§2.9a). 끊김·재연결 풍선을 띄우지 않고, 끊는 동안 🟢가 남지 않게 먼저 "접속 중"으로 둔다(§2.9b).
    /// log가 있으면 로그 탭에 한 줄 남긴다.
    /// </summary>
    async Task RestartClientAsync(string? log)
    {
        var old = _client;
        _client = null;
        _synapse.ResetLink();
        foreach (var m in _modules) m.Clear();
        if (log != null) _mainForm.AddLog(Module.Synapse, log);
        Refresh();
        if (old != null)
        {
            // 멈추기 전에 올려 둔 이벤트가 나중에 UI 스레드에서 돌아도 받지 않게 모두 뗀다
            old.LinkStateChanged -= OnLinkStateChanged;
            old.ClientListReceived -= OnClientList;
            old.ClientStatusReceived -= OnClientStatus;
            foreach (var m in _modules) m.Detach(old);
            await old.StopAsync();
        }
        StartClient();
        Refresh();
    }

    void OnLinkStateChanged(LinkState state, string detail)
    {
        // 서버와 끊기면 치지직 상태·인증 URL(명세 03 §6.1)과 기기 연결 표(명세 01 §3.4)를 비운다. 다시 등록하면 client.list로 받는다
        if (state != LinkState.Registered)
            foreach (var m in _modules) m.Clear();
        _synapse.OnLinkStateChanged(state, detail);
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

    // ── 기기 연결 상태 (명세 01 §3.6∼§3.8, 명세 03 §2.6∼§2.8). 표는 SynapseControl이 가진다 ──

    /// <summary>client.list: 표를 통째로 바꾼다.</summary>
    void OnClientList(IReadOnlyList<DeviceConn> conns)
    {
        var had = _synapse.DeviceState(SynapseClient.VishamosSignature) != null;
        _synapse.SetDeviceList(conns);
        ResendDetectIfVishamosAppeared(had);
        Refresh();
    }

    /// <summary>11 연결이 없다가 생겼을 때만 감지 확정 값을 한 번 다시 보낸다(명세 08 §6.3a). 처리는 VishamosControl.OnDevicesChanged</summary>
    void ResendDetectIfVishamosAppeared(bool had) => _vishamos.OnDevicesChanged(_synapse.DeviceState(SynapseClient.VishamosSignature) != null, had);

    /// <summary>client.status: connected·delay면 넣거나 바꾸고, disconnected면 뺀다. reason은 쓰지 않는다.</summary>
    void OnClientStatus(DeviceConn conn)
    {
        var had = _synapse.DeviceState(SynapseClient.VishamosSignature) != null;
        _synapse.SetDeviceStatus(conn);
        ResendDetectIfVishamosAppeared(had);
        Refresh();
    }

    /// <summary>프리셋의 키 편집 창을 연다(명세 11 §2.1·§2.2). 연결과 관계없이 열린다. 저장하면 프리셋에 넣고 settings.json에 저장한다</summary>
    void OpenKeyEdit(PresetSetting preset)
    {
        using var form = new KeyEditForm(preset, _vishamos.Characters?.FirstOrDefault(c => c.Id == preset.Character), _vishamos.EffectiveMotion(preset), (keys, states) =>
        {
            if (!SavePresetKeys(preset, keys, states)) return false;
            FileLog.Record(Module.Synapse, $"프리셋 키 편집: {preset.Name}");   // MCP가 고친 것은 로그 탭 줄로 남는다
            return true;
        }, DetectKeyNames(preset));
        _presetEditing++;
        try { form.ShowDialog(_mainForm); }
        finally { _presetEditing--; }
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

    /// <summary>키 편집 창과 MCP의 저장. 파일 저장에 실패하면 프리셋을 되돌리고 false(명세 11 §2.12). 마지막으로 적용한 프리셋이면 선택 값도 바꾸고 키를 바로 보낸다(명세 10 §2.4c)</summary>
    bool SavePresetKeys(PresetSetting preset, List<PresetKey> keys, List<PresetState>? states)
    {
        var (old, oldStates) = (preset.Keys, preset.States);
        preset.Keys = keys;
        preset.States = states;
        try { _settings.Save(); }
        catch (Exception ex)
        {
            preset.Keys = old;
            preset.States = oldStates;
            _mainForm.AddLog(Module.Vishamos, $"프리셋 키를 저장하지 못함 ({ex.GetType().Name})", LogLevel.Warn);   // 경로가 섞일 수 있어 예외 종류만
            return false;
        }
        var selection = _vishamos.Selection;
        if (preset != _lastAppliedPreset || selection == null) return true;
        selection.Keys = keys.Select(k => k.Clone()).ToList();
        selection.States = states?.Select(s => s.Clone()).ToList();
        // 선택 값의 캐릭터나 쓰는 움직임이 프리셋과 다르면(캐릭터 탭에서 전환) 보내지 않는다
        var motion = _vishamos.EffectiveMotion(preset);
        if (selection.Character == preset.Character && preset.Character != "" && _vishamos.EffectiveMotion(selection) == motion)
            _ = _vishamos.SendAsync(c => c.SetVishamosConfigAsync(_vishamos.BuildKeysData(selection, motion)));
        return true;
    }

    // ── 알림 풍선 ───────────────────────────────────────────

    /// <param name="chzzkAuth">true면 누를 때 치지직 인증 URL을 여는 풍선</param>
    void ShowBalloon(string title, string text, ToolTipIcon icon, bool status, bool chzzkAuth) =>
        ShowBalloon(title, text, icon, status, chzzkAuth ? BalloonAuth.Chzzk : BalloonAuth.None);

    /// <param name="status">true면 상태 알림("중요 경고" 설정), false면 채팅 알림("알림" 설정)</param>
    /// <param name="auth">누를 때 인증 URL을 열 플랫폼. None이면 창을 연다</param>
    void ShowBalloon(string title, string text, ToolTipIcon icon, bool status, BalloonAuth auth)
    {
        if (_exiting) return;
        if (status ? !_settings.ShowStatusAlerts : !_settings.ShowBalloon) return;
        if (text.Length > 200) text = text[..200] + "…";
        _tray.ShowBalloonTip(5000, title, text.Length == 0 ? " " : text, icon);
        _balloonAuth = auth;
        if (_settings.PlaySound) SystemSounds.Asterisk.Play();
    }

    // ── 표시 갱신 ───────────────────────────────────────────

    void Refresh()
    {
        // 모듈마다 탭 점 색 등을 맞추고, 트레이 툴팁 줄(서버·치지직)을 모은다
        var tip = "VishasController";
        foreach (var m in _modules)
            if (m.UpdateView() is { } line) tip += "\n" + line;

        // 트레이 아이콘 색은 시냅스 점 색 그대로다(명세 02 §2.4·§2.7, 명세 03 §2.9)
        _tray.Icon = _icons.Get(_synapse.Health);
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;

        // 바디·페이스 줄 점은 한 번에 칠한다(페이스는 아직 모듈 클래스가 없다)
        _mainForm.SetDevices(_synapse.DeviceHealth(SynapseClient.BodySignature), _synapse.DeviceHealth(SynapseClient.FaceSignature));
        // ⏻ 실행: 경로가 쓸 수 있고, 11이 연결돼 있지 않고, 띄운 프로세스가 살아 있지 않을 때만(명세 05 §1.10)
        _mainForm.SetVishamosRunEnabled(_vishamos.Link is not (VishamosLink.Connected or VishamosLink.Delay)
            && !_vishamosProcess.IsRunning && ServerProcess.IsUsableExecutable(_settings.Vishamos.Path));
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
            bool vishamosLinked = _vishamos.Link is VishamosLink.Connected or VishamosLink.Delay;
            using var dlg = new ModuleSettingsForm(module, current, isSynapse ? _settings.ServerUrl : null,
                isVishamos ? vishamosLinked : isBody ? BodyLinked() : _synapse.Registered);
            DialogResult result;
            if (isSynapse)
            {
                _synapse.SettingsDialog = dlg;
                if (_synapse.Registered) _ = _synapse.RequestServerConfigAsync();   // 창을 열 때 서버 값을 받는다(명세 03 §4.4)
                try { result = dlg.ShowDialog(_mainForm); }
                finally { _synapse.SettingsDialog = null; }
            }
            else if (isVishamos)
            {
                _vishamos.SettingsDialog = dlg;
                _ = _vishamos.SendAsync(c => c.RequestVishamosConfigAsync());   // 창을 열 때 값을 받는다(명세 07 §2.1 ④). 연결이 없으면 보내지 않는다
                try { result = dlg.ShowDialog(_mainForm); }
                finally { _vishamos.SettingsDialog = null; }
            }
            else if (isBody)
            {
                _bodyControl.SettingsDialog = dlg;
                dlg.CalibrateClicked += () => _ = _bodyControl.CalibrateAsync();   // [확인]과 상관없이 바로 보낸다(명세 05 §6.4)
                _bodyControl.ResetResult();   // 지난 결과 글자는 지우고 시작한다
                OnBodyChanged();
                _ = SendBodyAsync(c => c.RequestBodyConfigAsync());   // 창을 열 때 값을 받는다(명세 05 §6.1). 연결이 없으면 보내지 않는다
                try { result = dlg.ShowDialog(_mainForm); }
                finally { _bodyControl.SettingsDialog = null; }
            }
            else result = dlg.ShowDialog(_mainForm);
            if (result != DialogResult.OK) return;

            // 바뀐 경우만 보낸다. 답(config.get)은 SynapseControl·VishamosControl이 받는다
            var changed = dlg.ChangedDeviceValues;
            if (isSynapse && changed.TryGetValue(ModuleSettingsForm.ShutdownKey, out var minutes)
                && _client != null && !await _client.SetShutdownMinutesAsync((int)minutes))
                _mainForm.AddLog(Module.Synapse, "서버 설정을 보내지 못함");
            if (isVishamos && changed.Count > 0)
            {
                var data = JsonSerializer.Serialize(changed);
                await _vishamos.SendAsync(c => c.SetVishamosConfigAsync(data));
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
            bool retryNow = module == Module.Synapse && _synapse.Link is LinkState.Forbidden or LinkState.Conflict;
            // 등록된 상태에서 주소를 바꿨으면 지금 다시 접속할지 묻는다. 등록 전이면 묻지 않고 바로 다시 접속(명세 01 §2.9a). 창에 주소는 쓰지 않는다
            if (urlChanged && _synapse.Registered && _client != null && AppSettings.TryParseServerUrl(_settings.ServerUrl, out var nextUri))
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
        _aliveTimer.Dispose();
        _timeline.Flush();
        LastAlive.Write();   // 꺼진 시각(명세 10 §2.2b)
        _mainForm.FlushWindow();   // 기다리던 창 위치·크기 저장이 있으면 지금 한다
        _chzzk.Dispose();         // 채팅 알림 타이머를 멈춘다
        _bodyControl.Dispose();   // 대기 중인 타이머를 멈춘다
        await _mcp.StopAsync();   // 끄는 동안 프리셋을 고치지 못하게 먼저 닫는다
        await _detect.StopAsync();   // 대기 상태를 보낼 수 있게 서버 연결보다 먼저 멈춘다
        if (_client != null) await _client.StopAsync();
        await _obs.StopAsync();
        _synapse.ReleaseServer();   // 서버는 끄지 않는다(명세 03 §4.3)
        _vishamosProcess.Detach();   // Vishamos도 끄지 않는다(명세 05 §1.9)
        _tray.Visible = false;
        _tray.Dispose();
        _icons.Dispose();
        _widget.Dispose();
        _mainForm.Dispose();
        ExitThread();
    }
}
