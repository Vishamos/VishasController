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
    static readonly Color CurrentBack = Color.FromArgb(214, 232, 252);   // 지금 줄 배경(캐릭터 탭과 같은 색)
    const int SquareSize = 28;
    const int SwatchSize = 16;
    const int Indent = 24;   // 색 프리셋 줄을 들여 쓰는 폭
    readonly TableLayoutPanel _list = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(9, 3, 9, 3) };
    readonly Font _rowFont = new(FontFamily.GenericMonospace, Control.DefaultFont.SizeInPoints);
    readonly Font _iconFont = new(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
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
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = _iconFont, Enabled = false, Anchor = AnchorStyles.Right };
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

        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(6) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(top);
        root.Controls.Add(_list);
        Controls.Add(root);

        VisibleChanged += (_, _) => { if (Visible) Reload(); };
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
        _list.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        _list.RowStyles.Clear();
        _marks.Clear();
        if (outfits.Count == 0)
        {
            _list.Controls.Add(new Label { Text = "의상이 없는 캐릭터입니다", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });   // §3.1a
        }
        else
        {
            foreach (var outfit in outfits)
            {
                AddOriginalRow(character, outfit);
                foreach (var p in shown.Where(p => p.Outfit == outfit)) AddPresetRow(p);
                // 의상마다 그 색 프리셋 줄 끝에 "+ 색 프리셋 추가"(그 의상용, §3.1). 연결과 관계없이 열 수 있다(§3.5)
                var addOutfit = outfit;
                var add = new Button { Text = "+ 색 프리셋 추가", AutoSize = true, Margin = new Padding(Indent + (SquareSize + 6) * 2, 3, 3, 6) };
                new ToolTip().SetToolTip(add, $"{addOutfit} 의상의 새 색 프리셋");
                add.Click += (_, _) => ColorPresetEditRequested?.Invoke("", character, addOutfit);
                _list.Controls.Add(add);
            }
        }
        foreach (var mark in _marks) mark(state);
        _list.ResumeLayout();
        _timer.Drew("새로", _marks.Count, start);
    }

    /// <summary>줄의 강조와 ▶ 활성을 정하는 값. PresetId는 지금 줄인 색 프리셋(없으면 원본 줄, §3.4)</summary>
    sealed record ListState(bool Enabled, string? Outfit, string? PresetId);

    /// <summary>원본 줄: ☆, ▶, 의상 id, 흐린 글자 "원본"</summary>
    void AddOriginalRow(string character, string outfit)
    {
        var row = NewRow(0);
        row.Controls.Add(FavoriteButton.Create(DeckSettings.Has(_deck.Outfits, character, outfit), () =>
        {
            var on = DeckSettings.Toggle(_deck.Outfits, character, outfit);
            FavoriteChanged?.Invoke();
            return on;
        }), 0, 0);
        row.Controls.Add(NewGo(row, s => s.PresetId == null && s.Outfit == outfit, () => OutfitChosen?.Invoke(outfit)), 1, 0);
        var text = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        text.Controls.Add(new Label { Text = outfit, Font = _rowFont, UseMnemonic = false, AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        text.Controls.Add(new Label { Text = "원본", ForeColor = SystemColors.GrayText, AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        row.Controls.Add(text, 2, 0);
        _list.Controls.Add(row);
    }

    /// <summary>색 프리셋 줄(▶부터 들여 씀, ☆는 다른 줄과 세로로 맞춤): ☆, ▶, 몸 색 1·2 견본, 이름, ⚙️(편집 창, 연결과 관계없이 열림)</summary>
    void AddPresetRow(ColorPreset p)
    {
        var row = NewRow(Indent);
        var id = p.Id;
        row.Controls.Add(FavoriteButton.Create(p.Favorite, () =>
        {
            // 편집 창의 저장이 목록의 객체를 새것으로 바꾸므로 누를 때 id로 찾는다
            if (_presets.FirstOrDefault(c => c.Id == id) is not { } target) return false;
            target.Favorite = !target.Favorite;
            FavoriteChanged?.Invoke();
            return target.Favorite;
        }), 0, 0);
        var go = NewGo(row, s => s.PresetId == id, () => ColorPresetChosen?.Invoke(id));
        go.Margin = new Padding(Indent + 3, 3, 3, 3);
        row.Controls.Add(go, 1, 0);
        var text = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        foreach (var hex in PreviewColors(p)) text.Controls.Add(Swatch(hex));
        text.Controls.Add(new Label { Text = p.Name, Font = _rowFont, UseMnemonic = false, AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        row.Controls.Add(text, 2, 0);
        var edit = new Button { Text = ModuleRow.SettingsGlyph, Font = _iconFont, Size = new Size(SquareSize, SquareSize) };
        new ToolTip().SetToolTip(edit, "색 프리셋 편집");
        edit.Click += (_, _) => ColorPresetEditRequested?.Invoke(p.Id, p.Character, p.Outfit);
        row.Controls.Add(edit, 3, 0);
        _list.Controls.Add(row);
    }

    /// <summary>줄 견본에 쓸 값: 그 의상 색 항목 앞 2개(항목이 모자라거나 목록을 모르면 그만큼만, §3.1)</summary>
    IEnumerable<string?> PreviewColors(ColorPreset p) =>
        (_characters?.FirstOrDefault(c => c.Id == p.Character)?.ColorItemsOf(p.Outfit) ?? []).Take(2).Select(n => p.Colors.GetValueOrDefault(n));

    static TableLayoutPanel NewRow(int indent)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));   // ☆(들여 쓰지 않음)
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6 + indent));   // ▶
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return row;
    }

    /// <summary>줄의 ▶. 지금 줄(current)이면 배경을 바꾸고 ▶를 끄는 일도 _marks에 넣는다</summary>
    Button NewGo(TableLayoutPanel row, Func<ListState, bool> current, Action click)
    {
        var go = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize) };
        go.Click += (_, _) =>
        {
            _timer.Asked();
            click();
        };
        _marks.Add(s =>
        {
            row.BackColor = current(s) ? CurrentBack : Color.Transparent;
            go.Enabled = s.Enabled && !current(s);
        });
        return go;
    }

    /// <summary>색 견본. 값이 없거나 형식이 틀리면 테두리만 있는 빈 칸("원래대로")</summary>
    static Panel Swatch(string? hex)
    {
        var swatch = new Panel { Size = new Size(SwatchSize, SwatchSize), Margin = new Padding(3, 8, 3, 3), BorderStyle = BorderStyle.FixedSingle };
        if (hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            swatch.BackColor = Color.FromArgb(255, Color.FromArgb(rgb));
        return swatch;
    }

    void UpdateView()
    {
        // §3.5: 연결이 없으면 모두 비활성, 답을 받기 전이면 ⟳만
        UpdateList(_config, IsConnected && _config != null && _characters != null);
        _refresh.Enabled = IsConnected;
    }
}
