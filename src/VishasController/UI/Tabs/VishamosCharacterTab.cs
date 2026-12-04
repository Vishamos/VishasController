using System.Text.Json;
using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 › 캐릭터 하위 탭(명세 11 §1): 지금 캐릭터·게임, 자리비움, 키 요약과 "키 편집".
/// 연결 상태·config.get 답은 설정 하위 탭과 같은 값을 받아 각자 자기 칸을 맞춘다. 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// </summary>
public sealed class VishamosCharacterTab : UserControl
{
    readonly Label _gameLine = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 8, 3, 3) };
    readonly ListBox _list = new() { Dock = DockStyle.Fill, Margin = new Padding(9, 3, 9, 3), IntegralHeight = false, Font = new Font(FontFamily.GenericMonospace, Control.DefaultFont.SizeInPoints) };
    readonly Button _switch = new() { Text = "전환", AutoSize = true, Enabled = false, Anchor = AnchorStyles.Top };
    TableLayoutPanel _listRow = null!;   // 생성자에서 채운다
    List<string?> _rowIds = [];   // _list 줄마다의 캐릭터 id. 안내 줄은 null
    string? _appliedCharacter;    // [P]: 마지막으로 적용한 프리셋의 캐릭터(§1.2a)
    string? _selectedCharacter;   // [*]: 사용자 선택 값의 캐릭터
    readonly Button _refresh;
    readonly CheckBox _away = new() { Text = "자리비움", AutoSize = true };
    readonly Label _summary = new() { AutoSize = true, Margin = new Padding(3, 8, 12, 3) };
    readonly Button _editKeys = new() { Text = "키 편집", AutoSize = true, Enabled = false };

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null(§1.5)
    IReadOnlyList<VishamosCharacter>? _characters;
    bool _applying;   // 받은 값으로 체크를 맞추는 중이면 보내지 않는다(§1.3)

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    /// <summary>캐릭터 목록에서 지금과 다른 줄을 골랐을 때. 인자는 캐릭터 id(§1.2b)</summary>
    public event Action<string>? CharacterChosen;

    /// <summary>"키 편집"을 눌렀을 때. 인자는 마지막 config.get 답</summary>
    public event Action<VishamosConfig>? KeyEditRequested;

    /// <summary>마지막으로 받은 config.get 답(연결이 없으면 null). 키 편집 창이 저장 직전에 캐릭터·게임이 바뀌었는지 볼 때 쓴다(§2.12)</summary>
    public VishamosConfig? LastConfig => _config;

    public VishamosCharacterTab()
    {
        // ⟳는 명세 07 §1.2a와 같은 정사각형 아이콘 버튼
        var iconFont = new Font(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = iconFont, Enabled = false, Anchor = AnchorStyles.Right };
        var side = _refresh.GetPreferredSize(Size.Empty).Height;
        _refresh.Size = new Size(side, side);
        new ToolTip().SetToolTip(_refresh, "새로 고침");
        _refresh.Click += (_, _) => Reload();

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_gameLine, 0, 0);
        top.Controls.Add(_refresh, 1, 0);

        // 줄을 고르는 것은 선택만 한다. 전환은 [전환] 버튼이 한다(§1.2b)
        _list.SelectedIndexChanged += (_, _) => UpdateSwitchEnabled();
        _switch.Click += (_, _) =>
        {
            if (SelectedId is { } id && id != _config?.Character) CharacterChosen?.Invoke(id);
        };
        var listRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        listRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        listRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        listRow.Controls.Add(_list, 0, 0);
        listRow.Controls.Add(_switch, 1, 0);
        _listRow = listRow;

        _away.CheckedChanged += (_, _) =>
        {
            if (!_applying && IsConnected) SetRequested?.Invoke(JsonSerializer.Serialize(new Dictionary<string, object> { ["away"] = _away.Checked }));
        };
        _away.Margin = new Padding(9, 6, 3, 6);

        _editKeys.Click += (_, _) =>
        {
            if (_config == null) return;
            if (_config.Keys == null)   // §2.9
            {
                MessageBox.Show(this, "Vishamos 키 목록을 읽을 수 없어 편집할 수 없습니다", "키 편집", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            KeyEditRequested?.Invoke(_config);
        };
        var keyRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Fill };
        keyRow.Controls.Add(_summary);
        keyRow.Controls.Add(_editKeys);
        var group = new GroupBox
        {
            Text = "키",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 3, 6, 6),
            Margin = new Padding(9, 6, 9, 3),
        };
        group.Controls.Add(keyRow);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(6) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.Dock = DockStyle.Fill;
        group.Dock = DockStyle.Fill;
        root.Controls.Add(top);
        root.Controls.Add(_listRow);
        root.Controls.Add(_away);
        root.Controls.Add(group);
        Controls.Add(root);

        VisibleChanged += (_, _) => { if (Visible) Reload(); };   // 캐릭터 하위 탭이 보이게 될 때(§1.6 ①)
        UpdateView();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>서버가 알려 준 11의 연결 상태. 연결이 없다가 생기면 보이는 동안 다시 읽고(§1.6 ②), 없어지면 받은 답을 잊는다(§1.5)</summary>
    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected) _config = null;
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>Vishamos의 config.get 답(config.set 뒤의 답 포함). §1.2∼§1.4를 맞춘다(§1.7)</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _config = config;
        _applying = true;
        try { _away.Checked = config.Away == true; }
        finally { _applying = false; }
        UpdateView();
        // 답이 오면 고른 줄도 지금 캐릭터로 다시 맞춘다(§1.2b)
        _applying = true;
        try { _list.SelectedIndex = config.Character is { } id ? _rowIds.IndexOf(id) : -1; }
        finally { _applying = false; }
        UpdateSwitchEnabled();
    }

    /// <summary>[P]·[*] 표시를 바꾼다(§1.2a). 프리셋 적용·사용자 선택 값이 바뀔 때 부른다</summary>
    public void SetMarks(string? applied, string? selected)
    {
        _appliedCharacter = applied is { Length: > 0 } ? applied : null;
        _selectedCharacter = selected is { Length: > 0 } ? selected : null;
        UpdateView();
    }

    /// <summary>characters.get 답(연결이 없어 비웠으면 null). 캐릭터 목록을 맞춘다(§1.2a)</summary>
    public void SetCharacters(IReadOnlyList<VishamosCharacter>? characters)
    {
        _characters = characters;
        UpdateView();
    }

    // ── 화면 ────────────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    void Reload()
    {
        if (IsConnected) GetRequested?.Invoke();
    }

    /// <summary>§1.2a 캐릭터 목록. 고른 줄은 config.get 답의 character. 줄을 맞추는 동안은 전환을 보내지 않는다</summary>
    void UpdateList(VishamosConfig? config)
    {
        var ids = new List<string?>();
        var lines = new List<string>();
        if (_characters is { } characters)
        {
            foreach (var c in characters)
            {
                var mark = c.Id == _selectedCharacter ? "[*]" : c.Id == _appliedCharacter ? "[P]" : "   ";
                var kind = c.IsGame ? "게임" : c.IsTracking ? "대화" : "";
                ids.Add(c.Id);
                lines.Add($"{mark} {c.Id,-16} {kind}".TrimEnd());
            }
        }
        else if (config?.Character is { } only)
        {
            ids.Add(only);
            lines.Add($"    {only}");
        }
        else
        {
            ids.Add(null);
            lines.Add("캐릭터 목록을 받지 못했습니다");
        }

        var keep = SelectedId ?? config?.Character;   // 목록을 다시 채워도 고른 줄을 유지한다
        _applying = true;
        try
        {
            if (!lines.SequenceEqual(_list.Items.Cast<string>()))
            {
                _list.BeginUpdate();
                _list.Items.Clear();
                _list.Items.AddRange(lines.Cast<object>().ToArray());
                _list.EndUpdate();
            }
            _rowIds = ids;
            _list.SelectedIndex = keep != null ? ids.IndexOf(keep) : -1;
        }
        finally { _applying = false; }
        _list.Height = _list.ItemHeight * Math.Clamp(lines.Count, 1, 8) + 4;
        _listRow.Height = _list.Height + _list.Margin.Vertical;
        UpdateSwitchEnabled();
    }

    string? SelectedId => _list.SelectedIndex >= 0 && _list.SelectedIndex < _rowIds.Count ? _rowIds[_list.SelectedIndex] : null;

    /// <summary>§1.5: 고른 줄이 지금 Vishamos 캐릭터가 아니고 목록이 켜져 있을 때만 [전환] 활성</summary>
    void UpdateSwitchEnabled() => _switch.Enabled = _list.Enabled && SelectedId is { } id && id != _config?.Character;

    void UpdateView()
    {
        var config = _config;
        VishamosCharacter? current = config?.Character is { } id ? _characters?.FirstOrDefault(c => c.Id == id) : null;
        UpdateList(config);
        _gameLine.Text = $"게임: {(config == null || config.Character == null || !config.GamePresent ? "–" : config.Game ?? "캐릭터별")}";

        _summary.Text = config?.Keys is { } keys
            ? $"동작 키 {keys.Action.Count} · 구성 키 {keys.Set.Count} · 이동 {keys.MoveDirectionCount}방향"
            : config is { KeysPresent: true } ? "읽을 수 없음" : "–";

        // §1.5: 연결이 없으면 모두 비활성, 답을 받기 전이면 ⟳만. game 캐릭터는 자리비움, tracking 캐릭터는 키 편집을 막는다. 모드를 모르면 둘 다 연다
        bool linked = IsConnected && config != null;
        _refresh.Enabled = IsConnected;
        _list.Enabled = linked && _characters != null;
        UpdateSwitchEnabled();
        _away.Enabled = linked && config!.Away != null && current is not { IsGame: true };
        _editKeys.Enabled = linked && config!.Character != null && current is not { IsTracking: true };
    }
}
