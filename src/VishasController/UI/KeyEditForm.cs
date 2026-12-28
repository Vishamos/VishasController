using System.Text.Json;
using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 키 편집 창(모달, 명세 11 §2): 프리셋에 저장된 키를 표 하나로 편집한다. 한 줄 = 입력 하나와 할 일 하나(이동·동작·무기).
/// 애니메이터면 표 위의 탭으로 공통 키와 상태별 값·키를 나눠 고친다(§2.28, KeyEditForm.States.cs).
/// 내용은 목록에서 고르기만 한다. 저장은 save 콜백(프리셋에 넣고 settings.json에 저장, 성공이면 true)에 넘기고, 성공하면 닫는다.
/// </summary>
public sealed partial class KeyEditForm : Form
{
    const int NoCode = -1;   // 아직 키를 받지 않은 줄
    static readonly int[] Widths = [20, 131, 130, 76, 230, 110, 116];
    static readonly string[] Heads = ["", "입력", "키", "할 일", "내용", "방식 / 포즈", "무기 조건"];
    static readonly string[] DoNames = ["이동", "동작", "무기", "무기 기능"];
    static readonly string[] DoValues = [PresetKey.DoMove, PresetKey.DoAction, PresetKey.DoWeapon, PresetKey.DoWeaponFunc];
    static readonly string[] ShapeNames = ["주먹", "손 펴기", "검지 펴기", "브이"];
    static readonly string[] ShapeValues = [PresetKey.ShapeFist, PresetKey.ShapeOpen, PresetKey.ShapePoint, PresetKey.ShapeVictory];
    static readonly string[] DirNames = ["앞", "뒤", "왼쪽", "오른쪽"];
    static readonly Color SelectedBack = Color.FromArgb(214, 232, 255);

    /// <summary>내용 칸 항목. 동작은 A=레이어·B=상태, 무기는 A=주무기(null은 맨손), 이동은 A=방향, 무기 기능은 A=기능 번호. 보조무기 칸은 A=보조무기(null은 없음)</summary>
    sealed record WhatItem(string Text, string? A, string? B)
    {
        public override string ToString() => Text;
    }

    /// <summary>무기 조건 칸 항목(§2.21). Only가 false면 "항상", true면 Weapon(null은 맨손)을 들었을 때만</summary>
    sealed record CondItem(string Text, bool Only, string? Weapon)
    {
        public override string ToString() => Text;
    }

    /// <summary>무기 줄의 포즈 칸 항목(§2.24). Set이 false면 "기본 포즈", true면 Pose(null은 포즈 없음)</summary>
    sealed record PoseItem(string Text, bool Set, string? Pose)
    {
        public override string ToString() => Text;
    }

    readonly bool _tracking;   // 트래킹이면 할 일은 무기·무기 기능만(§2.15, §2.16)
    readonly string[] _doNames;
    readonly string[] _doValues;
    readonly bool _hasInfo;   // 캐릭터 목록을 받았는지. 아니면 동작·무기 목록에는 저장된 값만 있다(§2.6)
    readonly bool _hasActions;   // 동작·포즈 이름까지 받았는지. 아니면 동작·포즈 목록에는 저장된 값만 있다(명세 10 §1.5d-2)
    readonly List<WhatItem> _actionItems;
    readonly IReadOnlyList<VishamosCharacterSet> _mainSets;
    readonly IReadOnlyList<VishamosCharacterSet> _subSets;
    readonly List<CondItem> _condItems;   // "항상", "맨손", 주무기 이름들(§2.21)
    readonly List<PoseItem> _poseItems;   // "기본 포즈", "포즈 없음", 포즈 이름들(§2.24)
    readonly List<PresetKey> _stored;
    readonly Func<List<PresetKey>, List<PresetState>?, bool> _save;
    readonly IReadOnlyDictionary<int, string> _detectNames;
    readonly Label _message = new() { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(6, 3, 3, 3) };
    KeyRow? _selected;
    string _initialJson = "";
    bool _saved;

    // 키 받기 상태(§2.7). 다음에 누른 키 하나를 onKey로 넘기고 끝난다
    Action<int>? _onKey;
    Action? _onEnd;

    /// <param name="preset">키를 고칠 프리셋(제목에 이름·캐릭터를 쓰고, 저장된 키를 처음 줄로 보인다)</param>
    /// <param name="info">캐릭터 목록의 그 캐릭터. 목록을 못 받았으면 null</param>
    /// <param name="motion">프리셋의 쓰는 움직임(명세 10 §1.3b). 트래킹이면 할 일은 무기만이고 저장된 동작·이동 줄은 흐리게 보인다(§2.15)</param>
    /// <param name="save">고친 공통 키 줄과 상태를 프리셋에 저장하고 저장했으면 true(§2.12)</param>
    /// <param name="detectNames">감지 키 코드 → 그 키를 쓰는 항목 이름(§2.8). 감지 키 목록에 함께 보인다</param>
    public KeyEditForm(PresetSetting preset, VishamosCharacter? info, string motion, Func<List<PresetKey>, List<PresetState>?, bool> save, IReadOnlyDictionary<int, string> detectNames)
    {
        _tracking = motion == VishamosMotion.Tracking;
        _doNames = _tracking ? DoNames[2..] : DoNames;
        _doValues = _tracking ? DoValues[2..] : DoValues;
        _hasInfo = info != null;
        _hasActions = info is { ActionsPending: false };
        _save = save;
        _detectNames = detectNames;
        var common = preset.KeysOrDefault();
        _keptStates = preset.States;
        var states = preset.States?.Select(s => s.Clone()).ToList() ?? [new PresetState { Name = PresetState.DefaultName }];
        // 저장된 값(목록에 없어도 보이고 유지됨). 상태의 키 줄과 무기·포즈도 넣는다
        _stored = [.. common, .. states.SelectMany(s => s.Keys), .. states.Where(s => s.WeaponSet || s.PoseSet).Select(StateWeaponKey)];
        _actionItems = (info?.AllActions() ?? []).Select(a => ActionItem(a.Layer, a.State)).ToList();
        _mainSets = WeaponCombos.MainSets(info);
        _subSets = WeaponCombos.SubSets(info);
        _condItems = [new("항상", false, null), new("맨손", true, null),
            .. _mainSets.Where(s => s.Weapon != null).Select(s => new CondItem(s.Name, true, s.Weapon))];
        _poseItems = [new("기본 포즈", false, null), new("포즈 없음", true, null),
            .. (info?.Poses() ?? []).Select(p => new PoseItem(p, true, p))];

        Text = $"키 편집 — {preset.Name} ({preset.Character}, {(_tracking ? "트래킹" : "애니메이터")})";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        ShowInTaskbar = false;
        ClientSize = new Size(899, _tracking ? 400 : 540);

        var head = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = Widths.Length, Padding = new Padding(3, 3, 0, 0) };
        for (var i = 0; i < Widths.Length; i++)
        {
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Widths[i] + 4));
            head.Controls.Add(new Label { Text = Heads[i], AutoSize = true, Margin = new Padding(2, 0, 2, 3) });
        }

        var add = new Button { Text = "+", AutoSize = true };
        add.Click += (_, _) =>
        {
            // 트래킹이면 처음 값도 "무기", 상태 탭이면 "동작"
            var row = AddRow(_tab, new PresetKey { Code = NoCode, Do = _tab.Values == null ? _doValues[0] : PresetKey.DoAction });
            SelectRow(row);
            _list.ScrollControlIntoView(row);
        };
        var remove = new Button { Text = "−", AutoSize = true };
        remove.Click += (_, _) => RemoveSelected();
        // WrapContents를 끄지 않으면 AutoSize 열에서 버튼이 두 줄로 나뉜다
        var tools = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        tools.Controls.Add(add);
        tools.Controls.Add(remove);

        var saveButton = new Button { Text = "저장", AutoSize = true };
        saveButton.Click += (_, _) => Save();
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        buttons.Controls.Add(saveButton);
        buttons.Controls.Add(cancel);
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, RowCount = 1 };   // + −, 문구, 저장·취소를 한 줄에(§2.13a)
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(tools, 0, 0);
        bottom.Controls.Add(_message, 1, 0);
        bottom.Controls.Add(buttons, 2, 0);

        BuildTabs(common, states);   // 공통 탭(트래킹이면 이것만)과 상태 탭
        Controls.Add(_host);
        Controls.Add(head);
        Controls.Add(_values);
        Controls.Add(_strip);
        Controls.Add(bottom);
        CancelButton = cancel;
        InitDrag();

        _initialJson = Serialize();
        if (!_hasInfo) ShowMessage("Vishamos를 켜면 동작·무기 목록이 보입니다", error: false);

        Hook(this);   // 다른 곳(머리줄·빈 곳 포함)을 누르면 키 받기를 취소한다(§2.7)
        FormClosing += (_, e) =>
        {
            CancelDrag();
            EndCapture();
            if (_saved || Serialize() == _initialJson) return;
            if (MessageBox.Show(this, "저장하지 않고 닫을까요?", "키 편집", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                e.Cancel = true;
        };
    }

    // ── 줄 ──────────────────────────────────────────────────

    KeyRow AddRow(Tab tab, PresetKey k)
    {
        var row = new KeyRow(this, k, tab.Values != null);
        tab.List.Controls.Add(row);
        Hook(row);
        return row;
    }

    void SelectRow(KeyRow row)
    {
        if (_selected == row) return;
        if (_selected != null) _selected.BackColor = Color.Transparent;
        _selected = row;
        row.BackColor = SelectedBack;
    }

    void Hook(Control c)
    {
        c.MouseDown += (_, _) => EndCapture();
        foreach (Control child in c.Controls) Hook(child);
    }

    void ShowMessage(string text, bool error)
    {
        _message.ForeColor = error ? Color.Firebrick : SystemColors.GrayText;
        _message.Text = text;
    }

    // ── 내용 칸 목록(§2.5, §2.6) ────────────────────────────

    static WhatItem ActionItem(string layer, string state) => new($"{layer} / {state}", layer, state);

    static WhatItem WeaponItem(string? weapon) => new(weapon ?? "맨손", weapon, null);

    static WhatItem FuncItem(int func) => new($"기능 {func}", func.ToString(), null);

    WhatItem? ItemOf(PresetKey k) => k.Do switch
    {
        PresetKey.DoAction => ActionItem(k.Layer, k.State),
        PresetKey.DoWeapon => WeaponItem(k.Weapon),
        PresetKey.DoWeaponFunc => FuncItem(k.Func),
        _ => Array.IndexOf(PresetKey.Directions, k.Direction) is var i and >= 0 ? new WhatItem(DirNames[i], k.Direction, null) : null,
    };

    /// <summary>할 일에 맞는 내용 목록. 목록에 없는 저장값(own)은 그대로 보이고 유지된다. 캐릭터 목록이 없으면 저장된 값만 보인다(맨손 포함)</summary>
    List<WhatItem> WhatItems(string kind, PresetKey? own)
    {
        var items = kind switch
        {
            PresetKey.DoAction => new List<WhatItem>(_actionItems),
            PresetKey.DoWeapon => _mainSets.Select(s => new WhatItem(s.Name, s.Weapon, null)).ToList(),
            PresetKey.DoWeaponFunc => Enumerable.Range(1, PresetKey.FuncMax).Select(FuncItem).ToList(),   // 항상 모두 보인다(§2.17)
            _ => DirNames.Select((n, i) => new WhatItem(n, PresetKey.Directions[i], null)).ToList(),
        };
        if (kind == PresetKey.DoWeapon && !_hasInfo) items.Add(WeaponItem(null));
        var extras = new List<PresetKey>();
        if (!_hasInfo || (kind == PresetKey.DoAction && !_hasActions)) extras.AddRange(_stored.Where(k => k.Do == kind));
        else if (own != null && own.Do == kind) extras.Add(own);
        foreach (var k in extras)
            if (ItemOf(k) is { } item && !items.Any(x => x.A == item.A && x.B == item.B)) items.Add(item);
        return items;
    }

    /// <summary>
    /// 보조무기 목록(§2.5). 주무기(main)가 보조무기를 들 수 없으면 "보조 없음"만 있다. 저장값(own)은 목록에 없어도 유지하고, 캐릭터 목록이 없으면 저장된 값이 모두 보인다
    /// </summary>
    List<WhatItem> SubItems(WhatItem? main, string? own)
    {
        var items = new List<WhatItem> { new("보조 없음", null, null) };
        var allowed = main == null || _mainSets.FirstOrDefault(s => s.Weapon == main.A) is not { AllowSub: false };
        if (allowed) items.AddRange(_subSets.Select(s => new WhatItem(s.Name, s.Weapon, null)));
        var extras = _hasInfo ? [own] : _stored.Where(k => k.Do == PresetKey.DoWeapon).Select(k => k.SubWeapon);
        foreach (var sub in extras)
            if (sub != null && !items.Any(x => x.A == sub)) items.Add(new WhatItem(sub, sub, null));
        return items;
    }

    /// <summary>무기 조건 목록. WhatItems처럼 목록에 없는 저장값(own)은 유지하고, 캐릭터 목록이 없으면 저장된 값이 모두 보인다(§2.21)</summary>
    List<CondItem> CondItems(PresetKey own)
    {
        var items = new List<CondItem>(_condItems);
        var extras = _hasInfo ? [own] : _stored;
        foreach (var k in extras.Where(k => k.Do == PresetKey.DoAction && k.WeaponOnly))
            if (!items.Any(x => x.Only && x.Weapon == k.Weapon)) items.Add(new CondItem(k.Weapon!, true, k.Weapon));   // 맨손은 항상 있어 여기서는 null이 아니다
        return items;
    }

    /// <summary>포즈 목록. 목록에 없는 저장값(own)은 유지하고, 캐릭터 목록이 없으면 저장된 값이 모두 보인다(§2.24)</summary>
    List<PoseItem> PoseItems(PresetKey own)
    {
        var items = new List<PoseItem>(_poseItems);
        var extras = _hasActions ? [own] : _stored;
        foreach (var k in extras.Where(k => k.Do == PresetKey.DoWeapon && k.PoseSet))
            if (!items.Any(x => x.Set && x.Pose == k.Pose)) items.Add(new PoseItem(k.Pose!, true, k.Pose));   // 포즈 없음은 항상 있어 여기서는 null이 아니다
        return items;
    }

    // ── 키 받기 ─────────────────────────────────────────────

    /// <summary>감지 키 목록 항목(F13∼F24와 그 키를 쓰는 감지 항목 이름, §2.8)</summary>
    object[] DetectItems() => Enumerable.Range(PresetKey.DetectFirst, PresetKey.DetectLast - PresetKey.DetectFirst + 1).Select(c => (object)DetectText(c)).ToArray();

    string DetectText(int code) => _detectNames.TryGetValue(code, out var used) ? $"{KeyName(code)} ({used})" : KeyName(code);

    /// <summary>키 이름. 이름이 없는 값은 숫자(§2.7)</summary>
    static string KeyName(int code) => KeyNames.Of(code);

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
        if (_onKey is not { } onKey)
        {
            // 끄는 중 Esc는 끌기만 취소한다. Delete는 핸들로 골라 핸들에 포커스가 있을 때만(§2.4a)
            if (_dragging && keyData is Keys.Escape or Keys.Delete)
            {
                if (keyData == Keys.Escape) CancelDrag();
                return true;
            }
            if (keyData == Keys.Delete && _selected is { Grip.Focused: true })
            {
                RemoveSelected();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        var code = (int)(keyData & Keys.KeyCode);
        var end = _onEnd;
        _onKey = null;
        _onEnd = null;
        if (code is >= 0 and <= 255) onKey(code);
        end?.Invoke();   // 받은 값을 넣은 뒤에 칸 글자를 되돌린다
        return true;
    }

    // ── 저장(§2.11, §2.12) ──────────────────────────────────

    static List<PresetKey> KeysOf(Tab tab) => tab.List.Controls.OfType<KeyRow>().Select(r => r.ToKey()).ToList();

    string Serialize() => JsonSerializer.Serialize(new { Keys = KeysOf(_tabs[0]), States = BuildStates() });

    void Save()
    {
        EndCapture();
        ShowMessage("", error: false);
        if (!Check()) return;
        if (!_save(KeysOf(_tabs[0]), BuildStates()))
        {
            ShowMessage("설정 파일에 저장하지 못했습니다", error: true);   // 닫지 않는다(§2.12)
            return;
        }
        _saved = true;
        DialogResult = DialogResult.OK;
    }

    // ── 표의 한 줄 ──────────────────────────────────────────

    /// <summary>한 줄: 핸들(§2.4a), 입력(키·마우스·감지), 키 칸, 할 일, 내용, 방식. 입력 종류에 따라 키 받기 칸·마우스 목록·감지 키 목록 중 하나만 보인다(§2.7)</summary>
    sealed class KeyRow : TableLayoutPanel
    {
        readonly KeyEditForm _form;
        readonly PresetKey? _locked;   // 트래킹에서 쓰지 않는 저장된 동작·이동 줄. 흐리게 보이고 고칠 수 없으며 저장 때 그대로 유지한다(§2.15)
        const int GestureInput = 3;   // 입력 목록에서 "손동작"의 번호
        readonly ComboBox _input = Combo(131);
        readonly Button _key = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
        readonly ComboBox _mouse = Combo(130);
        readonly ComboBox _detect = Combo(130);
        readonly ComboBox _shape = Combo(130);
        readonly ComboBox _do = Combo(76);
        readonly TableLayoutPanel _whatSlot = new() { Margin = new Padding(2), ColumnCount = 2, RowCount = 1 };   // 무기 줄이면 반씩 주무기·보조무기(§2.5)
        readonly ComboBox _what = Combo(230);
        readonly ComboBox _sub = Combo(113);
        readonly ComboBox _how = Combo(110);
        readonly ComboBox _cond = Combo(116);
        int _code = NoCode;
        readonly List<PoseItem> _poses = [];
        PoseItem? _keptPose;   // 트래킹에서는 포즈 칸이 비활성이라 저장된 값을 여기 두었다가 그대로 저장한다(§2.24)

        readonly string[] _doValues;   // 이 줄에서 고를 수 있는 할 일. 상태 탭의 줄은 동작·무기 기능만(§2.35e)
        readonly bool _inState;

        public RowGrip Grip { get; }

        public KeyRow(KeyEditForm form, PresetKey k, bool inState)
        {
            _form = form;
            _inState = inState;
            _doValues = inState ? [PresetKey.DoAction, PresetKey.DoWeaponFunc] : form._doValues;
            AutoSize = true;
            ColumnCount = Widths.Length;
            Margin = Padding.Empty;
            Padding = new Padding(1);
            for (var i = 0; i < Widths.Length; i++) ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Widths[i] + 4));
            Grip = new RowGrip(form, this) { Size = new Size(Widths[0], _input.Height), Margin = new Padding(2) };
            Controls.Add(Grip);

            // 트래킹에서 쓰지 않는 동작·이동 줄은 흐리게(§2.15)
            if (form._tracking && k.Do is not (PresetKey.DoWeapon or PresetKey.DoWeaponFunc))
            {
                _locked = k.Clone();
                var label = new Label
                {
                    Text = Summary(k), ForeColor = SystemColors.GrayText, UseMnemonic = false, AutoEllipsis = true,
                    Dock = DockStyle.Fill, Height = _input.Height + 4, Margin = new Padding(2), TextAlign = ContentAlignment.MiddleLeft,
                };
                label.MouseDown += (_, _) => _form.SelectRow(this);   // 삭제하려고 고를 수는 있다
                SetColumnSpan(label, Widths.Length - 1);
                Controls.Add(label);
                return;
            }

            _input.Items.AddRange(["키", "마우스", "감지"]);
            if (!inState) _input.Items.Add("손동작 (트래킹 전용)");   // 손동작은 애니메이터에서도 고를 수 있다(§2.18). 상태에는 없다
            _shape.Items.AddRange(ShapeNames);
            _mouse.Items.AddRange(Enumerable.Range(1, 5).Select(n => (object)$"마우스 {n}").ToArray());
            _detect.Items.AddRange(form.DetectItems());
            _detect.DropDownWidth = 260;
            _do.Items.AddRange(_doValues.Select(v => (object)DoNames[Array.IndexOf(DoValues, v)]).ToArray());
            _how.DropDownWidth = 180;   // 포즈 이름이 칸보다 길 수 있다

            var slot = new Panel { Size = new Size(130, _input.Height), Margin = new Padding(2) };
            _key.Height = _input.Height;
            slot.Controls.Add(_key);
            slot.Controls.Add(_mouse);
            slot.Controls.Add(_detect);
            slot.Controls.Add(_shape);
            _mouse.Dock = _detect.Dock = _shape.Dock = DockStyle.Fill;
            _whatSlot.Size = new Size(230, _input.Height);
            _whatSlot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _whatSlot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _what.Dock = _sub.Dock = DockStyle.Fill;
            _what.Margin = Padding.Empty;
            _sub.Margin = new Padding(4, 0, 0, 0);
            _what.DropDownWidth = 260;   // 칸이 반으로 좁아져도 이름이 다 보이게
            _sub.DropDownWidth = 180;
            _whatSlot.Controls.Add(_what, 0, 0);
            _whatSlot.Controls.Add(_sub, 1, 0);
            foreach (var c in new Control[] { _input, slot, _do, _whatSlot, _how, _cond }) Controls.Add(c);
            var conds = form.CondItems(k);
            _cond.Items.AddRange(conds.Cast<object>().ToArray());

            // 값 채우기. F13∼F24 키는 감지로 보인다(§2.8)
            var isDetect = k.Input == PresetKey.InputKey && k.Code is >= PresetKey.DetectFirst and <= PresetKey.DetectLast;
            _shape.SelectedIndex = Math.Max(0, Array.IndexOf(ShapeValues, k.Shape));
            _do.SelectedIndex = Math.Max(0, Array.IndexOf(_doValues, k.Do));
            _input.SelectedIndex = k.Input == PresetKey.InputMouse ? 1 : k.Input == PresetKey.InputGesture ? GestureInput : isDetect ? 2 : 0;
            _code = k.Input == PresetKey.InputKey ? k.Code : NoCode;
            _mouse.SelectedIndex = k.Input == PresetKey.InputMouse && k.Code is >= 1 and <= 5 ? k.Code - 1 : 0;
            _detect.SelectedIndex = isDetect ? k.Code - PresetKey.DetectFirst : 0;
            FillWhat(k.Code == NoCode ? null : k);   // 새 줄은 내용을 비워 둔다
            FillSub(k.Do == PresetKey.DoWeapon ? k.SubWeapon : null, keep: true);
            UpdateInput();
            _poses.AddRange(form.PoseItems(k));
            var pose = k.Do == PresetKey.DoWeapon && k.PoseSet ? _poses.FindIndex(x => x.Set && x.Pose == k.Pose) : 0;
            _keptPose = _poses[pose];
            UpdateDo(k.Do == PresetKey.DoWeapon ? pose : k.Type == PresetKey.TypeHold ? 1 : 0, k.WeaponOnly ? conds.FindIndex(x => x.Only && x.Weapon == k.Weapon) : 0);
            UpdateKeyText();

            _input.SelectedIndexChanged += (_, _) =>
            {
                UpdateInput();
                // 손동작은 무기 기능에만 걸 수 있어 할 일을 맞춰 준다(§2.18)
                if (_input.SelectedIndex == GestureInput) _do.SelectedIndex = Array.IndexOf(_doValues, PresetKey.DoWeaponFunc);
            };
            _what.SelectedIndexChanged += (_, _) => FillSub(SubWeapon, keep: false);   // 고른 주무기가 보조무기를 들 수 없으면 "보조 없음"으로
            _do.SelectedIndexChanged += (_, _) =>
            {
                FillWhat(null);   // 할 일을 바꾸면 내용을 비운다(§2.5)
                FillSub(null, keep: false);
                _keptPose = null;   // 무기로 바꾸면 "기본 포즈"(§2.24)
                UpdateDo(0, 0);
            };
            _key.Click += (_, _) =>
            {
                _form.BeginCapture(code => _code = code, UpdateKeyText);
                _key.Text = "키를 누르세요";
            };
            _key.LostFocus += (_, _) => _form.EndCapture();

            // 줄 안의 어느 칸을 눌러도 그 줄이 선택된다
            foreach (var c in new Control[] { _input, _key, _mouse, _detect, _shape, _do, _what, _sub, _how, _cond })
            {
                c.Enter += (_, _) => _form.SelectRow(this);
                c.MouseDown += (_, _) => _form.SelectRow(this);
            }
        }

        static ComboBox Combo(int width) =>
            new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(2) };

        string Kind => _doValues[_do.SelectedIndex];

        string? SubWeapon => (_sub.SelectedItem as WhatItem)?.A;

        /// <summary>흐린 줄에 보일 한 줄 요약: 입력, 키, 할 일, 내용</summary>
        string Summary(PresetKey k)
        {
            var input = k.Input == PresetKey.InputMouse ? $"마우스 {k.Code}" : KeyName(k.Code);
            var kind = DoNames[Math.Max(0, Array.IndexOf(DoValues, k.Do))];
            return $"{input}  |  {kind}  |  {_form.ItemOf(k)?.Text ?? ""}  (트래킹에서는 쓰지 않음)";
        }

        /// <summary>내용 목록을 할 일에 맞게 바꾸고, own이 있으면 그 저장값을 고른다</summary>
        void FillWhat(PresetKey? own)
        {
            _what.Items.Clear();
            var items = _form.WhatItems(Kind, own);
            _what.Items.AddRange(items.Cast<object>().ToArray());
            var selected = own != null && _form.ItemOf(own) is { } item ? items.FindIndex(x => x.A == item.A && x.B == item.B) : -1;
            _what.SelectedIndex = selected;
        }

        /// <summary>보조무기 목록을 고른 주무기에 맞게 바꾸고 want를 고른다. 목록에 없으면 keep일 때만 더해 유지하고 아니면 "보조 없음"</summary>
        void FillSub(string? want, bool keep)
        {
            var items = _form.SubItems(_what.SelectedItem as WhatItem, keep ? want : null);
            _sub.Items.Clear();
            _sub.Items.AddRange(items.Cast<object>().ToArray());
            _sub.SelectedIndex = Math.Max(0, items.FindIndex(x => x.A == want));
            _sub.Enabled = items.Count > 1;
        }

        void UpdateKeyText() => _key.Text = _code == NoCode ? "(눌러서 입력)" : KeyName(_code);

        void UpdateInput()
        {
            var kind = _input.SelectedIndex;
            _key.Visible = kind == 0;
            _mouse.Visible = kind == 1;
            _detect.Visible = kind == 2;
            _shape.Visible = kind == GestureInput;
        }

        /// <summary>
        /// "방식 / 포즈" 칸은 동작이면 방식, 애니메이터의 무기면 포즈를 고르고 나머지는 빈칸으로 비활성(§2.9, §2.19, §2.24). 무기 조건은 동작일 때만(§2.21).
        /// 내용 칸은 무기면 주무기·보조무기 둘로 나눈다(§2.5). 손동작 입력은 무기 기능에만 걸 수 있어, 다른 할 일로 바꾸면 입력을 키로 되돌린다(§2.18). how·cond는 고를 방식(또는 포즈)·무기 조건 번호
        /// </summary>
        void UpdateDo(int how, int cond)
        {
            if (Kind != PresetKey.DoWeaponFunc && _input.SelectedIndex == GestureInput)
            {
                _input.SelectedIndex = 0;
                _code = NoCode;
                UpdateKeyText();
            }

            var isWeapon = Kind == PresetKey.DoWeapon;
            _sub.Visible = isWeapon;
            _whatSlot.SetColumnSpan(_what, isWeapon ? 1 : 2);

            var isAction = Kind == PresetKey.DoAction;
            var isPose = isWeapon && !_form._tracking;
            _how.Items.Clear();
            if (isAction) _how.Items.AddRange(["한 번", "누르는 동안"]);
            else if (isPose) _how.Items.AddRange(_poses.Cast<object>().ToArray());
            _how.Enabled = isAction || isPose;
            _cond.Enabled = isAction && !_inState;
            _how.SelectedIndex = _how.Enabled ? how : -1;
            _cond.SelectedIndex = _cond.Enabled ? cond : -1;
        }

        /// <summary>저장 전 검사(§2.11). 문제가 없으면 null, 있으면 "<칸>을 넣으세요" 꼴의 안내</summary>
        public string? Problem()
        {
            if (_locked != null) return null;   // 흐린 줄은 검사에서 뺀다(§2.15)
            if (_input.SelectedIndex == 0 && _code == NoCode) return "키를 넣으세요";   // 손동작은 목록에서 고르므로 비는 일이 없다
            if (_input.SelectedIndex == 1 && Kind == PresetKey.DoMove) return "이동에는 마우스를 쓸 수 없습니다";
            if (_what.SelectedItem is not WhatItem) return Kind == PresetKey.DoWeapon ? "주무기를 넣으세요" : "내용을 넣으세요";
            return null;
        }

        public PresetKey ToKey()
        {
            if (_locked != null) return _locked.Clone();
            var k = new PresetKey { Do = Kind };
            switch (_input.SelectedIndex)
            {
                case 1: k.Input = PresetKey.InputMouse; k.Code = _mouse.SelectedIndex + 1; break;
                case 2: k.Code = PresetKey.DetectFirst + _detect.SelectedIndex; break;
                case GestureInput: k.Input = PresetKey.InputGesture; k.Code = 0; k.Shape = ShapeValues[Math.Max(0, _shape.SelectedIndex)]; break;
                default: k.Code = _code; break;
            }
            var what = _what.SelectedItem as WhatItem;
            switch (k.Do)
            {
                case PresetKey.DoAction:
                    k.Layer = what?.A ?? "";
                    k.State = what?.B ?? "";
                    k.Type = _how.SelectedIndex == 1 ? PresetKey.TypeHold : PresetKey.TypeOnce;
                    if (_cond.SelectedItem is CondItem { Only: true } only)
                    {
                        k.WeaponOnly = true;
                        k.Weapon = only.Weapon;
                    }
                    break;
                case PresetKey.DoWeapon:
                    k.Weapon = what?.A;
                    k.SubWeapon = SubWeapon;
                    if ((_form._tracking ? _keptPose : _how.SelectedItem as PoseItem) is { Set: true } chosen)
                    {
                        k.PoseSet = true;
                        k.Pose = chosen.Pose;
                    }
                    break;
                case PresetKey.DoWeaponFunc:
                    k.Func = int.TryParse(what?.A, out var func) ? func : 0;
                    break;
                default:
                    k.Direction = what?.A ?? "";
                    break;
            }
            return k;
        }
    }
}
