using System.Diagnostics;
using System.Globalization;
using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 › 의상 하위 탭(명세 13 §3): 지금 캐릭터의 의상마다 원본 줄과 그 아래 색 프리셋 줄, 줄마다 ▶.
/// 색 프리셋 편집 창(⚙️·"+ 색 프리셋 추가")은 이벤트로 열어 달라고 하고 TrayContext가 연다. 보내는 일도 이벤트로 넘긴다.
/// </summary>
public sealed class VishamosOutfitTab : UserControl
{
    readonly TableLayoutPanel _root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(6) };
    // 목록은 WPF(§3.1b). 처음 보일 때 만들고 그 전에는 null
    Action<IReadOnlyList<VishamosListRow>>? _show;
    readonly List<VishamosListRow> _rows = [];   // 만드는 중인 줄(추가 버튼 포함)
    readonly Label _title = new() { Text = "의상", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    readonly Button _refresh;

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null
    IReadOnlyList<VishamosCharacter>? _characters;
    IReadOnlyList<ColorPreset> _presets = [];
    string _selectedPresetId = "";   // 사용자 선택 값의 색 프리셋 id
    string? _listKey;   // 지금 그려진 줄의 내용 요약. 같으면 줄을 다시 만들지 않는다
    ListState? _state;   // 지금 보이는 강조·활성
    readonly List<Action<ListState>> _marks = [];   // 줄마다 강조와 ▶ 활성을 맞추는 일
    readonly ListTimer _timer = new("의상");
    DeckSettings _deck = new();   // 즐겨찾기. 설정의 객체를 그대로 받아 ☆가 고친다

    /// <summary>줄의 ☆를 눌러 즐겨찾기를 바꿨을 때(명세 16 §3)</summary>
    public event Action? FavoriteChanged;

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>원본 줄의 ▶. 인자는 의상 id(§3.2)</summary>
    public event Action<string>? OutfitChosen;

    /// <summary>색 프리셋 줄의 ▶. 인자는 색 프리셋 id(§3.3)</summary>
    public event Action<string>? ColorPresetChosen;

    /// <summary>색 프리셋 편집 창을 열어 달라는 요청(§2.1). 인자는 색 프리셋 id(새로 만들 때 ""), 캐릭터 id, 의상 id</summary>
    public event Action<string, string, string>? ColorPresetEditRequested;

    public VishamosOutfitTab()
    {
        var iconFont = new Font(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = iconFont,Enabled = false, Anchor = AnchorStyles.Right };
        var side = _refresh.GetPreferredSize(Size.Empty).Height;
        _refresh.Size = new Size(side, side);
        new ToolTip().SetToolTip(_refresh, "새로 고침");
        _refresh.Click += (_, _) => Reload();

        // 머리: 왼쪽에 "<캐릭터>의 의상", 오른쪽 끝에 ⟳(§3.1)
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_title, 0, 0);
        top.Controls.Add(_refresh, 1, 0);

        // 탭은 스크롤하지 않고 목록이 남는 높이를 받아 그 안에서 스크롤한다(명세 11 §1.9e)
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _root.Controls.Add(top);
        Controls.Add(_root);

        VisibleChanged += (_, _) =>
        {
            if (!Visible) return;
            if (_show == null)
            {
                _show = VishamosListHost.Add(_root);
                UpdateView();   // 그동안 받아 둔 값을 넣는다
            }
            Reload();
        };
        UpdateView();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>☆가 고칠 즐겨찾기(설정 객체)를 정한다(명세 16 §3.5)</summary>
    public void SetDeck(DeckSettings deck) => _deck = deck;

    /// <summary>탭 밖(MCP)에서 즐겨찾기를 바꿨을 때. 목록 요약에는 ☆가 없어 요약을 버리고 다시 그린다</summary>
    public void RefreshStars()
    {
        _listKey = null;
        UpdateView();
    }

    /// <summary>서버가 알려 준 11의 연결 상태. 연결이 없다가 생기면 보이는 동안 다시 읽고, 없어지면 받은 답을 잊는다</summary>
    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected) _config = null;
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>Vishamos의 config.get 답(config.set 뒤의 답 포함). 지금 줄을 맞춘다(§3.4)</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _timer.Answered();
        _config = config;
        UpdateView();
    }

    /// <summary>characters.get 답(연결이 없어 비웠으면 null)</summary>
    public void SetCharacters(IReadOnlyList<VishamosCharacter>? characters)
    {
        _characters = characters;
        UpdateView();
    }

    /// <summary>색 프리셋 목록과 사용자 선택 값의 색 프리셋 id(없으면 "")</summary>
    public void SetColorPresets(IReadOnlyList<ColorPreset> presets, string selectedId)
    {
        _presets = presets;
        _selectedPresetId = selectedId;
        UpdateView();
    }

    // ── 화면 ────────────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    void Reload()
    {
        if (!IsConnected) return;
        _timer.Asked();
        GetRequested?.Invoke();
    }

    /// <summary>§3.1 의상 목록. 지금 줄(§3.4)은 배경을 바꾸고 ▶를 끈다. enabled가 false면 ▶ 모두 비활성(§3.5). 줄이 전과 같으면 다시 만들지 않고 강조와 ▶ 활성만 맞춘다</summary>
    void UpdateList(VishamosConfig? config, bool enabled)
    {
        if (_show == null) return;   // 아직 보인 적이 없다. 받은 값은 필드에 남아 있다
        var start = Stopwatch.GetTimestamp();
        var character = config?.Character ?? "";
        var outfits = _characters?.FirstOrDefault(c => c.Id == character)?.Outfits ?? [];
        var shown = _presets.Where(p => p.Character == character).ToList();
        // 선택 값의 색 프리셋이 지금 의상의 것이면 그 줄, 아니면 답의 의상 원본 줄이 지금 줄(§3.4)
        var currentPreset = shown.FirstOrDefault(p => p.Id == _selectedPresetId && p.Outfit == config?.Outfit);
        var state = new ListState(enabled, config?.Outfit, currentPreset?.Id);
        var key = string.Join("|", character,
            string.Join(",", outfits),
            string.Join("\n", shown.Select(p => $"{p.Id}:{p.Outfit}:{p.Name}:{string.Join(",", PreviewColors(p))}")));
        if (key == _listKey)
        {
            if (state == _state) return;
            _state = state;
            foreach (var mark in _marks) mark(state);
            _timer.Drew("강조", _marks.Count, start);
            return;
        }
        _listKey = key;
        _state = state;

        _title.Text = character == "" ? "의상" : $"{character}의 의상";
        _rows.Clear();
        _marks.Clear();
        if (outfits.Count == 0)
        {
            _rows.Add(new VishamosListRow { Text = "의상이 없는 캐릭터입니다", IsHeader = true });   // §3.1a
        }
        else
        {
            foreach (var outfit in outfits)
            {
                AddOriginalRow(character, outfit);
                foreach (var p in shown.Where(p => p.Outfit == outfit)) AddPresetRow(p);
                // 의상마다 그 색 프리셋 줄 끝에 "+ 색 프리셋 추가"(그 의상용, §3.1). 연결과 관계없이 열 수 있다(§3.5)
                _rows.Add(new VishamosListRow
                {
                    Text = "+ 색 프리셋 추가", Tip = $"{outfit} 의상의 새 색 프리셋",
                    Add = () => ColorPresetEditRequested?.Invoke("", character, outfit),
                });
            }
        }
        foreach (var mark in _marks) mark(state);
        _show([.. _rows]);
        _timer.Drew("새로", _marks.Count, start);
    }

    /// <summary>줄의 강조와 ▶ 활성을 정하는 값. PresetId는 지금 줄인 색 프리셋(없으면 원본 줄, §3.4)</summary>
    sealed record ListState(bool Enabled, string? Outfit, string? PresetId);

    /// <summary>원본 줄: ☆, ▶, 의상 id, 흐린 글자 "원본"</summary>
    void AddOriginalRow(string character, string outfit)
    {
        var row = new VishamosListRow { Text = outfit, Note = "원본", Go = Go(() => OutfitChosen?.Invoke(outfit)) };
        row.UseStar(DeckSettings.Has(_deck.Outfits, character, outfit), () =>
        {
            var on = DeckSettings.Toggle(_deck.Outfits, character, outfit);
            FavoriteChanged?.Invoke();
            return on;
        });
        AddItemRow(row, s => s.PresetId == null && s.Outfit == outfit);
    }

    /// <summary>색 프리셋 줄(▶부터 들여 씀, ☆는 다른 줄과 세로로 맞춤): ☆, ▶, 몸 색 1·2 견본, 이름, ⚙️(편집 창, 연결과 관계없이 열림)</summary>
    void AddPresetRow(ColorPreset p)
    {
        var id = p.Id;
        var row = new VishamosListRow
        {
            Text = p.Name, IsIndented = true, Swatches = [.. PreviewColors(p).Select(Swatch)],
            Go = Go(() => ColorPresetChosen?.Invoke(id)),
            Edit = () => ColorPresetEditRequested?.Invoke(p.Id, p.Character, p.Outfit), Tip = "색 프리셋 편집",
        };
        row.UseStar(p.Favorite, () =>
        {
            // 편집 창의 저장이 목록의 객체를 새것으로 바꾸므로 누를 때 id로 찾는다
            if (_presets.FirstOrDefault(c => c.Id == id) is not { } target) return false;
            target.Favorite = !target.Favorite;
            FavoriteChanged?.Invoke();
            return target.Favorite;
        });
        AddItemRow(row, s => s.PresetId == id);
    }

    /// <summary>줄 견본에 쓸 값: 그 의상 색 항목 앞 2개(항목이 모자라거나 목록을 모르면 그만큼만, §3.1)</summary>
    IEnumerable<string?> PreviewColors(ColorPreset p) =>
        (_characters?.FirstOrDefault(c => c.Id == p.Character)?.ColorItemsOf(p.Outfit) ?? []).Take(2).Select(n => p.Colors.GetValueOrDefault(n));

    /// <summary>▶를 눌렀을 때 할 일에 시간 재기를 붙인다</summary>
    Action Go(Action click) => () =>
    {
        _timer.Asked();
        click();
    };

    /// <summary>줄을 넣고, 지금 줄(current)이면 배경을 바꾸고 ▶를 끄는 일을 _marks에 넣는다</summary>
    void AddItemRow(VishamosListRow row, Func<ListState, bool> current)
    {
        _marks.Add(s =>
        {
            row.IsCurrent = current(s);
            row.CanGo = s.Enabled && !current(s);
        });
        _rows.Add(row);
    }

    /// <summary>색 견본. 값이 없거나 형식이 틀리면 테두리만 있는 빈 칸("원래대로")</summary>
    static string Swatch(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) ? hex : "Transparent";

    void UpdateView()
    {
        // §3.5: 연결이 없으면 모두 비활성, 답을 받기 전이면 ⟳만
        UpdateList(_config, IsConnected && _config != null && _characters != null);
        _refresh.Enabled = IsConnected;
    }
}
