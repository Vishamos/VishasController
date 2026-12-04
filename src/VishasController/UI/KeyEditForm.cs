using VishasController.Net;

namespace VishasController.UI;

/// <summary>키 편집 창의 감지 칸 목록 한 묶음(명세 11 §2.8). Values는 그 묶음 항목의 보낼 값</summary>
public sealed record DetectGroupChoice(string Name, IReadOnlyList<string> Values);

/// <summary>
/// 키 편집 창(모달, 명세 11 §2): 동작 키·구성 키·이동 키 세 탭. 키는 눌러서 받고(Windows 가상 키 코드),
/// 레이어·상태·구성·감지 묶음은 목록에서 고르거나 직접 입력한다. 저장은 send(config.set의 data JSON)로 넘기고, 보냈으면 닫는다.
/// </summary>
public sealed class KeyEditForm : Form
{
    const string NoneText = "(없음)";       // 보낼 값·이전 값 null
    const string UnusedText = "(안 씀)";    // 이전 값: from 키를 넣지 않음
    const int NoCode = -1;                  // 아직 키를 받지 않은 줄

    readonly string _character;
    readonly string? _game;
    readonly IReadOnlyList<DetectGroupChoice> _groups;
    readonly string[] _layers;
    readonly IReadOnlyList<VishamosCharacterSet> _sets;
    readonly Func<VishamosConfig?> _current;
    readonly Func<string, bool> _send;
    readonly EntryTable _action;
    readonly EntryTable _setKeys;
    readonly Dictionary<string, (List<int> Codes, TextBox Text)> _move = new();
    readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    readonly Label _message = new() { AutoSize = true, ForeColor = Color.Firebrick, Dock = DockStyle.Fill, Margin = new Padding(6, 8, 3, 3) };
    string _initialJson = "";
    bool _saved;

    // 키 받기 상태(§2.7). 다음에 누른 키 하나를 onKey로 넘기고 끝난다
    Action<int>? _onKey;
    Action? _onEnd;

    /// <param name="character">창을 열 때의 캐릭터(§2.2)</param>
    /// <param name="game">창을 열 때의 게임. null이면 캐릭터별</param>
    /// <param name="info">캐릭터 목록의 그 캐릭터. 목록을 못 받았으면 null(레이어·상태·구성은 직접 입력만)</param>
    /// <param name="groups">지금 적용한 프리셋의 감시 장면 감지 묶음. 없으면 빈 목록</param>
    /// <param name="current">저장 직전의 마지막 config.get 답(§2.12). 연결이 없으면 null</param>
    /// <param name="send">config.set의 data를 보내고 보냈으면 true. 연결이 없어 못 보내면 false</param>
    public KeyEditForm(string character, string? game, KeyLists lists, VishamosCharacter? info, IReadOnlyList<DetectGroupChoice> groups,
        Func<VishamosConfig?> current, Func<string, bool> send)
    {
        _character = character;
        _game = game;
        _groups = groups;
        _sets = info?.Sets ?? [];
        _layers = _sets.SelectMany(s => s.Actions).Select(a => a.Layer).Distinct().ToArray();
        _current = current;
        _send = send;

        Text = $"키 편집 — {character} / {game ?? "캐릭터별"}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        ShowInTaskbar = false;
        ClientSize = new Size(820, 440);

        _action = new EntryTable(this, isAction: true);
        _setKeys = new EntryTable(this, isAction: false);
        foreach (var e in lists.Action) _action.Add(e);
        foreach (var e in lists.Set) _setKeys.Add(e);
        _action.ClearSelection();
        _setKeys.ClearSelection();

        _tabs.TabPages.Add(Page("동작 키", _action));
        _tabs.TabPages.Add(Page("구성 키", _setKeys));
        _tabs.TabPages.Add(Page("이동 키", BuildMovePage(lists)));
        _tabs.SelectedIndexChanged += (_, _) => EndCapture();

        var save = new Button { Text = "저장", AutoSize = true };
        save.Click += (_, _) => Save();
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(3) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_message, 0, 0);
        bottom.Controls.Add(buttons, 1, 0);
        Controls.Add(_tabs);
        Controls.Add(bottom);
        CancelButton = cancel;

        _initialJson = BuildLists().ToJson();
        MouseDown += (_, _) => EndCapture();   // 다른 곳을 누르면 받기를 취소(§2.7)
        FormClosing += (_, e) =>
        {
            if (_saved || !IsDirty) return;
            // 저장하지 않고 닫을지 묻는다(§2.13)
            if (MessageBox.Show(this, "저장하지 않고 닫을까요?", "키 편집", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                e.Cancel = true;
        };
    }

    bool IsDirty => BuildLists().ToJson() != _initialJson;

    static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { UseVisualStyleBackColor = true };
        content.Dock = DockStyle.Fill;
        page.Controls.Add(content);
        return page;
    }

    // ── 이동 키(§2.6) ───────────────────────────────────────

    Control BuildMovePage(KeyLists lists)
    {
        var table = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Padding = new Padding(9) };
        var names = new Dictionary<string, string> { ["forward"] = "앞", ["back"] = "뒤", ["left"] = "왼쪽", ["right"] = "오른쪽" };
        foreach (var dir in KeyLists.Directions)
        {
            var codes = new List<int>(lists.Move[dir]);
            var text = new TextBox { ReadOnly = true, Width = 420, Margin = new Padding(3, 5, 3, 3) };
            var add = new Button { Text = "+", AutoSize = true };
            var clear = new Button { Text = "×", AutoSize = true };
            _move[dir] = (codes, text);
            RefreshMoveText(dir);
            add.Click += (_, _) =>
            {
                BeginCapture(code => { if (!codes.Contains(code)) codes.Add(code); }, () => { add.Text = "+"; RefreshMoveText(dir); });
                add.Text = "키를 누르세요";
            };
            add.LostFocus += (_, _) => EndCapture();
            clear.Click += (_, _) => { codes.Clear(); RefreshMoveText(dir); };
            table.Controls.Add(new Label { Text = names[dir], AutoSize = true, Margin = new Padding(3, 8, 9, 3) });
            table.Controls.Add(text);
            table.Controls.Add(add);
            table.Controls.Add(clear);
        }
        var panel = new Panel { AutoScroll = true };
        panel.Controls.Add(table);
        panel.MouseDown += (_, _) => EndCapture();
        return panel;
    }

    void RefreshMoveText(string dir)
    {
        var (codes, text) = _move[dir];
        text.Text = string.Join(", ", codes.Select(KeyName));
    }

    // ── 키 받기 ─────────────────────────────────────────────

    /// <summary>키 이름. 이름이 없는 값은 숫자(§2.7)</summary>
    static string KeyName(int code) => Enum.IsDefined(typeof(Keys), code) ? ((Keys)code).ToString() : code.ToString();

    void BeginCapture(Action<int> onKey, Action onEnd)
    {
        EndCapture();
        _onKey = onKey;
        _onEnd = onEnd;
    }

    void EndCapture()
    {
        var end = _onEnd;
        _onKey = null;
        _onEnd = null;
        end?.Invoke();
    }

    /// <summary>받기 상태에서는 Tab·Enter·Esc·Shift도 창 단축키로 쓰지 않고 키로 받는다(§2.7)</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_onKey is not { } onKey) return base.ProcessCmdKey(ref msg, keyData);
        var code = (int)(keyData & Keys.KeyCode);
        var end = _onEnd;
        _onKey = null;
        _onEnd = null;
        if (code is >= 0 and <= 255) onKey(code);
        end?.Invoke();   // 받은 값을 넣은 뒤에 칸 글자를 되돌린다
        return true;
    }

    // ── 저장(§2.11, §2.12) ──────────────────────────────────

    KeyLists BuildLists()
    {
        var lists = new KeyLists();
        lists.Action.AddRange(_action.Entries());
        lists.Set.AddRange(_setKeys.Entries());
        foreach (var dir in KeyLists.Directions) lists.Move[dir].AddRange(_move[dir].Codes);
        return lists;
    }

    void Save()
    {
        EndCapture();
        _message.Text = "";
        foreach (var (title, table, index) in new[] { ("동작 키", _action, 0), ("구성 키", _setKeys, 1) })
        {
            var rows = table.Rows.ToList();
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Missing() is not { } missing) continue;
                _tabs.SelectedIndex = index;
                table.SelectRow(rows[i]);
                _message.Text = $"{title} {i + 1}번 줄: {missing} 넣으세요";
                return;
            }
        }

        var current = _current();
        if (current != null && (current.Character != _character || (current.GamePresent ? current.Game : null) != _game))
        {
            MessageBox.Show(this, "Vishamos 캐릭터·게임이 바뀌어 저장하지 않았습니다. 창을 다시 여세요", "키 편집", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!_send(BuildLists().ToJson()))
        {
            MessageBox.Show(this, "Vishamos가 연결돼 있지 않아 저장하지 못했습니다", "키 편집", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _saved = true;
        DialogResult = DialogResult.OK;
    }

    // ── 목록 칸 ─────────────────────────────────────────────

    IEnumerable<string> StatesOf(string layer) =>
        _sets.SelectMany(s => s.Actions).Where(a => a.Layer == layer).Select(a => a.State).Distinct();

    string SetText(int set) => _sets.FirstOrDefault(s => s.Set == set) is { } s ? $"{s.Set} {s.Name}".TrimEnd() : set.ToString();

    // ── 동작 키·구성 키 표 ──────────────────────────────────

    /// <summary>줄 목록과 아래의 [+] [−]. 줄을 누르면 그 줄이 선택된다(§2.4)</summary>
    sealed class EntryTable : Panel
    {
        static readonly string[] ActionHeads = ["입력", "키 / 묶음", "보낼 값", "이전 값", "레이어", "상태", "방식"];
        static readonly string[] SetHeads = ["입력", "키 / 묶음", "보낼 값", "이전 값", "구성"];
        static readonly int[] ActionWidths = [70, 120, 110, 110, 110, 110, 70];
        static readonly int[] SetWidths = [70, 120, 110, 110, 230];

        readonly KeyEditForm _form;
        readonly bool _isAction;
        readonly FlowLayoutPanel _list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        EntryRow? _selected;

        public EntryTable(KeyEditForm form, bool isAction)
        {
            _form = form;
            _isAction = isAction;
            var widths = isAction ? ActionWidths : SetWidths;
            var head = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = widths.Length, Padding = new Padding(3, 3, 0, 0) };
            for (var i = 0; i < widths.Length; i++)
            {
                head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, widths[i] + 4));
                head.Controls.Add(new Label { Text = (isAction ? ActionHeads : SetHeads)[i], AutoSize = true, Margin = new Padding(2, 0, 2, 3) });
            }
            var add = new Button { Text = "+", AutoSize = true };
            add.Click += (_, _) =>
            {
                var row = AddRow(new KeyEntry { Code = NoCode });
                SelectRow(row);
                _list.ScrollControlIntoView(row);
            };
            var remove = new Button { Text = "−", AutoSize = true };
            remove.Click += (_, _) =>
            {
                if (_selected == null) return;
                _list.Controls.Remove(_selected);
                _selected.Dispose();
                _selected = null;
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            buttons.Controls.Add(add);
            buttons.Controls.Add(remove);
            Controls.Add(_list);
            Controls.Add(head);
            Controls.Add(buttons);
            _list.MouseDown += (_, _) => _form.EndCapture();
        }

        public IEnumerable<EntryRow> Rows => _list.Controls.OfType<EntryRow>();

        public IEnumerable<KeyEntry> Entries() => Rows.Select(r => r.ToEntry());

        public void Add(KeyEntry entry) => AddRow(entry);

        EntryRow AddRow(KeyEntry entry)
        {
            var row = new EntryRow(_form, _isAction, entry, this);
            _list.Controls.Add(row);
            return row;
        }

        public void SelectRow(EntryRow row)
        {
            if (_selected == row) return;
            _selected?.ResetBackColor();
            _selected = row;
            row.BackColor = Color.FromArgb(214, 232, 255);
        }

        public void ClearSelection()
        {
            _selected?.ResetBackColor();
            _selected = null;
        }
    }

    /// <summary>표의 한 줄(항목 하나). 입력 종류에 따라 키 받기 칸·마우스 목록·감지 묶음 칸 중 하나만 보인다(§2.7)</summary>
    sealed class EntryRow : TableLayoutPanel
    {
        readonly KeyEditForm _form;
        readonly bool _isAction;
        readonly ComboBox _input = Combo(ComboBoxStyle.DropDownList, 70);
        readonly Button _key = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
        readonly ComboBox _mouse = Combo(ComboBoxStyle.DropDownList, 120);
        readonly ComboBox _group = Combo(ComboBoxStyle.DropDown, 120);
        readonly ComboBox _value = Combo(ComboBoxStyle.DropDown, 110);
        readonly ComboBox _from = Combo(ComboBoxStyle.DropDown, 110);
        readonly ComboBox _layer = Combo(ComboBoxStyle.DropDown, 110);
        readonly ComboBox _state = Combo(ComboBoxStyle.DropDown, 110);
        readonly ComboBox _type = Combo(ComboBoxStyle.DropDownList, 70);
        readonly ComboBox _set = Combo(ComboBoxStyle.DropDown, 230);
        int _code = NoCode;

        public EntryRow(KeyEditForm form, bool isAction, KeyEntry e, EntryTable table)
        {
            _form = form;
            _isAction = isAction;
            AutoSize = true;
            ColumnCount = isAction ? 7 : 5;
            Margin = new Padding(0);
            Padding = new Padding(1);

            _input.Items.AddRange(["키", "마우스", "감지"]);
            _mouse.Items.AddRange(Enumerable.Range(1, 5).Select(n => (object)$"마우스 {n}").ToArray());
            _group.Items.AddRange(form._groups.Select(g => (object)g.Name).ToArray());
            _layer.Items.AddRange(form._layers);
            _type.Items.AddRange(["once", "hold"]);
            _set.Items.AddRange(form._sets.Select(s => (object)form.SetText(s.Set)).ToArray());

            var slot = new Panel { Size = new Size(120, _group.Height), Margin = new Padding(2) };
            _key.Height = _group.Height;
            slot.Controls.Add(_key);
            slot.Controls.Add(_mouse);
            slot.Controls.Add(_group);
            _mouse.Dock = _group.Dock = DockStyle.Fill;

            var cells = new List<Control> { _input, slot, _value, _from };
            if (isAction) cells.AddRange([_layer, _state, _type]);
            else cells.Add(_set);
            foreach (var c in cells) Controls.Add(c);

            // 값 채우기
            _input.SelectedIndex = e.Input switch { KeyEntry.InputMouse => 1, KeyEntry.InputDetect => 2, _ => 0 };
            _code = e.Input == KeyEntry.InputKey ? e.Code : NoCode;
            _mouse.SelectedIndex = e.Input == KeyEntry.InputMouse && e.Code is >= 1 and <= 5 ? e.Code - 1 : 0;
            _group.Text = e.Group;
            _value.Text = e.Value ?? NoneText;
            _from.Text = e.HasFrom ? e.From ?? NoneText : UnusedText;
            _layer.Text = e.Layer;
            _state.Text = e.State;
            _type.SelectedItem = e.Type == "hold" ? "hold" : "once";
            _set.Text = form.SetText(e.Set);

            RefreshGroupValues();
            RefreshStates();
            UpdateInput();
            UpdateKeyText();

            _input.SelectedIndexChanged += (_, _) => UpdateInput();
            _group.TextChanged += (_, _) => RefreshGroupValues();
            _layer.TextChanged += (_, _) => RefreshStates();
            _key.Click += (_, _) =>
            {
                _form.BeginCapture(code => _code = code, UpdateKeyText);
                _key.Text = "키를 누르세요";
            };
            _key.LostFocus += (_, _) => _form.EndCapture();

            // 줄 안의 어느 칸을 눌러도 그 줄이 선택된다
            foreach (var c in cells.Concat([_key, _mouse, _group]))
            {
                c.Enter += (_, _) => table.SelectRow(this);
                c.MouseDown += (_, _) => table.SelectRow(this);
            }
        }

        static ComboBox Combo(ComboBoxStyle style, int width) =>
            new() { DropDownStyle = style, Width = width, Margin = new Padding(2) };

        void UpdateKeyText() => _key.Text = _code == NoCode ? "(눌러서 입력)" : KeyName(_code);

        void UpdateInput()
        {
            var kind = _input.SelectedIndex;
            _key.Visible = kind == 0;
            _mouse.Visible = kind == 1;
            _group.Visible = kind == 2;
            _value.Enabled = _from.Enabled = kind == 2;
        }

        /// <summary>고른 묶음의 보낼 값 목록으로 바꾼다. 입력한 글자는 유지한다(§2.8)</summary>
        void RefreshGroupValues()
        {
            var values = _form._groups.FirstOrDefault(g => g.Name == _group.Text.Trim())?.Values ?? [];
            var value = _value.Text;
            var from = _from.Text;
            _value.Items.Clear();
            _value.Items.Add(NoneText);
            _value.Items.AddRange(values.Cast<object>().ToArray());
            _from.Items.Clear();
            _from.Items.Add(UnusedText);
            _from.Items.Add(NoneText);
            _from.Items.AddRange(values.Cast<object>().ToArray());
            _value.Text = value;
            _from.Text = from;
        }

        /// <summary>고른 레이어의 상태 목록으로 바꾼다. 입력한 글자는 유지한다(§2.10)</summary>
        void RefreshStates()
        {
            var state = _state.Text;
            _state.Items.Clear();
            _state.Items.AddRange(_form.StatesOf(_layer.Text.Trim()).Cast<object>().ToArray());
            _state.Text = state;
        }

        /// <summary>빠진 칸 이름과 조사(예: "키를"). 없으면 null(§2.11)</summary>
        public string? Missing()
        {
            switch (_input.SelectedIndex)
            {
                case 0 when _code == NoCode: return "키를";
                case 2 when _group.Text.Trim() == "": return "묶음 이름을";
                case 2 when _value.Text.Trim() == "": return "보낼 값을";
            }
            if (_isAction)
            {
                if (_layer.Text.Trim() == "") return "레이어를";
                if (_state.Text.Trim() == "") return "상태를";
            }
            else if (SetNumber() == null) return "구성 번호를";
            return null;
        }

        /// <summary>구성 칸의 번호. 목록 항목이면 그 번호, 아니면 0 이상 정수. 아니면 null</summary>
        int? SetNumber()
        {
            var text = _set.Text.Trim();
            if (_form._sets.FirstOrDefault(s => _form.SetText(s.Set) == text) is { } s) return s.Set;
            return int.TryParse(text, out var n) && n >= 0 ? n : null;
        }

        public KeyEntry ToEntry()
        {
            var e = new KeyEntry { Input = _input.SelectedIndex switch { 1 => KeyEntry.InputMouse, 2 => KeyEntry.InputDetect, _ => KeyEntry.InputKey } };
            switch (_input.SelectedIndex)
            {
                case 0: e.Code = _code; break;
                case 1: e.Code = _mouse.SelectedIndex + 1; break;
                default:
                    e.Group = _group.Text.Trim();
                    var value = _value.Text.Trim();
                    e.Value = value == NoneText ? null : value;
                    var from = _from.Text.Trim();
                    e.HasFrom = from != "" && from != UnusedText;
                    e.From = e.HasFrom && from != NoneText ? from : null;
                    break;
            }
            if (_isAction)
            {
                e.Layer = _layer.Text.Trim();
                e.State = _state.Text.Trim();
                e.Type = _type.SelectedItem as string ?? "once";
            }
            else e.Set = SetNumber() ?? 0;
            return e;
        }
    }
}
