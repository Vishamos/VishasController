using System.Text.Json.Nodes;
using System.Drawing.Drawing2D;
using VishasController.Net;
using VishasController.UI.Tabs;

namespace VishasController.UI;

/// <summary>
/// 메인 창: 탭 5개(덱, 시냅스, 방송, 비샤모스, 로그). 닫기 버튼을 눌러도 종료하지 않고 트레이로 숨는다.
/// 창의 위치·크기·최대화와 채팅 | 방송 정보 경계 비율을 settings.json의 Window에 기억한다(명세 03 §1.2a).
/// </summary>
public sealed class MainForm : Form
{
    const int DefaultWidth = 900, DefaultHeight = 560;   // 논리 px(명세 03 §1.2)
    const int MinWidth = 640, MinHeight = 360;

    readonly TabControl _tabs;
    readonly DeckTab _deck = new();
    readonly TabPage _synapsePage;
    readonly TabPage _vishamosPage;
    readonly TabPage _broadcastPage;
    readonly BroadcastTab _broadcastTab;
    readonly Dictionary<TabPage, Color> _dots = new();   // 없는 탭(로그)은 점을 그리지 않는다
    readonly SynapsePage _synapse = new();
    readonly LogTab _log = new();
    readonly VishamosTab _vishamos = new();
    readonly WindowSettings _window;
    readonly Action _saveWindow;
    readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 500 };   // 옮기기·크기 조절이 멈춘 뒤 저장한다
    bool _ready;          // 처음 열린 뒤에만 저장한다. 열리는 중의 배치 변경이 저장 값을 덮어쓰지 않게
    bool _inSizeMove;     // 끌어서 옮기거나 크기를 바꾸는 중(끝날 때 저장)

    /// <summary>모듈 줄의 ⚙️를 눌렀을 때</summary>
    public event Action<Module>? ModuleSettingsRequested;

    /// <summary>모듈 줄의 ⏻를 눌렀을 때</summary>
    public event Action<Module>? ModuleRunRequested;

    /// <summary>모듈 줄의 ▶️/⏹️를 눌렀을 때</summary>
    public event Action<Module>? ModuleToggleRequested;

    /// <summary>OBS 탭의 "⚙ 연결 설정"을 눌렀을 때</summary>
    public event Action? ObsSettingsRequested;

    /// <summary>OBS 탭에서 장면 종류를 골랐을 때(sceneUuid, 종류)</summary>
    public event Action<string, ObsSceneKind>? ObsSceneKindChosen;

    /// <summary>OBS 탭에서 게임 장면의 감시 장면을 골랐을 때(sceneUuid, 감시 장면 sceneUuid 또는 null)</summary>
    public event Action<string, string?>? ObsSceneWatchChosen;

    /// <summary>OBS 탭에서 감시용 장면의 "⚙ 감지 설정"을 눌렀을 때(sceneUuid)</summary>
    public event Action<string>? ObsDetectSettingsRequested;

    /// <summary>OBS 탭에서 게임 장면의 "감시 장면 만들기"를 눌렀을 때(sceneUuid)</summary>
    public event Action<string>? ObsMakeWatchRequested;

    /// <summary>OBS 탭 방송 하위 탭에서 마이크 입력 드롭다운을 열었을 때</summary>
    public event Action? ObsMicListRequested;

    /// <summary>마이크 입력을 골랐을 때(inputUuid, 이름. 고르지 않음은 "")</summary>
    public event Action<string, string>? ObsMicChosen;

    /// <summary>"마이크 음소거"를 눌렀을 때</summary>
    public event Action? ObsMicToggleRequested;

    /// <summary>방송 하위 탭의 "마커"를 눌렀을 때(명세 17 §4.1)</summary>
    public event Action? TimelineMarkerRequested;

    /// <summary>"타임라인 폴더"를 눌렀을 때(명세 17 §4.3)</summary>
    public event Action? TimelineFolderRequested;

    /// <summary>OBS 탭 방송 하위 탭에서 카테고리 "검색"을 눌렀을 때(검색어, 명세 14 §2.4a)</summary>
    public event Action<string>? BroadcastSearchRequested;

    /// <summary>방송 하위 탭에서 "적용"을 눌렀을 때(제목, 종류, 게임이면 고른 카테고리, 명세 14 §2.6)</summary>
    public event Action<string, BroadcastKind, BroadcastCategory?>? BroadcastApplyRequested;

    /// <summary>검색 결과를 대화·그림·종합 게임(Game)의 카테고리로 지정했을 때(명세 14 §2.4b)</summary>
    public event Action<BroadcastKind, BroadcastCategory>? BroadcastCategoryAssigned;

    /// <summary>시냅스 › 프리셋에서 ⚙️를 눌렀을 때</summary>
    public event Action<PresetSetting>? PresetEditRequested;

    /// <summary>시냅스 › 프리셋이나 덱에서 프리셋 ▶를 눌렀을 때(프리셋, 누른 곳)</summary>
    public event Action<PresetSetting, string>? PresetApplyRequested;

    /// <summary>시냅스 › 프리셋에서 "+ 프리셋 추가"를 눌렀을 때</summary>
    public event Action? PresetAddRequested;

    /// <summary>치지직 탭의 "치지직 연동"을 눌렀을 때</summary>
    public event Action? ChzzkAuthRequested;

    /// <summary>방송 하위 탭의 "유튜브 연동"을 눌렀을 때</summary>
    public event Action? YoutubeAuthRequested;

    /// <summary>비샤모스 › 설정이 Vishamos에 config.get을 보내 달라고 할 때</summary>
    public event Action? VishamosConfigGetRequested;

    /// <summary>비샤모스 › 설정이 Vishamos에 config.set을 보내 달라고 할 때(바꿀 키만 담은 JSON)</summary>
    public event Action<string>? VishamosConfigSetRequested;

    /// <summary>비샤모스 › 설정의 ⏻(Vishamos 실행)를 눌렀을 때</summary>
    public event Action? VishamosRunRequested;

    /// <summary>프리셋 탭 줄의 키 편집 버튼을 눌렀을 때(명세 10 §3.1a)</summary>
    public event Action<PresetSetting>? PresetKeyEditRequested;
    public event Action<string, string>? VishamosCharacterChosen;   // 캐릭터 목록에서 줄을 골랐을 때: 캐릭터 id, 움직임(명세 11 §1.2b)
    public event Action<string?, string?, bool>? VishamosWeaponChosen;   // 무기 목록에서 ▶를 눌렀을 때: 주무기, 보조무기(누른 뒤의 값), 주무기 쪽을 눌렀는지(명세 11 §1.4b)
    public event Action<string>? VishamosOutfitChosen;   // 의상 탭 원본 줄 ▶를 눌렀을 때(명세 13 §3.2)
    public event Action<string>? VishamosColorPresetChosen;   // 의상 탭 색 프리셋 줄 ▶를 눌렀을 때: 색 프리셋 id(명세 13 §3.3)
    public event Action<string, string, string>? VishamosColorPresetEditRequested;   // 의상 탭 ⚙️·"+ 색 프리셋 추가": 색 프리셋 id("" = 새로), 캐릭터 id, 의상 id(명세 13 §2.1)
    public event Action<string>? VishamosSpaceChosen;  // 공간 목록에서 ▶를 눌렀을 때(명세 12 §2.3)
    public event Action<string?, string?>? VishamosInteractionChosen;  // 덱의 상호작용 버튼(uid, 상호작용 id. 둘 다 null이면 해제, 명세 16 §4)
    public event Action? PoseRangeChanged;   // 위치 창에서 슬라이더 범위를 고쳤을 때(명세 12 §2.4b)
    public event Action<string, string, bool>? VishamosSpacePresetChosen;   // 공간 설정 팝업이나 덱에서 프리셋을 골랐을 때(공간 id, 공간 프리셋 id. ""은 원본, 팝업이면 true. 명세 12 §5.3a·§5.0c)
    public event Action? VishamosSpaceObjectsRequested;   // 공간 설정 팝업을 열거나 소품 ⟳를 눌러 소품 종류 목록이 필요할 때(명세 12 §4.10)
    public event Action? VishamosSpaceImagesRequested;   // 공간 설정 팝업을 열거나 ⟳를 눌러 배경 그림 목록이 필요할 때(명세 12 §5.3f)

    public event Action? FavoritesChanged;   // 어느 목록의 ☆를 눌러 즐겨찾기가 바뀌었을 때(명세 16 §3.5)
    public event Action<string>? ObsSceneFavoriteClicked;   // 장면 목록의 ☆ 칸을 눌렀을 때(sceneUuid). 받는 쪽이 값을 바꾼다

    public event Action<string>? DeckSceneChosen;   // 덱의 장면 버튼(sceneUuid, 명세 16 §2.3)

    /// <param name="window">저장된 창 위치·크기(명세 03 §1.2a)</param>
    /// <param name="saveWindow">window를 바꾼 뒤 settings.json에 저장하는 동작</param>
    public MainForm(WindowSettings window, Action saveWindow)
    {
        _window = window;
        _saveWindow = saveWindow;
        _broadcastTab = new BroadcastTab(window.ChatRatio);
        Text = "VishasController";
        MinimumSize = ScaledSize(MinWidth, MinHeight, DeviceDpi);
        ShowInTaskbar = true;
        ApplyStartBounds();
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveWindow();
        };
        _broadcastTab.ChatRatioChanged += ratio =>
        {
            if (_window.ChatRatio == ratio) return;
            _window.ChatRatio = ratio;
            _saveWindow();
        };

        // 탭 제목 앞 색 점은 이모지가 흑백으로 나올 수 있어 직접 그린다. Padding.X로 점 자리를 넓힌다.
        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            DrawMode = TabDrawMode.OwnerDrawFixed,
            Padding = new Point(16, 4),
        };
        _tabs.DrawItem += DrawTab;
        ListTimer.Watch(_tabs);

        AddPage("덱", _deck, dot: null);   // 맨 앞이라 처음에 골라져 있다(명세 16 §1.1)
        _synapsePage = AddPage("시냅스", _synapse, dot: TrayIcons.ColorOf(Health.Warning));
        _broadcastPage = AddPage("방송", _broadcastTab, dot: TrayIcons.ColorOf(Health.Error));   // 점은 OBS 연결 상태만(명세 03 §2.3)
        _vishamosPage = AddPage("비샤모스", _vishamos, dot: TrayIcons.PendingColor);
        AddPage("로그", _log, dot: null);

        _vishamos.Settings.GetRequested += () => VishamosConfigGetRequested?.Invoke();
        _vishamos.Settings.SetRequested += data => VishamosConfigSetRequested?.Invoke(data);
        _vishamos.Character.GetRequested += () => VishamosConfigGetRequested?.Invoke();
        _vishamos.Character.CharacterChosen += (id, motion) => VishamosCharacterChosen?.Invoke(id, motion);
        _vishamos.Character.WeaponChosen += (weapon, sub, main) => VishamosWeaponChosen?.Invoke(weapon, sub, main);
        _vishamos.Outfit.GetRequested += () => VishamosConfigGetRequested?.Invoke();
        _vishamos.Outfit.OutfitChosen += id => VishamosOutfitChosen?.Invoke(id);
        _vishamos.Outfit.ColorPresetChosen += id => VishamosColorPresetChosen?.Invoke(id);
        _vishamos.Outfit.ColorPresetEditRequested += (id, character, outfit) => VishamosColorPresetEditRequested?.Invoke(id, character, outfit);
        _vishamos.Space.GetRequested += () => VishamosConfigGetRequested?.Invoke();
        _vishamos.Space.SetRequested += data => VishamosConfigSetRequested?.Invoke(data);
        _vishamos.Space.SpaceChosen += id => VishamosSpaceChosen?.Invoke(id);
        _vishamos.Space.PoseRangeChanged += () => PoseRangeChanged?.Invoke();
        _vishamos.Space.SpacePresetChosen += (space, preset) => VishamosSpacePresetChosen?.Invoke(space, preset, true);
        _vishamos.Space.SpaceImagesRequested += () => VishamosSpaceImagesRequested?.Invoke();
        _vishamos.Space.SpaceObjectsRequested += () => VishamosSpaceObjectsRequested?.Invoke();
        _vishamos.Ui.GetRequested += () => VishamosConfigGetRequested?.Invoke();
        _vishamos.Ui.SetRequested += data => VishamosConfigSetRequested?.Invoke(data);
        _vishamos.Ui.ImagesRequested += () => VishamosSpaceImagesRequested?.Invoke();
        _vishamos.Ui.ObjectsRequested += () => VishamosSpaceObjectsRequested?.Invoke();
        _vishamos.Settings.SettingsClicked += () => ModuleSettingsRequested?.Invoke(Module.Vishamos);
        _vishamos.Settings.RunClicked += () => VishamosRunRequested?.Invoke();
        _synapse.SettingsClicked += m => ModuleSettingsRequested?.Invoke(m);
        _synapse.RunClicked += m => ModuleRunRequested?.Invoke(m);
        _synapse.ToggleClicked += m => ModuleToggleRequested?.Invoke(m);
        _synapse.PresetEditClicked += p => PresetEditRequested?.Invoke(p);
        _synapse.PresetKeyEditClicked += p => PresetKeyEditRequested?.Invoke(p);
        _synapse.PresetApplyClicked += p => PresetApplyRequested?.Invoke(p, "프리셋 탭");
        _synapse.PresetAddClicked += () => PresetAddRequested?.Invoke();
        _synapse.FavoriteChanged += OnFavoriteChanged;
        _vishamos.Character.FavoriteChanged += OnFavoriteChanged;
        _vishamos.Outfit.FavoriteChanged += OnFavoriteChanged;
        _vishamos.Space.FavoriteChanged += OnFavoriteChanged;
        _broadcastTab.SceneFavoriteClicked += uuid =>
        {
            ObsSceneFavoriteClicked?.Invoke(uuid);
            _deck.Redraw();
        };
        // 덱의 버튼은 각 탭의 ▶와 같은 길로 보낸다(명세 16 §2)
        _deck.GetRequested += () => VishamosConfigGetRequested?.Invoke();
        _deck.PresetClicked += p => PresetApplyRequested?.Invoke(p, "덱");
        _deck.FrontObjectToggled += (uid, on) => VishamosConfigSetRequested?.Invoke(VishamosFrontObject.SetJson(uid, new JsonObject { ["on"] = on }));
        _deck.SpaceClicked += id => VishamosSpaceChosen?.Invoke(id);
        _deck.SpacePresetClicked += (space, preset) => VishamosSpacePresetChosen?.Invoke(space, preset, false);
        _deck.SceneClicked += uuid => DeckSceneChosen?.Invoke(uuid);
        _deck.OutfitClicked += id => VishamosOutfitChosen?.Invoke(id);
        _deck.ColorPresetClicked += id => VishamosColorPresetChosen?.Invoke(id);
        _deck.WeaponClicked += (weapon, sub, main) => VishamosWeaponChosen?.Invoke(weapon, sub, main);
        _deck.InteractionClicked += (uid, action) => VishamosInteractionChosen?.Invoke(uid, action);
        _deck.SettingsClicked += ShowSettings;
        _broadcastTab.AuthClicked += () => ChzzkAuthRequested?.Invoke();
        _broadcastTab.Broadcast.YoutubeAuthClicked += () => YoutubeAuthRequested?.Invoke();
        _broadcastTab.SettingsClicked += () => ObsSettingsRequested?.Invoke();
        _broadcastTab.DetectSettingsClicked += uuid => ObsDetectSettingsRequested?.Invoke(uuid);
        _broadcastTab.MakeWatchClicked += uuid => ObsMakeWatchRequested?.Invoke(uuid);
        _broadcastTab.SceneKindChosen +=(uuid, kind) => ObsSceneKindChosen?.Invoke(uuid, kind);
        _broadcastTab.SceneWatchChosen += (uuid, watch) => ObsSceneWatchChosen?.Invoke(uuid, watch);
        _broadcastTab.Broadcast.MicListRequested += () => ObsMicListRequested?.Invoke();
        _broadcastTab.Broadcast.MicChosen += (uuid, name) => ObsMicChosen?.Invoke(uuid, name);
        _deck.Broadcast.MicToggleRequested += () => ObsMicToggleRequested?.Invoke();
        _broadcastTab.Broadcast.MarkerRequested += () => TimelineMarkerRequested?.Invoke();
        _broadcastTab.Broadcast.TimelineFolderRequested += () => TimelineFolderRequested?.Invoke();
        _deck.Broadcast.SearchRequested += q => BroadcastSearchRequested?.Invoke(q);
        _deck.Broadcast.ApplyRequested += (title, kind, game) => BroadcastApplyRequested?.Invoke(title, kind, game);
        _deck.Broadcast.CategoryAssigned += (kind, c) => BroadcastCategoryAssigned?.Invoke(kind, c);

        Controls.Add(_tabs);
    }

    /// <summary>Vishamos 목록의 즐겨찾기(설정 객체). 각 탭이 그대로 받아 ☆로 고친다(명세 16 §3)</summary>
    public void SetDeck(DeckSettings deck)
    {
        _vishamos.Character.SetDeck(deck);
        _vishamos.Outfit.SetDeck(deck);
        _vishamos.Space.SetDeck(deck);
        _deck.SetDeck(deck);
    }

    /// <summary>탭 밖(MCP)에서 즐겨찾기를 바꿨을 때 각 탭과 덱의 ☆를 맞춘다(명세 15 §5.4). 프리셋 줄은 SetPresets가 맞춘다</summary>
    public void RefreshFavorites()
    {
        _vishamos.Character.RefreshStars();
        _vishamos.Outfit.RefreshStars();
        _vishamos.Space.RefreshStars();
        _deck.Redraw();
    }

    void OnFavoriteChanged()
    {
        FavoritesChanged?.Invoke();
        _deck.Redraw();
    }

    // 덱 칸의 ⚙: 그 설정이 있는 탭으로 바꾼다(명세 16 §1.4)
    void ShowSettings(DeckTarget target)
    {
        switch (target)
        {
            case DeckTarget.Presets:
                _synapse.ShowPresets();
                _tabs.SelectedTab = _synapsePage;
                break;
            case DeckTarget.Scenes:
                _broadcastTab.ShowScenes();
                _tabs.SelectedTab = _broadcastPage;
                break;
            default:
                _vishamos.ShowSub(target switch
                {
                    DeckTarget.Outfit => _vishamos.Outfit,
                    DeckTarget.Character => _vishamos.Character,
                    DeckTarget.Ui => _vishamos.Ui,
                    _ => _vishamos.Space,
                });
                _tabs.SelectedTab = _vishamosPage;
                break;
        }
    }

    /// <summary>창이 보이고 포커스가 있고 방송 탭의 "방송" 하위 탭(채팅이 보이는 곳)이 선택됐는지 (이때는 채팅 알림 풍선을 띄우지 않는다, 명세 02 §2.2)</summary>
    public bool IsBeingWatched =>
        Visible && WindowState != FormWindowState.Minimized && ContainsFocus && _tabs.SelectedTab == _broadcastPage && _broadcastTab.ChatVisible;

    static Size ScaledSize(int width, int height, int dpi) =>
        new((int)Math.Round(width * dpi / 96.0), (int)Math.Round(height * dpi / 96.0));

    // 저장된 위치·크기로 연다. 값이 없거나 이상하거나, 중앙점이 어느 화면에도 없으면 기본 크기로 주 화면 가운데(명세 03 §1.2a)
    void ApplyStartBounds()
    {
        StartPosition = FormStartPosition.Manual;
        if (_window.TryGetBounds(out var saved)
            && saved.Width >= MinimumSize.Width && saved.Height >= MinimumSize.Height
            && Screen.AllScreens.Any(s => s.WorkingArea.Contains(saved.X + saved.Width / 2, saved.Y + saved.Height / 2)))
        {
            Bounds = saved;
            if (_window.Maximized) WindowState = FormWindowState.Maximized;   // 복원 크기는 위에서 정한 Bounds
            return;
        }
        var size = ScaledSize(DefaultWidth, DefaultHeight, DeviceDpi);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Bounds = new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
    }

    // 지금 창 상태를 Window에 담아 저장한다. 최소화 상태는 저장하지 않고, 최대화 중에는 복원 크기를 저장한다.
    // 맞춤(반반) 상태는 WindowState가 Normal이라 RestoreBounds(맞춤 전 크기일 수 있음) 대신 Bounds를 쓴다.
    void SaveWindow()
    {
        if (!_ready || !IsHandleCreated || WindowState == FormWindowState.Minimized) return;
        var maximized = WindowState == FormWindowState.Maximized;
        var bounds = maximized ? RestoreBounds : Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        if (_window.X == bounds.X && _window.Y == bounds.Y && _window.Width == bounds.Width && _window.Height == bounds.Height
            && _window.Maximized == maximized) return;
        _window.SetBounds(bounds);
        _window.Maximized = maximized;
        _saveWindow();
    }

    /// <summary>기다리던 저장이 있으면 지금 한다(숨기기·종료 직전)</summary>
    public void FlushWindow()
    {
        if (!_saveTimer.Enabled) return;
        _saveTimer.Stop();
        SaveWindow();
    }

    void QueueSaveWindow()
    {
        if (!_ready || _inSizeMove) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ready = true;
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        base.OnResizeBegin(e);
        _inSizeMove = true;
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        _inSizeMove = false;
        QueueSaveWindow();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        QueueSaveWindow();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        QueueSaveWindow();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        MinimumSize = ScaledSize(MinWidth, MinHeight, e.DeviceDpiNew);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _saveTimer.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>마지막에 보던 탭으로 창을 연다.</summary>
    public void ShowAndActivate()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    public void AddChat(ChzzkChat chat) => _broadcastTab.Chat.AddChat(chat);

    /// <summary>공간 위치 창의 슬라이더 범위(명세 12 §2.4b)</summary>
    public void SetPoseRange(PoseRangeSettings range) => _vishamos.Space.SetPoseRange(range);

    /// <summary>시냅스 탭 점과 상태 하위 탭의 시냅스 줄을 바꾼다. registered면 바디·페이스 줄을 보인다.</summary>
    public void SetSynapse(Health health, string status, bool registered, bool runEnabled)
    {
        SetDot(_synapsePage, health);
        _synapse.SetSynapse(health, status, registered, runEnabled);
    }

    /// <summary>방송 탭 "치지직 연동" 버튼을 켜거나 끈다(인증 URL이 있을 때만 켬).</summary>
    public void SetChzzkAuth(bool available) => _broadcastTab.SetChzzkAuth(available);

    /// <summary>프리셋 목록을 다시 그린다(명세 10 §3.1).</summary>
    public void SetPresets(IReadOnlyList<PresetSetting> presets, PresetSetting? lastApplied, Func<PresetSetting, bool> keyEditEnabled)
    {
        _synapse.SetPresets(presets, lastApplied, keyEditEnabled);
        _deck.SetPresets(presets, lastApplied);
    }

    /// <summary>방송 탭 점(OBS 연결 상태)과 맨 위 줄의 OBS 상태 글자를 바꾼다(명세 08 §2.5, 03 §2.3).</summary>
    public void SetObs(ObsLink link)
    {
        SetDot(_broadcastPage, link switch { ObsLink.Connected => Health.Ok, ObsLink.Connecting => Health.Warning, _ => Health.Error });
        _broadcastTab.SetLink(link);
        _deck.SetObs(link);
    }

    /// <summary>방송 탭 › 장면 하위 탭의 장면 목록을 바꾼다(명세 08 §3.1).</summary>
    public void SetObsScenes(IReadOnlyList<ObsSceneInfo> scenes, string? programUuid, IReadOnlyDictionary<string, ObsSceneSetting> settings)
    {
        _broadcastTab.SetScenes(scenes, programUuid, settings);
        _deck.SetScenes(scenes, programUuid, settings);
    }

    /// <summary>방송 탭 › 장면 하위 탭 목록의 감지 상태 글자를 바꾼다(명세 08 §3.1a).</summary>
    public void SetObsDetectStatus(string text) => _broadcastTab.SetDetectStatus(text);

    /// <summary>방송 탭의 마이크 상태·대상 입력과 덱의 음소거 버튼을 바꾼다(명세 14 §3, 16 §6).</summary>
    public void SetObsMic(MicState state, string uuid, string name)
    {
        _broadcastTab.Broadcast.SetMic(state, uuid, name);
        _deck.Broadcast.SetMic(state);
    }

    /// <summary>방송 탭 › 방송 하위 탭의 마커 버튼과 마지막 마커 글자를 맞춘다(명세 17 §4).</summary>
    public void SetTimeline(bool broadcasting, string lastMarker) => _broadcastTab.Broadcast.SetTimeline(broadcasting, lastMarker);

    /// <summary>방송 탭 › 방송 하위 탭의 마이크 입력 드롭다운 목록을 바꾼다(명세 14 §3.1).</summary>
    public void SetObsMicInputs(IReadOnlyList<ObsInputInfo> inputs) => _broadcastTab.Broadcast.SetMicInputs(inputs);

    /// <summary>방송 탭의 방송 정보와 덱의 방송 줄을 BroadcastControl의 지금 값으로 맞춘다(명세 14 §2, 16 §6).</summary>
    public void SetBroadcast(BroadcastControl info)
    {
        _broadcastTab.Broadcast.SetBroadcast(info);
        _deck.Broadcast.SetBroadcast(info);
    }

    /// <summary>유튜브 줄의 "연동 필요" 글자와 "유튜브 연동" 버튼(인증 URL이 있을 때만 켬)을 맞춘다(명세 14 §6.3·§6.4).</summary>
    public void SetYoutubeAuth(bool required, bool available) => _broadcastTab.Broadcast.SetYoutubeAuth(required, available);

    /// <summary>방송 탭 맨 위 줄의 치지직 점·상태 글자를 바꾼다. 탭 점에는 넣지 않는다(명세 03 §2.3).</summary>
    public void SetChzzk(Health health, bool authRequired) => _broadcastTab.SetChzzk(health, authRequired);

    /// <summary>로그 탭에 한 줄을 더한다. 서버 주소·채팅 내용·닉네임은 넣지 않는다.</summary>
    public void AddLog(Module module, string text, LogLevel level = LogLevel.Info, DateTime? time = null) =>
        _log.Add(module, text, level, time);

    /// <summary>바디·페이스 줄 점을 바꾼다(명세 03 §2.6).</summary>
    public void SetDevices(Health body, Health face) => _synapse.SetDevices(body, face);

    /// <summary>바디 줄 ▶️/⏹️ 모양과 활성 여부를 바꾼다(명세 05 §6.2).</summary>
    public void SetBodyToggle(bool on, bool enabled) => _synapse.SetBodyToggle(on, enabled);

    /// <summary>비샤모스 연결 상태를 탭 점과 비샤모스 › 설정에 알린다(명세 03 §2.6, 명세 07 §1.2). connections는 11 연결 수(명세 07 §1.9).</summary>
    public void SetVishamosLink(VishamosLink link, int connections)
    {
        _vishamos.SetConnections(connections);
        SetDot(_vishamosPage, link switch
        {
            VishamosLink.Connected => Health.Ok,
            VishamosLink.Checking or VishamosLink.Delay => Health.Warning,
            _ => Health.Error,
        });
        _vishamos.Settings.SetLink(link);
        _vishamos.Character.SetLink(link);
        _vishamos.Outfit.SetLink(link);
        _vishamos.Space.SetLink(link);
        _vishamos.Ui.SetLink(link);
        _deck.SetLink(link);
    }

    /// <summary>Vishamos 공간 목록(연결이 없어 비웠으면 null)을 비샤모스 › 공간에 알린다(명세 12 §2.2).</summary>
    public void SetVishamosSpaces(IReadOnlyList<VishamosSpace>? spaces)
    {
        _vishamos.Space.SetSpaces(spaces);
        _deck.SetSpaces(spaces);
        _synapse.SetSpaceIds(spaces?.Select(s => s.Id).ToList());   // 프리셋 줄의 "매칭 안 됨"(명세 10 §3.1b)
    }

    /// <summary>공간 프리셋 목록(명세 12 §5)을 비샤모스 › 공간에 알린다.</summary>
    public void SetSpacePresetBook(SpacePresetBook book)
    {
        _vishamos.Space.SetBook(book);
        _deck.SetBook(book);
        _synapse.SetSpaceText(book.Describe);   // 시냅스 프리셋 줄: Sp - room › 왕좌의 방(명세 12 §5.5c)
    }

    /// <summary>비샤모스 › 공간의 위치 창이나 공간 설정 팝업이 열려 있는지(명세 15 §2.11)</summary>
    public bool SpaceDialogOpen => _vishamos.Space.DialogOpen;

    /// <summary>배경 그림 목록(연결이 없어 비웠으면 null)을 공간 설정 팝업에 알린다(명세 12 §5.3f).</summary>
    public void SetSpaceImages(IReadOnlyList<string>? images)
    {
        _vishamos.Space.SetImages(images);
        _vishamos.Ui.SetImages(images);
    }

    /// <summary>소품 종류 목록(연결이 없어 비웠으면 null)을 공간 설정 팝업과 덱에 알린다(명세 12 §4.10, 16 §4.9).</summary>
    public void SetSpaceObjects(IReadOnlyList<VishamosObjectKind>? kinds)
    {
        _vishamos.Space.SetObjectKinds(kinds);
        _vishamos.Ui.SetObjectKinds(kinds);
        _deck.SetObjectKinds(kinds);
    }

    /// <summary>공간 프리셋이 바뀌어 공간 목록 줄의 이름을 다시 맞춘다(명세 12 §5.2b).</summary>
    public void RefreshVishamosSpaces()
    {
        _vishamos.Space.RefreshList();
        _deck.Redraw();
    }

    /// <summary>Vishamos 캐릭터 목록(연결이 없어 비웠으면 null)을 비샤모스 › 캐릭터에 알린다(명세 11 §1.2).</summary>
    public void SetVishamosCharacters(IReadOnlyList<VishamosCharacter>? characters)
    {
        _vishamos.Character.SetCharacters(characters);
        _vishamos.Outfit.SetCharacters(characters);
        _deck.SetCharacters(characters);
        _synapse.SetCharacterIds(characters?.Select(c => c.Id).ToList());
    }

    /// <summary>색 프리셋 목록과 사용자 선택 값의 색 프리셋 id를 비샤모스 › 의상에 알린다(명세 13 §3.1)</summary>
    public void SetVishamosColorPresets(IReadOnlyList<ColorPreset> presets, string selectedId)
    {
        _vishamos.Outfit.SetColorPresets(presets, selectedId);
        _deck.SetColorPresets(presets, selectedId);
    }

    /// <summary>비샤모스 › 설정의 ⏻를 누를 수 있게 하거나 막는다(명세 05 §1.10).</summary>
    public void SetVishamosRunEnabled(bool enabled) => _vishamos.Settings.SetRunEnabled(enabled);

    /// <summary>Vishamos의 config.get 답을 비샤모스 › 설정에 반영한다.</summary>
    public void ApplyVishamosConfig(VishamosConfig config)
    {
        _vishamos.Settings.ApplyConfig(config);
        _vishamos.Character.ApplyConfig(config);
        _vishamos.Outfit.ApplyConfig(config);
        _vishamos.Space.ApplyConfig(config);
        _vishamos.Ui.ApplyConfig(config);
        _deck.ApplyConfig(config);
    }

    /// <summary>
    /// Vishamos 로그(명세 07 §3). Body 통계·프레임 통계 줄은 설정 탭의 각 한 줄에만 덮어쓰고 로그 탭에는 넣지 않는다.
    /// 그 밖의 줄은 로그 탭에 넣고, 경고·에러는 설정 탭 "최근 알림"에도 보인다.
    /// Face 기록 경고가 오면 체크를 실제 상태에 맞추려고 config.get을 다시 보낸다(§1.6b).
    /// </summary>
    public void AddVishamosLog(DeviceLog log)
    {
        var time = log.Time.LocalDateTime;
        if (log.Message.StartsWith(MessageParser.BodyStatsPrefix, StringComparison.Ordinal))
        {
            _vishamos.Settings.SetBodyStats(time, log.Message[MessageParser.BodyStatsPrefix.Length..].TrimStart());
            return;
        }
        if (log.Message.StartsWith(MessageParser.FrameStatsPrefix, StringComparison.Ordinal))
        {
            _vishamos.Settings.SetFrameStats(time, log.Message[MessageParser.FrameStatsPrefix.Length..].TrimStart());
            return;
        }
        AddLog(Module.Vishamos, log.Text, log.Level, time);
        if (log.Level >= LogLevel.Warn) _vishamos.Settings.SetLastAlert(time, log.Text);
        // 11 연결이 없으면 받는 쪽이 보내지 않는다(§2.5)
        if (log.Level == LogLevel.Warn && log.Message.StartsWith(MessageParser.FaceRecordPrefix, StringComparison.Ordinal))
            VishamosConfigGetRequested?.Invoke();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // X 버튼은 숨기기만 한다. 종료는 트레이 메뉴에서.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            FlushWindow();
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    /// <param name="dot">탭 제목 앞 점 색. null이면 점을 그리지 않는다.</param>
    TabPage AddPage(string title, UserControl content, Color? dot)
    {
        content.Dock = DockStyle.Fill;
        var page = new TabPage(title) { UseVisualStyleBackColor = true };
        page.Controls.Add(content);
        _tabs.TabPages.Add(page);
        if (dot is Color color) _dots[page] = color;
        return page;
    }

    void SetDot(TabPage page, Health health)
    {
        var color = TrayIcons.ColorOf(health);
        if (_dots[page] == color) return;
        _dots[page] = color;
        _tabs.Invalidate();
    }

    void DrawTab(object? sender, DrawItemEventArgs e)
    {
        var page = _tabs.TabPages[e.Index];
        var bounds = e.Bounds;
        var g = e.Graphics;
        using (var bg = new SolidBrush(SystemColors.Control)) g.FillRectangle(bg, bounds);

        int textLeft = bounds.Left;
        if (_dots.TryGetValue(page, out var color))
        {
            int d = Math.Max(6, _tabs.Font.Height / 2);
            var dot = new Rectangle(bounds.Left + 6, bounds.Top + (bounds.Height - d) / 2, d, d);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var b = new SolidBrush(color);
            g.FillEllipse(b, dot);
            textLeft = dot.Right + 2;
        }

        var textBounds = Rectangle.FromLTRB(textLeft, bounds.Top, bounds.Right, bounds.Bottom);
        TextRenderer.DrawText(g, page.Text, _tabs.Font, textBounds, SystemColors.ControlText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}
