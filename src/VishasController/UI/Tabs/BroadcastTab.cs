using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 방송 탭(OBS 탭과 치지직 탭을 합친 것, 명세 03 §1.3): 맨 위 한 줄에 OBS 연결 상태·"⚙ 연결 설정"(명세 08 §2.1·§2.5)과
/// 치지직 연결 상태·"치지직 연동"(명세 14 §1.1, 04 §2.2), 아래에 하위 탭 "방송 / 장면".
/// "방송"은 왼쪽 채팅 | 오른쪽 방송 정보·마이크를 경계로 나눈다(명세 14 §1.1a). 장면 전환·녹음 자리는 아직 비활성(명세 03 §3.5).
/// </summary>
public sealed class BroadcastTab : UserControl
{
    const int ChatMinWidth = 240;        // 논리 px(명세 14 §1.1a)
    const int InfoMinWidth = 280;

    /// <summary>"방송" 하위 탭 왼쪽의 채팅(명세 04 §1)</summary>
    public ChatTab Chat { get; } = new();

    /// <summary>"방송" 하위 탭 오른쪽의 방송 정보·마이크(명세 14 §2·§3)</summary>
    public ObsBroadcastPage Broadcast { get; } = new();

    readonly Label _dot = new() { Text = "●", AutoSize = true, Margin = new Padding(3, 6, 0, 3) };
    readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    readonly Label _chzzkDot = new() { Text = "●", AutoSize = true, Margin = new Padding(3, 6, 0, 3) };
    readonly Label _chzzkStatus = new() { AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    // 인증 URL이 있을 때만 누를 수 있다. 자동으로 브라우저를 열지 않는다(방송 화면 노출)
    readonly Button _auth = new() { Text = "치지직 연동", AutoSize = true, Enabled = false };
    readonly SplitContainer _split = new() { Dock = DockStyle.Fill };
    readonly TabControl _subTabs = new() { Dock = DockStyle.Fill };
    double _ratio;          // 채팅 폭 비율. 창 크기가 바뀌어도 유지한다
    bool _applying;         // 코드가 경계를 옮기는 동안 사용자가 끈 것으로 보지 않는다
    bool _userMoving;       // 사용자가 경계를 끌고 있다

    // 장면 목록(명세 08 §3.1). 종류·감시 장면은 목록에서 고른 줄을 아래 칸에서 바꾼다.
    readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
    };
    readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    readonly ComboBox _watch = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    readonly FlowLayoutPanel _editor = new() { Dock = DockStyle.Bottom, AutoSize = true, Enabled = false };
    readonly Button _detect = new() { Text = "⚙ 감지 설정", AutoSize = true, Enabled = false, Margin = new Padding(12, 3, 3, 3) };
    readonly Button _makeWatch = new() { Text = "감시 장면 만들기", AutoSize = true, Enabled = false, Margin = new Padding(12, 3, 3, 3) };
    IReadOnlyList<ObsSceneInfo> _scenes = [];
    IReadOnlyDictionary<string, ObsSceneSetting> _settings = new Dictionary<string, ObsSceneSetting>();
    string? _programUuid;
    string _detectText = "";   // 감지 상태 글자(§3.1a). 목록을 다시 그려도 방송 중인 게임 장면 줄에 다시 붙인다
    bool _updating;   // 코드가 목록·콤보 상자를 채우는 동안 선택 이벤트를 무시한다

    sealed record Choice(string? Uuid, string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>"⚙ 연결 설정"을 눌렀을 때</summary>
    public event Action? SettingsClicked;

    /// <summary>장면 종류를 골랐을 때(sceneUuid, 종류)</summary>
    public event Action<string, ObsSceneKind>? SceneKindChosen;

    /// <summary>게임 장면의 감시 장면을 골랐을 때(sceneUuid, 감시 장면 sceneUuid 또는 null)</summary>
    public event Action<string, string?>? SceneWatchChosen;

    /// <summary>감시용 장면의 "⚙ 감지 설정"을 눌렀을 때(sceneUuid, 명세 08 §7.1)</summary>
    public event Action<string>? DetectSettingsClicked;

    /// <summary>게임 장면의 "감시 장면 만들기"를 눌렀을 때(sceneUuid, 명세 08 §3.5a)</summary>
    public event Action<string>? MakeWatchClicked;

    /// <summary>장면 목록의 ☆ 칸을 눌렀을 때(sceneUuid, 명세 16 §3.2a). 받는 쪽이 설정 값을 바꾼다</summary>
    public event Action<string>? SceneFavoriteClicked;

    /// <summary>"치지직 연동"을 눌렀을 때</summary>
    public event Action? AuthClicked;

    /// <summary>사용자가 채팅 | 방송 정보 경계를 끌어 놓았을 때(채팅 폭 비율, 명세 14 §1.1a)</summary>
    public event Action<double>? ChatRatioChanged;

    /// <param name="chatRatio">저장된 채팅 폭 비율. 없거나 이상하면 0.55(명세 14 §1.1a)</param>
    public BroadcastTab(double? chatRatio)
    {
        _ratio = chatRatio is { } r && double.IsFinite(r) && r > 0 && r < 1 ? r : 0.55;
        var scenes = new GroupBox { Text = "장면", Dock = DockStyle.Fill };
        _list.Columns.Add("☆", 32);   // 덱에 보이기(명세 16 §3.2a). 감시용 장면은 비운다
        _list.Columns.Add("장면", 220);
        // 두 번 누른 것의 둘째는 MouseDoubleClick으로만 온다
        _list.MouseClick += (_, e) => OnListClick(e);
        _list.MouseDoubleClick += (_, e) => OnListClick(e);
        _list.Columns.Add("종류", 70);
        _list.Columns.Add("감시 장면", 180);
        _list.Columns.Add("감지 상태", 260);
        _list.SelectedIndexChanged += (_, _) => { if (!_updating) LoadEditor(); };
        scenes.Controls.Add(_list);

        _kind.Items.AddRange(["일반", "게임", "감시용"]);   // ObsSceneKind 순서
        _kind.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || SelectedUuid is not { } uuid || _kind.SelectedIndex < 0) return;
            SceneKindChosen?.Invoke(uuid, (ObsSceneKind)_kind.SelectedIndex);
        };
        _watch.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || SelectedUuid is not { } uuid || _watch.SelectedItem is not Choice c) return;
            SceneWatchChosen?.Invoke(uuid, c.Uuid);
        };
        _editor.Controls.Add(new Label { Text = "종류", AutoSize = true, Margin = new Padding(3, 7, 0, 3) });
        _editor.Controls.Add(_kind);
        _editor.Controls.Add(new Label { Text = "감시 장면", AutoSize = true, Margin = new Padding(12, 7, 0, 3) });
        _editor.Controls.Add(_watch);
        _makeWatch.Click += (_, _) => { if (SelectedUuid is { } uuid) MakeWatchClicked?.Invoke(uuid); };
        _editor.Controls.Add(_makeWatch);
        _detect.Click += (_, _) => { if (SelectedUuid is { } uuid) DetectSettingsClicked?.Invoke(uuid); };
        _editor.Controls.Add(_detect);
        scenes.Controls.Add(_editor);

        var sceneButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        sceneButtons.Controls.Add(new Button { Text = "전환", AutoSize = true, Enabled = false });
        scenes.Controls.Add(sceneButtons);

        var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        controls.Controls.Add(new Button { Text = "녹음 시작", AutoSize = true, Enabled = false });
        controls.Controls.Add(new Label { Text = "방송 상태: -", AutoSize = true, Enabled = false, Margin = new Padding(12, 8, 3, 3) });

        var settings = new Button { Text = "⚙ 연결 설정", AutoSize = true };
        settings.Click += (_, _) => SettingsClicked?.Invoke();
        _auth.Click += (_, _) => AuthClicked?.Invoke();
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        top.Controls.Add(new Label { Text = "OBS", AutoSize = true, Margin = new Padding(3, 6, 0, 3) });
        top.Controls.Add(_dot);
        top.Controls.Add(_status);
        top.Controls.Add(settings);
        top.Controls.Add(new Label { Text = "치지직", AutoSize = true, Margin = new Padding(24, 6, 0, 3) });
        top.Controls.Add(_chzzkDot);
        top.Controls.Add(_chzzkStatus);
        top.Controls.Add(_auth);

        // 하위 탭 "방송 / 장면"(명세 14 §1.1). 연결 상태 줄은 하위 탭 위에 둔다
        Chat.Dock = DockStyle.Fill;
        Broadcast.Dock = DockStyle.Fill;
        _split.Panel1.Controls.Add(Chat);
        _split.Panel2.Controls.Add(Broadcast);
        _split.SizeChanged += (_, _) => ApplyRatio();
        _split.VisibleChanged += (_, _) => ApplyRatio();
        _split.SplitterMoving += (_, _) => { if (!_applying) _userMoving = true; };
        _split.SplitterMoved += (_, _) => OnSplitterMoved();
        var broadcastPage = new TabPage("방송");
        broadcastPage.Controls.Add(_split);
        var scenePage = new TabPage("장면");
        scenePage.Controls.Add(scenes);
        scenePage.Controls.Add(controls);
        _subTabs.TabPages.Add(broadcastPage);
        _subTabs.TabPages.Add(scenePage);

        Controls.Add(_subTabs);
        Controls.Add(top);   // 나중에 넣은 것이 먼저 배치되어 맨 위에 온다

        SetLink(ObsLink.Disconnected);
        SetChzzk(Health.Error, false);
    }

    /// <summary>"방송" 하위 탭이 선택돼 채팅이 보이는 상태인지(명세 02 §2.2)</summary>
    public bool ChatVisible => _subTabs.SelectedIndex == 0;

    /// <summary>"장면" 하위 탭을 고른다(덱의 ⚙)</summary>
    public void ShowScenes() => _subTabs.SelectedIndex = 1;

    // 채팅 폭을 저장된 비율로 맞춘다. SplitContainer는 폭이 최소 폭 합보다 작을 때 SplitterDistance·최소 폭을 설정하면
    // 예외가 나므로, 충분히 넓을 때만 만진다(처음 만들어졌거나 숨겨져 폭이 작은 때는 건너뛰고 나중 SizeChanged에서 맞춘다).
    void ApplyRatio()
    {
        var scale = DeviceDpi / 96f;
        int min1 = (int)Math.Round(ChatMinWidth * scale), min2 = (int)Math.Round(InfoMinWidth * scale);
        int total = _split.Width - _split.SplitterWidth;
        if (total < min1 + min2) return;
        var wasApplying = _applying;
        _applying = true;
        try
        {
            if (_split.Panel1MinSize != min1) _split.Panel1MinSize = min1;
            if (_split.Panel2MinSize != min2) _split.Panel2MinSize = min2;
            var distance = Math.Clamp((int)Math.Round(total * _ratio), min1, total - min2);
            if (distance != _split.SplitterDistance) _split.SplitterDistance = distance;
        }
        finally { _applying = wasApplying; }
    }

    void OnSplitterMoved()
    {
        if (_applying || !_userMoving) return;
        _userMoving = false;
        int total = _split.Width - _split.SplitterWidth;
        if (total <= 0) return;
        var ratio = (double)_split.SplitterDistance / total;
        if (!double.IsFinite(ratio) || ratio <= 0 || ratio >= 1) return;
        _ratio = ratio;
        ChatRatioChanged?.Invoke(ratio);
    }

    /// <summary>치지직 연결 점·상태 글자(명세 14 §1.1). authRequired면 "연동 필요", 아니면 점 색과 같은 구분이다.</summary>
    public void SetChzzk(Health health, bool authRequired)
    {
        _chzzkDot.ForeColor = TrayIcons.ColorOf(health);
        _chzzkStatus.Text = authRequired ? "연동 필요" : health switch { Health.Ok => "연결됨", Health.Warning => "연결 중", _ => "연결 안 됨" };
    }

    /// <summary>"치지직 연동" 버튼을 켜거나 끈다(인증 URL이 있을 때만 켬).</summary>
    public void SetChzzkAuth(bool available) => _auth.Enabled = available;

    // ☆ 칸을 누르면 그 장면의 즐겨찾기를 바꾼다. 목록은 다시 만들지 않고 글자만 바꾼다(스크롤 유지)
    void OnListClick(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _list.GetItemAt(e.X, e.Y) is not { Tag: string uuid } item) return;
        if (e.X >= item.SubItems[1].Bounds.Left || SettingOf(uuid)?.Kind == ObsSceneKind.Watcher) return;
        SceneFavoriteClicked?.Invoke(uuid);
        item.Text = StarText(SettingOf(uuid));
    }

    static string StarText(ObsSceneSetting? set) =>
        set?.Kind == ObsSceneKind.Watcher ? "" : FavoriteButton.Glyph(set?.Favorite == true);

    string? SelectedUuid => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as string : null;

    static string KindText(ObsSceneKind kind) => kind switch { ObsSceneKind.Game => "게임", ObsSceneKind.Watcher => "감시용", _ => "일반" };

    ObsSceneSetting? SettingOf(string uuid) => _settings.TryGetValue(uuid, out var s) ? s : null;

    /// <summary>장면 목록을 다시 그린다. 방송 중인 장면에는 표시를 붙이고, 같은 장면이 선택돼 있었으면 유지한다(명세 08 §3.1).</summary>
    public void SetScenes(IReadOnlyList<ObsSceneInfo> scenes, string? programUuid, IReadOnlyDictionary<string, ObsSceneSetting> settings)
    {
        _scenes = scenes;
        _settings = settings;
        var selected = SelectedUuid;
        _updating = true;
        try
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var s in scenes)
            {
                var set = SettingOf(s.Uuid);
                var kind = set?.Kind ?? ObsSceneKind.General;
                var watch = "";
                if (kind == ObsSceneKind.Game && !string.IsNullOrEmpty(set?.Watch))
                    watch = scenes.FirstOrDefault(x => x.Uuid == set.Watch)?.Name ?? "(없음)";
                var name = s.Uuid == programUuid ? $"▶ {s.Name} (방송 중)" : s.Name;
                var detect = s.Uuid == programUuid && kind == ObsSceneKind.Game ? _detectText : "";
                _list.Items.Add(new ListViewItem([StarText(set), name, KindText(kind), watch, detect]) { Tag = s.Uuid, Selected = s.Uuid == selected });
            }
            _list.EndUpdate();
        }
        finally { _updating = false; }
        _programUuid = programUuid;
        LoadEditor();
    }

    /// <summary>방송 중인 게임 장면 줄의 "감지 상태" 글자만 바꾼다(명세 08 §3.1a). 목록은 다시 만들지 않는다.</summary>
    public void SetDetectStatus(string text)
    {
        _detectText = text;
        foreach (ListViewItem item in _list.Items)
        {
            if (item.Tag as string != _programUuid || SettingOf(_programUuid ?? "")?.Kind != ObsSceneKind.Game) continue;
            if (item.SubItems[4].Text != text) item.SubItems[4].Text = text;
        }
    }

    // 선택한 장면의 종류·감시 장면을 아래 칸에 채운다. 감시 장면 칸은 종류가 게임일 때만 켠다(§3.3).
    void LoadEditor()
    {
        var uuid = SelectedUuid;
        _editor.Enabled = uuid != null;
        _updating = true;
        try
        {
            _watch.Items.Clear();
            if (uuid == null)
            {
                _kind.SelectedIndex = -1;
                _watch.Enabled = false;
                _detect.Enabled = false;
                _makeWatch.Enabled = false;
                return;
            }
            var set = SettingOf(uuid);
            var kind = set?.Kind ?? ObsSceneKind.General;
            _kind.SelectedIndex = (int)kind;
            _watch.Items.Add(new Choice(null, "(없음)"));
            foreach (var s in _scenes)
                if (SettingOf(s.Uuid)?.Kind == ObsSceneKind.Watcher) _watch.Items.Add(new Choice(s.Uuid, s.Name));
            var index = 0;
            for (var i = 1; i < _watch.Items.Count; i++)
                if (((Choice)_watch.Items[i]!).Uuid == set?.Watch) index = i;
            _watch.SelectedIndex = index;
            _watch.Enabled = kind == ObsSceneKind.Game;
            _detect.Enabled = kind == ObsSceneKind.Watcher;
            _makeWatch.Enabled = kind == ObsSceneKind.Game;
        }
        finally { _updating = false; }
    }

    /// <summary>연결 상태를 점과 글자로 보인다.</summary>
    public void SetLink(ObsLink link)
    {
        var (health, text) = link switch
        {
            ObsLink.Connected => (Health.Ok, "연결됨"),
            ObsLink.Connecting => (Health.Warning, "연결 중"),
            _ => (Health.Error, "연결 안 됨"),
        };
        _dot.ForeColor = TrayIcons.ColorOf(health);
        _status.Text = text;
    }
}
