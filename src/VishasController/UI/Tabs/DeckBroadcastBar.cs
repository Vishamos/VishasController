using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 덱 맨 위의 방송 줄(명세 16 §6): 마이크 음소거, 제목, 종류, 적용. 게임 검색칸과 결과 목록은 "게임"을 골랐을 때만 펼친다.
/// 동작은 명세 14 §2·§3.7이고, 값은 BroadcastControl·ObsMicControl이 갖는다. 이 화면은 SetBroadcast·SetMic으로 받아 그리기만 한다.
/// </summary>
public sealed class DeckBroadcastBar : TableLayoutPanel
{
    const string FallbackKey = "fallback";   // 검색 목록 맨 끝 "종합 게임" 줄의 표시

    readonly CheckBox _mute = new() { Text = "마이크 음소거", Appearance = Appearance.Button, AutoSize = true, Enabled = false };
    readonly Label _micState = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly HalfWidthTextBox _title = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "제목(비우면 바꾸지 않음)" };
    readonly CheckBox _talk = new() { Text = "대화", Appearance = Appearance.Button, AutoSize = true };
    readonly CheckBox _art = new() { Text = "그림", Appearance = Appearance.Button, AutoSize = true };
    readonly CheckBox _game = new() { Text = "게임", Appearance = Appearance.Button, AutoSize = true };
    readonly Button _apply = new() { Text = "적용", AutoSize = true, Enabled = false };
    readonly Label _applyResult = new() { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3), Visible = false };
    readonly Label _hint = new() { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, ForeColor = SystemColors.GrayText, Margin = new Padding(3), Visible = false,
        Text = "대화·그림은 카테고리를 지정해야 켜집니다. 게임을 눌러 검색한 뒤 결과를 오른쪽 클릭하세요." };
    readonly TableLayoutPanel _gameRow = NewRow(2, 0);
    readonly HalfWidthTextBox _query = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "게임 이름" };
    readonly Button _search = new() { Text = "검색", AutoSize = true, Enabled = false };
    readonly ListView _results = new()
    {
        Height = 110, Anchor = AnchorStyles.Left | AnchorStyles.Right, View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, Visible = false,
    };
    readonly ContextMenuStrip _menu = new();

    bool _muted;
    bool _updating;   // 코드가 목록을 채우는 동안 선택 이벤트를 무시한다
    BroadcastControl? _info;
    BroadcastKind _kind;
    BroadcastCategory? _menuTarget;   // 오른쪽 클릭한 검색 결과
    IReadOnlyList<BroadcastCategory>? _shownItems;   // 목록에 그려 둔 것(바뀐 때만 다시 그린다)
    string _shownText = "";
    BroadcastCategory? _shownFallback;

    /// <summary>"마이크 음소거"를 눌렀을 때</summary>
    public event Action? MicToggleRequested;

    /// <summary>카테고리 "검색"(Enter 포함)을 눌렀을 때(검색어)</summary>
    public event Action<string>? SearchRequested;

    /// <summary>"적용"을 눌렀을 때(제목, 종류, 게임일 때 목록에서 고른 카테고리)</summary>
    public event Action<string, BroadcastKind, BroadcastCategory?>? ApplyRequested;

    /// <summary>검색 결과를 오른쪽 클릭해 지정했을 때(Game = 종합 게임)</summary>
    public event Action<BroadcastKind, BroadcastCategory>? CategoryAssigned;

    public DeckBroadcastBar()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        BorderStyle = BorderStyle.FixedSingle;
        Padding = new Padding(3);

        // 제목 칸만 남는 폭을 쓴다
        var main = NewRow(8, 3);
        var titleLabel = new Label { Text = "제목", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 0, 0, 0) };
        Control[] cells = [_mute, _micState, titleLabel, _title, _talk, _art, _game, _apply];
        for (var i = 0; i < cells.Length; i++) main.Controls.Add(cells[i], i, 0);
        _gameRow.Controls.Add(_query, 0, 0);
        _gameRow.Controls.Add(_search, 1, 0);
        _gameRow.Visible = false;
        Control[] rows = [main, _applyResult, _hint, _gameRow, _results];
        foreach (var row in rows)
        {
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(row);
        }

        _results.Columns.Add("", 400);
        _results.Resize += (_, _) => _results.Columns[0].Width = Math.Max(50, _results.ClientSize.Width - 4);
        foreach (var (text, kind) in new[] { ("대화로 지정", BroadcastKind.Talk), ("그림으로 지정", BroadcastKind.Art), ("종합 게임으로 지정", BroadcastKind.Game) })
            _menu.Items.Add(text, null, (_, _) => { if (_menuTarget != null) CategoryAssigned?.Invoke(kind, _menuTarget); });

        // 눌러도 모양은 OBS 이벤트가 올 때까지 그대로 둔다(명세 14 §3.7)
        _mute.Click += (_, _) =>
        {
            _mute.Checked = _muted;
            MicToggleRequested?.Invoke();
        };
        _talk.Click += (_, _) => OnKindClick(BroadcastKind.Talk, _talk);
        _art.Click += (_, _) => OnKindClick(BroadcastKind.Art, _art);
        _game.Click += (_, _) => OnKindClick(BroadcastKind.Game, _game);
        _title.TextChanged += (_, _) => UpdateEnabled();
        _query.TextChanged += (_, _) => UpdateEnabled();
        _query.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (_search.Enabled) RequestSearch();
        };
        _search.Click += (_, _) => RequestSearch();
        _results.SelectedIndexChanged += (_, _) =>
        {
            if (_updating) return;
            if (_results.SelectedItems.Count > 0 && _results.SelectedItems[0].Tag == null) _results.SelectedItems[0].Selected = false;   // 글자 줄·비어 있는 종합 게임은 고를 수 없다
            UpdateEnabled();
        };
        _results.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var item = _results.GetItemAt(e.X, e.Y);
            if (item?.Tag is not BroadcastCategory c || item.Name == FallbackKey) return;   // 검색 결과 줄만 지정할 수 있다(명세 14 §2.4b)
            item.Selected = true;
            _menuTarget = c;
            _menu.Show(_results, e.Location);
        };
        _apply.Click += (_, _) =>
        {
            if (_info == null || !_apply.Enabled) return;
            ApplyRequested?.Invoke(_title.Text, _kind, SelectedGame);
        };
        SetMic(MicState.Unknown);
    }

    // 한 줄짜리 표. stretch 열만 남는 폭을 쓰고 나머지는 내용만큼이다
    static TableLayoutPanel NewRow(int columns, int stretch)
    {
        var row = new TableLayoutPanel { ColumnCount = columns, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        for (var i = 0; i < columns; i++) row.ColumnStyles.Add(i == stretch ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        return row;
    }

    /// <summary>마이크 상태를 음소거 버튼과 글자에 맞춘다</summary>
    public void SetMic(MicState state)
    {
        _muted = state == MicState.Off;
        _mute.Checked = _muted;
        _mute.Enabled = state != MicState.Unknown;
        _micState.Text = ObsBroadcastPage.MicText(state);
    }

    /// <summary>검색 결과·결과 줄·단추 상태를 BroadcastControl의 지금 값에 맞춘다(명세 14 §2)</summary>
    public void SetBroadcast(BroadcastControl info)
    {
        _info = info;
        _applyResult.Text = info.ApplyText;
        _applyResult.Visible = info.ApplyText.Length > 0;
        _hint.Visible = info.TalkCategory == null || info.ArtCategory == null;
        RebuildResults(info);
        UpdateEnabled();
    }

    BroadcastCategory? SelectedGame =>
        _results.SelectedItems.Count > 0 ? _results.SelectedItems[0].Tag as BroadcastCategory : null;

    void OnKindClick(BroadcastKind kind, CheckBox box)
    {
        _kind = box.Checked ? kind : BroadcastKind.None;   // 누른 것을 다시 누르면 고르지 않음으로 돌아간다
        _talk.Checked = _kind == BroadcastKind.Talk;
        _art.Checked = _kind == BroadcastKind.Art;
        _game.Checked = _kind == BroadcastKind.Game;
        _gameRow.Visible = _results.Visible = _kind == BroadcastKind.Game;
        UpdateEnabled();
    }

    void RequestSearch() => SearchRequested?.Invoke(_query.Text);

    void UpdateEnabled()
    {
        if (_info == null) return;
        var registered = _info.Registered;
        _talk.Enabled = _info.TalkCategory != null;
        _art.Enabled = _info.ArtCategory != null;
        _search.Enabled = registered && !_info.SearchPending && _query.Text.Trim().Length > 0;
        var category = _kind switch
        {
            BroadcastKind.Talk => _info.TalkCategory,
            BroadcastKind.Art => _info.ArtCategory,
            BroadcastKind.Game => SelectedGame,
            _ => null,
        };
        // 종류를 골랐는데 카테고리가 없으면(게임인데 목록에서 안 고름) 적용하지 않는다. 제목만 바꾸려면 종류를 다시 눌러 끈다
        var kindReady = _kind == BroadcastKind.None || category != null;
        _apply.Enabled = registered && !_info.ApplyPending && kindReady && (_title.Text.Trim().Length > 0 || category != null);
    }

    // 검색 결과 목록: 결과 줄들, 끝에 "종합 게임". 값이 바뀐 때만 다시 그리고, 고른 줄은 id로 이어 간다
    void RebuildResults(BroadcastControl info)
    {
        var fallback = info.GameFallbackCategory;
        if (ReferenceEquals(info.SearchItems, _shownItems) && info.SearchText == _shownText && fallback == _shownFallback) return;
        _shownItems = info.SearchItems;
        _shownText = info.SearchText;
        _shownFallback = fallback;
        var selectedId = SelectedGame?.Id;
        _updating = true;
        try
        {
            _results.BeginUpdate();
            _results.Items.Clear();
            if (info.SearchText.Length > 0)
                _results.Items.Add(new ListViewItem(info.SearchText) { ForeColor = SystemColors.GrayText });   // Tag 없음 = 고를 수 없는 줄
            foreach (var c in info.SearchItems)
                _results.Items.Add(new ListViewItem(c.Name) { Tag = c, Selected = c.Id == selectedId });
            var last = new ListViewItem("종합 게임") { Name = FallbackKey, Tag = fallback };
            if (fallback == null)
            {
                last.ForeColor = SystemColors.GrayText;
                last.ToolTipText = "카테고리를 먼저 지정하세요. 검색 결과를 오른쪽 클릭 > 종합 게임으로 지정";
            }
            else last.Selected = fallback.Id == selectedId && info.SearchItems.All(c => c.Id != selectedId);
            _results.Items.Add(last);
            _results.EndUpdate();
        }
        finally { _updating = false; }
    }
}
