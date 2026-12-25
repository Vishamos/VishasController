namespace VishasController.UI;

/// <summary>키 편집 창의 상태 탭(명세 11 §2.28∼§2.35h): 표 위의 탭, 상태의 값, 저장 전 검사</summary>
public sealed partial class KeyEditForm
{
    /// <summary>탭 하나: 키 표와, 상태 탭이면 값 칸. 탭을 옮겨도 줄을 다시 만들지 않는다. Values가 null이면 공통</summary>
    sealed class Tab
    {
        public FlowLayoutPanel List { get; } = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        public StateValues? Values { get; init; }
        public Button Button { get; } = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 2, 0) };
    }

    readonly List<Tab> _tabs = [];   // 첫 탭이 공통, 그다음이 "기본"과 만든 상태
    Tab _tab = null!;
    FlowLayoutPanel _list => _tab.List;
    readonly Panel _host = new() { Dock = DockStyle.Fill };
    readonly FlowLayoutPanel _strip = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(3, 3, 3, 0) };
    readonly FlowLayoutPanel _values = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    readonly Button _addState = new() { Text = "+ 상태", AutoSize = true, Margin = new Padding(4, 0, 0, 0) };
    List<PresetState>? _keptStates;   // 트래킹에서는 탭이 없어 저장된 상태를 그대로 둔다(§2.35h)

    /// <summary>상태의 무기·포즈를 키 줄 모양으로. 무기·포즈 목록 만들기에 같이 쓴다</summary>
    static PresetKey StateWeaponKey(PresetState s) =>
        new() { Do = PresetKey.DoWeapon, Weapon = s.Weapon, SubWeapon = s.SubWeapon, PoseSet = s.PoseSet, Pose = s.Pose };

    void BuildTabs(List<PresetKey> common, List<PresetState> states)
    {
        var first = AddTab(null, PresetState.CommonName, common);
        if (_tracking) _strip.Visible = false;
        else
        {
            _strip.Controls.Add(_addState);
            foreach (var s in states) AddStateTab(s);
            _addState.Click += (_, _) =>
            {
                var n = 1;
                while (_tabs.Any(t => t.Values?.StateName == $"상태 {n}")) n++;
                var tab = AddStateTab(new PresetState { Name = $"상태 {n}" });
                Hook(tab.Values!);
                Hook(tab.List);
                Hook(tab.Button);
                ShowTab(tab);
            };
        }
        ShowTab(first);
    }

    Tab AddStateTab(PresetState s)
    {
        var tab = AddTab(new StateValues(this, s, isDefault: _tabs.Count == 1), s.Name, s.Keys);
        var values = tab.Values!;
        values.NameChanged += () => tab.Button.Text = values.StateName;
        values.DeleteClicked += () => DeleteState(tab);
        return tab;
    }

    Tab AddTab(StateValues? values, string text, List<PresetKey> keys)
    {
        var tab = new Tab { Values = values };
        tab.Button.Text = text;
        tab.Button.Click += (_, _) => ShowTab(tab);
        _tabs.Add(tab);
        _host.Controls.Add(tab.List);
        if (values != null) _values.Controls.Add(values);
        _strip.Controls.Add(tab.Button);
        if (_addState.Parent == _strip) _strip.Controls.SetChildIndex(_addState, _strip.Controls.Count - 1);   // "+ 상태"는 끝에(트래킹에서는 없음)
        foreach (var k in keys) AddRow(tab, k.Clone());
        return tab;
    }

    void ShowTab(Tab tab)
    {
        EndCapture();
        if (_selected != null) _selected.BackColor = Color.Transparent;
        _selected = null;
        _tab = tab;
        foreach (var t in _tabs)
        {
            var on = t == tab;
            t.List.Visible = on;
            if (t.Values != null) t.Values.Visible = on;
            if (on) t.Button.BackColor = SelectedBack;
            else t.Button.UseVisualStyleBackColor = true;
        }
    }

    void DeleteState(Tab tab)
    {
        var rows = tab.List.Controls.Count;
        if (rows > 0 && MessageBox.Show(this, $"키 줄 {rows}개도 함께 지워집니다. 상태를 삭제할까요?", "키 편집", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        var index = _tabs.IndexOf(tab);
        ShowTab(_tabs[index - 1]);   // "기본"은 지울 수 없어 앞 탭이 늘 있다
        _tabs.RemoveAt(index);
        tab.Button.Dispose();
        tab.List.Dispose();
        tab.Values!.Dispose();
    }

    /// <summary>저장할 상태 목록. 비어 있는 "기본" 하나뿐이면 null. 트래킹이면 저장돼 있던 그대로</summary>
    List<PresetState>? BuildStates()
    {
        if (_tracking) return _keptStates;
        var states = _tabs.Skip(1).Select(t => t.Values!.ToState(KeysOf(t))).ToList();
        return states is [{ HasValues: false, Enter.Count: 0 }] ? null : states;
    }

    /// <summary>저장 전 검사(§2.11, §2.35f). 문제가 있으면 그 탭을 열고 알린 뒤 false</summary>
    bool Check()
    {
        var states = _tabs.Skip(1).Select(t => t.Values!.ToState(KeysOf(t))).ToList();
        for (var t = 0; t < _tabs.Count; t++)
        {
            var tab = _tabs[t];
            if (tab.Values != null && StateProblem(states, t - 1) is { } stateProblem)
            {
                ShowTab(tab);
                ShowMessage(stateProblem, error: true);
                return false;
            }
            var rows = tab.List.Controls.OfType<KeyRow>().ToList();
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Problem() is not { } problem) continue;
                ShowTab(tab);
                SelectRow(rows[i]);
                _list.ScrollControlIntoView(rows[i]);
                ShowMessage($"{(tab.Values == null ? "" : $"{states[t - 1].Name}: ")}{i + 1}번 줄: {problem}", error: true);
                return false;
            }
        }
        return true;
    }

    string? StateProblem(List<PresetState> states, int i)
    {
        var s = states[i];
        var before = states.Take(i).ToList();
        if (s.Name == "") return $"{i + 1}번째 상태: 이름을 넣으세요";
        if (s.Name.Length > PresetState.MaxName) return $"{s.Name[..20]}…: 이름은 {PresetState.MaxName}자까지입니다";
        if (s.Name == PresetState.CommonName || before.Any(o => o.Name == s.Name)) return $"{s.Name}: 이름이 다른 상태와 겹칩니다";
        if (PresetState.InUse(states) && s.Enter.Count == 0) return i == 0 ? "기본으로 돌아올 키를 넣으세요" : $"{s.Name}: 들어가는 키를 넣으세요";
        if (s.Enter.Count > PresetState.MaxEnter) return $"{s.Name}: 들어가는 키는 {PresetState.MaxEnter}개까지입니다";
        if (before.FirstOrDefault(o => o.Enter.Any(a => s.Enter.Any(a.Same))) is { } other) return $"{s.Name}: '{other.Name}' 상태와 들어가는 키가 겹칩니다";
        if (i >= PresetState.MaxStates) return $"{s.Name}: 상태는 \"기본\"을 포함해 {PresetState.MaxStates}개까지입니다";
        if (s.Keys.Count(k => k.Do == PresetKey.DoAction) > PresetState.MaxLines) return $"{s.Name}: 동작 줄은 {PresetState.MaxLines}개까지입니다";
        if (s.Keys.Count(k => k.Do == PresetKey.DoWeaponFunc) > PresetState.MaxLines) return $"{s.Name}: 무기 기능 줄은 {PresetState.MaxLines}개까지입니다";
        return null;
    }

    /// <summary>상태 탭의 값 칸(§2.35d): 이름, 들어가는 키, 주무기·보조무기, 포즈, 잠금</summary>
    sealed class StateValues : FlowLayoutPanel
    {
        readonly KeyEditForm _form;
        readonly TextBox _name = new() { Width = 180 };
        readonly List<StateEnter> _enter;
        readonly FlowLayoutPanel _chips = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MaximumSize = new Size(470, 0), Margin = Padding.Empty };
        readonly ComboBox _kind = Choice(70);
        readonly Button _capture = new() { Text = "눌러서 추가", Width = 110, Height = 25 };
        readonly ComboBox _mouse = Choice(100);
        readonly ComboBox _detect = Choice(130);
        readonly Button _add = new() { Text = "추가", AutoSize = true };
        readonly ComboBox _weapon = Choice(130);
        readonly ComboBox _sub = Choice(130);
        readonly ComboBox _pose = Choice(130);
        readonly CheckBox _look = new() { Text = "시선 잠금", AutoSize = true, Margin = new Padding(12, 5, 3, 0) };
        readonly CheckBox _move = new() { Text = "이동 잠금", AutoSize = true, Margin = new Padding(3, 5, 3, 0) };
        readonly PresetKey _stored;

        public event Action? NameChanged;
        public event Action? DeleteClicked;

        public string StateName => _name.Text.Trim();

        public StateValues(KeyEditForm form, PresetState s, bool isDefault)
        {
            _form = form;
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Margin = new Padding(3, 3, 3, 3);
            _enter = s.Enter.Select(e => new StateEnter { Input = e.Input, Code = e.Code }).ToList();
            _stored = StateWeaponKey(s);

            _name.Text = s.Name;
            _name.ReadOnly = isDefault;   // "기본"은 이름을 못 바꾼다
            _name.TextChanged += (_, _) => NameChanged?.Invoke();
            var delete = new Button { Text = "상태 삭제", AutoSize = true, Visible = !isDefault };
            delete.Click += (_, _) => DeleteClicked?.Invoke();
            Controls.Add(Line(Caption("이름"), _name, delete));

            _kind.Items.AddRange(["키", "마우스", "감지"]);
            _mouse.Items.AddRange(Enumerable.Range(1, 5).Select(n => (object)$"마우스 {n}").ToArray());
            _detect.Items.AddRange(form.DetectItems());
            _detect.DropDownWidth = 260;
            _kind.SelectedIndex = _mouse.SelectedIndex = _detect.SelectedIndex = 0;
            _kind.SelectedIndexChanged += (_, _) => UpdateKind();
            _capture.Click += (_, _) =>
            {
                _form.BeginCapture(code => AddEnter(PresetKey.InputKey, code), () => _capture.Text = "눌러서 추가");
                _capture.Text = "키를 누르세요";
            };
            _capture.LostFocus += (_, _) => _form.EndCapture();
            _add.Click += (_, _) =>
            {
                if (_kind.SelectedIndex == 1) AddEnter(PresetKey.InputMouse, _mouse.SelectedIndex + 1);
                else AddEnter(PresetKey.InputKey, PresetKey.DetectFirst + _detect.SelectedIndex);
            };
            UpdateKind();
            ShowEnter();
            Controls.Add(Line(Caption("들어가는 키"), _chips, _kind, _capture, _mouse, _detect, _add));

            var mains = form.WhatItems(PresetKey.DoWeapon, s.WeaponSet ? _stored : null);
            _weapon.Items.Add("그대로");
            _weapon.Items.AddRange(mains.Cast<object>().ToArray());
            _weapon.SelectedIndex = s.WeaponSet ? mains.FindIndex(x => x.A == s.Weapon) + 1 : 0;
            _weapon.DropDownWidth = 260;
            _sub.DropDownWidth = _pose.DropDownWidth = 180;
            FillSub(s.WeaponSet ? s.SubWeapon : null, keep: true);
            var poses = form.PoseItems(_stored);
            FillPose(s.PoseSet ? poses.FindIndex(x => x.Set && x.Pose == s.Pose) : 0);
            _weapon.SelectedIndexChanged += (_, _) =>
            {
                FillSub((_sub.SelectedItem as WhatItem)?.A, keep: false);
                FillPose(_pose.SelectedIndex);
            };
            _look.Checked = s.LookLock;
            _move.Checked = s.MoveLock;
            Controls.Add(Line(Caption("주무기"), _weapon, Caption("보조무기"), _sub, Caption("포즈"), _pose, _look, _move));
        }

        static ComboBox Choice(int width) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };

        static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(6, 6, 0, 0) };

        static FlowLayoutPanel Line(params Control[] controls)
        {
            var line = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
            line.Controls.AddRange(controls);
            return line;
        }

        /// <summary>"그대로"면 보조무기 칸을 비우고 끈다</summary>
        void FillSub(string? want, bool keep)
        {
            _sub.Items.Clear();
            _sub.Enabled = false;
            if (_weapon.SelectedItem is not WhatItem main) return;
            var items = _form.SubItems(main, keep ? want : null);
            _sub.Items.AddRange(items.Cast<object>().ToArray());
            _sub.SelectedIndex = Math.Max(0, items.FindIndex(x => x.A == want));
            _sub.Enabled = items.Count > 1;
        }

        /// <summary>첫 항목(정하지 않음)의 글자는 무기가 "그대로"면 "그대로", 골랐으면 "기본 포즈"(§2.35d)</summary>
        void FillPose(int selected)
        {
            var items = _form.PoseItems(_stored);
            if (_weapon.SelectedItem is not WhatItem) items[0] = items[0] with { Text = "그대로" };
            _pose.Items.Clear();
            _pose.Items.AddRange(items.Cast<object>().ToArray());
            _pose.SelectedIndex = Math.Max(0, selected);
        }

        void UpdateKind()
        {
            var kind = _kind.SelectedIndex;
            _capture.Visible = kind == 0;
            _mouse.Visible = kind == 1;
            _detect.Visible = kind == 2;
            _add.Visible = kind != 0;
        }

        void AddEnter(string input, int code)
        {
            var enter = new StateEnter { Input = input, Code = code };
            if (_enter.Any(enter.Same)) return;
            _enter.Add(enter);
            ShowEnter();
        }

        /// <summary>넣은 키를 나란히 보인다. 누르면 지운다</summary>
        void ShowEnter()
        {
            foreach (var old in _chips.Controls.Cast<Control>().ToArray()) old.Dispose();
            foreach (var e in _enter)
            {
                var text = e.Input == PresetKey.InputMouse ? $"마우스 {e.Code}"
                    : e.Code is >= PresetKey.DetectFirst and <= PresetKey.DetectLast ? $"감지 {_form.DetectText(e.Code)}"
                    : KeyName(e.Code);
                var chip = new Button { Text = $"{text}  ×", AutoSize = true, UseMnemonic = false };
                chip.MouseDown += (_, _) => _form.EndCapture();
                chip.Click += (_, _) =>
                {
                    _enter.Remove(e);
                    ShowEnter();
                };
                _chips.Controls.Add(chip);
            }
        }

        public PresetState ToState(List<PresetKey> keys)
        {
            var s = new PresetState
            {
                Name = StateName,
                Enter = _enter.Select(e => new StateEnter { Input = e.Input, Code = e.Code }).ToList(),
                LookLock = _look.Checked,
                MoveLock = _move.Checked,
                Keys = keys,
            };
            if (_weapon.SelectedItem is WhatItem main)
            {
                s.WeaponSet = true;
                s.Weapon = main.A;
                s.SubWeapon = (_sub.SelectedItem as WhatItem)?.A;
            }
            if (_pose.SelectedItem is PoseItem { Set: true } pose)
            {
                s.PoseSet = true;
                s.Pose = pose.Pose;
            }
            return s;
        }
    }
}
