using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 프리셋 편집 창(모달, 명세 10 §3.4). 이름, OBS 장면, 감시 장면(게임 장면일 때만), 캐릭터 묶음(체형·움직임 표시·주무기·보조무기, 목록에서 고르기만),
/// 의상(Vishamos에 의상이 생기면), 공간(고르기만, 비우면 바꾸지 않음), "시작 시", 삭제, 복사.
/// 새로 추가할 때는 삭제·복사 버튼을 숨긴다. 삭제하면 DialogResult.Abort, 복사하면 DialogResult.Retry로 닫힌다(Retry는 확인과 같이 값을 저장한 뒤 복사본을 만든다, 명세 10 §3.4d).
/// </summary>
public sealed class PresetEditForm : Form
{
    sealed record SceneChoice(string Uuid, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>체형 항목. Source가 null이면 "(현재 유지)"이거나 목록에 없는 저장값(명세 10 §3.4c). Unmatched면 받은 목록에 없음(§3.1b)</summary>
    sealed record BodyChoice(string Id, VishamosCharacter? Source, bool Unmatched = false)
    {
        public override string ToString() => Id == "" ? NoChange : Matching.Label(Id, Unmatched);
    }

    /// <summary>무기 항목. Value는 weapon·sub_weapon에 넣을 값(null은 맨손·없음). Keep이면 "(현재 유지)"(명세 10 §1.3e)</summary>
    sealed record WeaponChoice(string? Value, string Text, bool Keep = false)
    {
        public override string ToString() => Text;
    }

    /// <summary>의상 칸 항목(명세 10 §3.4g). Outfit이 ""이면 "(현재 유지)", PresetId가 ""이면 원본</summary>
    sealed record OutfitChoice(string Outfit, string PresetId, string Text)
    {
        public override string ToString() => Text;
    }

    readonly HalfWidthTextBox _name = new() { Dock = DockStyle.Fill };
    readonly ComboBox _scene = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox _body = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly RadioButton _tracking = new() { Text = "트래킹", AutoSize = true };
    readonly RadioButton _animator = new() { Text = "애니메이터", AutoSize = true };
    readonly CheckBox _gesture = new() { Text = "손동작", AutoSize = true, Checked = true, Margin = new Padding(12, 3, 3, 3) };   // 명세 10 §3.4h
    readonly FlowLayoutPanel _motion = new() { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 3, 3) };
    readonly ComboBox _main = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox _sub = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox _watch = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly IReadOnlyDictionary<string, ObsSceneSetting> _sceneSettings;
    readonly IReadOnlyList<ObsSceneInfo> _watchers;
    readonly string _initialSceneUuid;
    readonly string _initialWatchUuid;
    readonly ComboBox _outfit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly bool _showOutfit;   // 모든 캐릭터의 outfits가 비어 있으면 의상 칸을 숨기고 저장된 값은 그대로 둔다(명세 10 §3.4b)
    readonly ComboBox _space = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };

    /// <summary>공간 칸 항목(명세 12 §5.5a). Space가 ""이면 "(현재 유지)", PresetId가 ""이면 그 공간의 원본</summary>
    sealed record SpaceChoice(string Space, string PresetId, string Text)
    {
        public override string ToString() => Text;
    }
    internal const string NoChange = "(현재 유지)";   // 장면·감시 장면·체형·무기·의상·공간 칸의 맨 위 항목(명세 10 §3.4)
    readonly IReadOnlyList<VishamosCharacter> _characters;
    readonly IReadOnlyList<ColorPreset> _colorPresets;
    bool _filling;   // 칸을 채우는 동안 바뀜 이벤트를 무시

    readonly CheckBox _start = new() { Text = "시작 시", AutoSize = true };

    /// <param name="preset">고칠 프리셋. 새로 추가하면 null</param>
    /// <param name="scenes">지금 OBS에서 받은 장면 목록(연결이 없으면 비어 있다)</param>
    /// <param name="characters">Vishamos 캐릭터 목록. 연결이 없어 받지 못했으면 null(저장값만 보인다)</param>
    /// <param name="spaces">Vishamos 공간 목록. 연결이 없어 받지 못했으면 null(저장값만 보인다)</param>
    /// <param name="colorPresets">의상 색 프리셋 목록. 의상 칸에 그 의상의 색 프리셋 항목으로 보인다(명세 10 §3.4g)</param>
    /// <param name="spaceBook">공간 프리셋 목록. 공간 칸에 공간 id 아래 `공간 › 프리셋`으로 보인다(명세 12 §5.5a)</param>
    /// <param name="sceneSettings">장면 종류·감시 장면 연결(명세 08 §3.6). 감시 장면 칸이 쓴다</param>
    /// <param name="watchers">감시용 장면 목록(감시 장면 칸의 항목)</param>
    public PresetEditForm(PresetSetting? preset, IReadOnlyList<ObsSceneInfo> scenes, IReadOnlyList<VishamosCharacter>? characters = null,
        IReadOnlyDictionary<string, ObsSceneSetting>? sceneSettings = null, IReadOnlyList<ObsSceneInfo>? watchers = null,
        IReadOnlyList<VishamosSpace>? spaces = null, IReadOnlyList<ColorPreset>? colorPresets = null,
        SpacePresetBook? spaceBook = null)
    {
        _colorPresets = colorPresets ?? [];
        _sceneSettings = sceneSettings ?? new Dictionary<string, ObsSceneSetting>();
        _watchers = watchers ?? [];
        _initialSceneUuid = preset?.SceneUuid ?? "";
        _initialWatchUuid = preset?.WatchUuid ?? "";
        _characters = characters ?? [];
        _showOutfit = _characters.Any(c => c.Outfits.Count > 0);
        Text = preset == null ? "프리셋 추가" : "프리셋 편집";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ShowInTaskbar = false;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(9),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));

        _scene.Items.Add(new SceneChoice("", NoChange));
        foreach (var s in scenes) _scene.Items.Add(new SceneChoice(s.Uuid, s.Name));
        var index = 0;
        if (preset != null && preset.SceneUuid != "")
        {
            for (var i = 1; i < _scene.Items.Count; i++)
                if (((SceneChoice)_scene.Items[i]!).Uuid == preset.SceneUuid) index = i;
            if (index == 0)   // OBS에 연결돼 있지 않거나 장면이 없어진 경우에도 저장된 장면을 그대로 보여 준다
            {
                _scene.Items.Add(new SceneChoice(preset.SceneUuid, preset.SceneName));
                index = _scene.Items.Count - 1;
            }
        }
        _scene.SelectedIndex = index;
        RefreshWatch();
        _scene.SelectedIndexChanged += (_, _) => RefreshWatch();

        if (preset != null)
        {
            _name.Text = preset.Name;
            _start.Checked = preset.Start;
        }

        // 체형: 목록에서 고르기만. 목록에 없는 저장값은 항목으로 더해 그대로 보인다(명세 10 §3.4c)
        _body.Items.Add(new BodyChoice("", null));
        foreach (var c in _characters) _body.Items.Add(new BodyChoice(c.Id, c));
        var wantBody = preset?.Character ?? "";
        if (wantBody != "" && !_characters.Any(c => c.Id == wantBody)) _body.Items.Add(new BodyChoice(wantBody, null, Matching.Unmatched(characters?.Select(c => c.Id), wantBody)));
        _body.SelectedIndex = Math.Max(0, _body.Items.Cast<BodyChoice>().ToList().FindIndex(b => b.Id == wantBody));
        _motion.Controls.Add(_tracking);
        _motion.Controls.Add(_animator);
        _motion.Controls.Add(_gesture);
        _gesture.Checked = preset?.Gesture ?? true;
        _tracking.CheckedChanged += (_, _) => _gesture.Enabled = _tracking.Checked;   // 애니메이터면 비활성, 값은 유지(§3.4h)
        _filling = true;
        RefreshOutfits(preset?.Outfit ?? "", preset?.ColorPresetId ?? "", keepUnknown: true);
        RefreshMotion(VishamosMotion.Normalize(preset?.Motion));
        RefreshWeapons(preset?.KeepWeapon ?? false, preset?.Weapon, preset?.SubWeapon, keepUnknown: true);
        _filling = false;
        _body.SelectedIndexChanged += (_, _) =>
        {
            _filling = true;
            RefreshOutfits(SelectedOutfit.Outfit, SelectedOutfit.PresetId, keepUnknown: false);   // 새 체형에 없는 색 프리셋은 같은 의상의 원본, 그 의상도 없으면 "(현재 유지)"(명세 10 §3.4c·§3.4g)
            RefreshMotion(_animator.Checked ? VishamosMotion.Animator : VishamosMotion.Tracking);
            RefreshWeapons(KeepWeapon, SelectedValue(_main),SelectedValue(_sub), keepUnknown: false);   // 새 체형에 없는 무기는 맨손·없음(명세 10 §3.4c)
            _filling = false;
        };
        _main.SelectedIndexChanged += (_, _) =>
        {
            if (_filling) return;
            _filling = true;
            RefreshSub(SelectedValue(_sub), keepUnknown: true);
            _filling = false;
        };

        // 공간: "(현재 유지)", 공간 id(원본), 공간 id 바로 아래 `공간 › 프리셋`(명세 12 §5.5a). 목록에 없는 저장값은 항목으로 더해 유지한다
        var spaceItems = new List<SpaceChoice> { new("", "", NoChange) };
        foreach (var s in spaces ?? [])
        {
            spaceItems.Add(new SpaceChoice(s.Id, "", s.Id));
            foreach (var sp in spaceBook?.PresetsOf(s.Id) ?? []) spaceItems.Add(new SpaceChoice(s.Id, sp.Id, $"{s.Id} › {sp.Name}"));
        }
        var wantSpace = preset?.Space ?? "";
        var wantSpacePreset = preset?.SpacePresetId ?? "";
        var spaceMissing = Matching.Unmatched(spaces?.Select(s => s.Id), wantSpace);   // §3.1b
        if (wantSpace != "" && wantSpacePreset != "" && spaceBook?.Find(wantSpacePreset) is { } known && known.Space == wantSpace
            && !spaceItems.Any(x => x.PresetId == wantSpacePreset))
            spaceItems.Add(new SpaceChoice(wantSpace, wantSpacePreset, Matching.Label($"{wantSpace} › {known.Name}", spaceMissing)));
        if (wantSpace != "" && !spaceItems.Any(x => x.Space == wantSpace && x.PresetId == ""))
            spaceItems.Add(new SpaceChoice(wantSpace, "", Matching.Label(wantSpace, spaceMissing)));
        _space.Items.AddRange(spaceItems.Cast<object>().ToArray());
        var spaceIndex = spaceItems.FindIndex(x => x.Space == wantSpace && x.PresetId == wantSpacePreset);
        if (spaceIndex < 0) spaceIndex = spaceItems.FindIndex(x => x.Space == wantSpace && x.PresetId == "");   // 가리키는 공간 프리셋이 없으면 원본
        _space.SelectedIndex = Math.Max(0, spaceIndex);

        AddRow(layout, "이름", _name);
        AddRow(layout, "OBS 장면", _scene);
        AddRow(layout, "감시 장면", _watch);
        AddRow(layout, "체형", _body);
        AddRow(layout, "움직임", _motion);
        AddRow(layout, "주무기", _main);
        AddRow(layout, "보조무기", _sub);
        if (_showOutfit) AddRow(layout, "의상", _outfit);
        AddRow(layout, "공간", _space);
        layout.Controls.Add(new Label());
        layout.Controls.Add(_start);

        var ok = new Button { Text = "확인", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(3, 12, 3, 3) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        if (preset != null)
        {
            var delete = new Button { Text = "삭제", AutoSize = true };
            delete.Click += (_, _) =>
            {
                if (MessageBox.Show(this, $"프리셋 '{preset.Name}'을(를) 삭제할까요?", "프리셋",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                    DialogResult = DialogResult.Abort;
            };
            buttons.Controls.Add(delete);
            var copy = new Button { Text = "복사", AutoSize = true, DialogResult = DialogResult.Retry };
            buttons.Controls.Add(copy);
        }
        layout.Controls.Add(buttons);
        layout.SetColumnSpan(buttons, 2);

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(layout);

        FormClosing += (_, e) =>
        {
            if (DialogResult is not (DialogResult.OK or DialogResult.Retry)) return;
            if (_name.Text.Trim() == "")
            {
                MessageBox.Show(this, "이름을 입력하세요.", "프리셋", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        };
    }

    bool IsGameScene(string uuid) => uuid != "" && _sceneSettings.TryGetValue(uuid, out var s) && s.Kind == ObsSceneKind.Game;

    /// <summary>고른 장면이 게임이면 감시 장면 칸을 켜고, 아니면 끈다(명세 10 §3.4). 처음 값은 처음 열 때 같은 장면이면 저장값, 아니면 그 게임 장면에 지금 연결된 감시 장면</summary>
    void RefreshWatch()
    {
        _watch.Items.Clear();
        var uuid = (_scene.SelectedItem as SceneChoice)?.Uuid ?? "";
        _watch.Enabled = IsGameScene(uuid);
        _watch.Items.Add(new SceneChoice("", NoChange));
        var wanted = "";
        if (_watch.Enabled)
        {
            foreach (var w in _watchers) _watch.Items.Add(new SceneChoice(w.Uuid, w.Name));
            wanted = uuid == _initialSceneUuid ? _initialWatchUuid : _sceneSettings[uuid].Watch ?? "";
            if (wanted != "" && !_watchers.Any(w => w.Uuid == wanted) && _sceneSettings.TryGetValue(wanted, out var known))
                _watch.Items.Add(new SceneChoice(wanted, known.Name));   // OBS에 연결돼 있지 않아도 저장된 값은 보인다
        }
        var index = 0;
        for (var i = 1; i < _watch.Items.Count; i++)
            if (((SceneChoice)_watch.Items[i]!).Uuid == wanted) index = i;
        _watch.SelectedIndex = index;
    }

    /// <summary>고른 체형의 목록 항목. 없음·목록에 없는 저장값이면 null</summary>
    VishamosCharacter? CurrentCharacter => (_body.SelectedItem as BodyChoice)?.Source;

    static string? SelectedValue(ComboBox box) => (box.SelectedItem as WeaponChoice)?.Value;

    /// <summary>주무기 칸이 "(현재 유지)"인지. 주무기와 보조무기를 함께 바꾸지 않는다(명세 10 §1.3e)</summary>
    bool KeepWeapon => _main.SelectedItem is WeaponChoice { Keep: true };

    /// <summary>고른 의상 항목. "(현재 유지)"이면 Outfit·PresetId가 모두 ""</summary>
    OutfitChoice SelectedOutfit => _outfit.SelectedItem as OutfitChoice ?? new OutfitChoice("", "", NoChange);

    /// <summary>고른 체형이 지원하지 않는 움직임은 끄고 지원하는 쪽을 고른다. 체형이 비었거나 목록에 없으면 둘 다 켠다(명세 10 §3.4c)</summary>
    void RefreshMotion(string wanted)
    {
        var c = CurrentCharacter;
        _tracking.Enabled = c == null || c.Supports(VishamosMotion.Tracking);
        _animator.Enabled = c == null || c.Supports(VishamosMotion.Animator);
        var motion = VishamosMotion.Effective(wanted, c);
        _tracking.Checked = motion == VishamosMotion.Tracking;
        _animator.Checked = motion == VishamosMotion.Animator;
        _gesture.Enabled = _tracking.Checked;
    }

    /// <summary>
    /// 고른 체형의 의상 목록으로 바꾼다. 맨 위는 "(현재 유지)", 의상마다 원본과 그 의상의 색 프리셋(명세 10 §3.4g).
    /// 목록에 없는 값은 keepUnknown이거나 체형을 모를 때만 항목으로 더해 유지한다(§3.4c). 없는 색 프리셋은 같은 의상의 원본으로, 그 의상도 없으면 "(현재 유지)"
    /// </summary>
    void RefreshOutfits(string want, string wantPreset, bool keepUnknown)
    {
        var c = CurrentCharacter;
        var items = new List<OutfitChoice> { new("", "", NoChange) };
        if (c != null)
            foreach (var outfit in c.Outfits)
            {
                items.Add(new OutfitChoice(outfit, "", $"{outfit} (원본)"));
                foreach (var p in _colorPresets.Where(p => p.Character == c.Id && p.Outfit == outfit))
                    items.Add(new OutfitChoice(outfit, p.Id, $"{outfit} · {p.Name}"));
            }
        if (want != "" && (keepUnknown || c == null))
        {
            var missing = Matching.Unmatched(c?.Outfits, want);   // 체형이 목록에 있을 때만 판단한다(§3.1b)
            if (!items.Any(x => x.Outfit == want && x.PresetId == ""))
                items.Add(new OutfitChoice(want, "", Matching.Label($"{want} (원본)", missing)));
            if (wantPreset != "" && !items.Any(x => x.PresetId == wantPreset) && _colorPresets.FirstOrDefault(p => p.Id == wantPreset) is { } known)
                items.Add(new OutfitChoice(want, known.Id, Matching.Label($"{want} · {known.Name}", missing)));
        }
        _outfit.Items.Clear();
        _outfit.Items.AddRange(items.Cast<object>().ToArray());
        var index = items.FindIndex(x => x.Outfit == want && x.PresetId == wantPreset);
        if (index < 0) index = items.FindIndex(x => x.Outfit == want && x.PresetId == "");
        _outfit.SelectedIndex = want == "" ? 0 : Math.Max(0, index);
    }

    /// <summary>
    /// 체형의 sets로 주무기·보조무기 칸을 채운다(명세 10 §1.3d). 목록에 없는 값은 keepUnknown이거나 체형을 모를 때(없음·목록에 없음·Vishamos 꺼짐) 항목으로 더해 유지하고,
    /// 아니면 맨손·없음으로 바꾼다(§3.4c).
    /// </summary>
    void RefreshWeapons(bool keepWeapon, string? main, string? sub, bool keepUnknown)
    {
        var c = CurrentCharacter;
        var keep = keepUnknown || c == null;
        _main.Items.Clear();
        _main.Items.Add(new WeaponChoice(null, NoChange, Keep: true));
        _main.Items.Add(new WeaponChoice(null, "맨손"));
        foreach (var s in WeaponCombos.MainSets(c).Where(s => s.Weapon != null))
            if (!_main.Items.Cast<WeaponChoice>().Any(x => x.Value == s.Weapon)) _main.Items.Add(new WeaponChoice(s.Weapon, s.Name));
        if (keepWeapon) _main.SelectedIndex = 0;
        else SelectWeapon(_main, main, keep, c != null);
        RefreshSub(sub, keep);
    }

    /// <summary>보조무기 칸: 주무기가 "(현재 유지)"이면 끄고 같은 글자로, 고른 주무기의 allow_sub가 false면 끄고 "없음"으로 둔다</summary>
    void RefreshSub(string? sub, bool keepUnknown)
    {
        if (KeepWeapon)
        {
            _sub.Items.Clear();
            _sub.Items.Add(new WeaponChoice(null, NoChange, Keep: true));
            _sub.SelectedIndex = 0;
            _sub.Enabled = false;
            return;
        }
        var c = CurrentCharacter;
        var mainValue = SelectedValue(_main);
        var mainSet = mainValue == null ? null : WeaponCombos.MainSets(c).FirstOrDefault(s => s.Weapon == mainValue);
        var allowed = mainSet is not { AllowSub: false };
        _sub.Items.Clear();
        _sub.Items.Add(new WeaponChoice(null, "없음"));
        _sub.Enabled = allowed;
        if (allowed)
        {
            foreach (var s in WeaponCombos.SubSets(c))
                if (!_sub.Items.Cast<WeaponChoice>().Any(x => x.Value == s.Weapon)) _sub.Items.Add(new WeaponChoice(s.Weapon, s.Name));
            SelectWeapon(_sub, sub, keepUnknown, c != null);
        }
        else _sub.SelectedIndex = 0;
    }

    /// <param name="judge">고른 체형이 목록에 있어 무기 목록을 안다. 목록에 없는 저장값에 "매칭 안 됨"을 붙인다(§3.1b)</param>
    static void SelectWeapon(ComboBox box, string? want, bool keepUnknown, bool judge)
    {
        var items = box.Items.Cast<WeaponChoice>().ToList();
        var index = items.FindIndex(x => !x.Keep && x.Value == want);
        if (index < 0 && want != null && keepUnknown)
        {
            box.Items.Add(new WeaponChoice(want, Matching.Label(want, judge)));
            index = box.Items.Count - 1;
        }
        box.SelectedIndex = index >= 0 ? index : items.FindIndex(x => !x.Keep && x.Value == null);   // 맨손·없음
    }

    static void AddRow(TableLayoutPanel layout, string label, Control input)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 9, 3) });
        layout.Controls.Add(input);
    }

    /// <summary>입력한 값을 프리셋에 넣는다(확인·복사로 닫았을 때 부른다). "시작 시"는 호출한 쪽이 다른 프리셋과 맞춘다.</summary>
    public void WriteTo(PresetSetting preset)
    {
        preset.Name = _name.Text.Trim();
        var scene = _scene.SelectedItem as SceneChoice;
        preset.SceneUuid = scene?.Uuid ?? "";
        preset.SceneName = scene is { Uuid: not "" } ? scene.Name : "";
        preset.WatchUuid = _watch.Enabled ? (_watch.SelectedItem as SceneChoice)?.Uuid ?? "" : "";
        preset.Character = (_body.SelectedItem as BodyChoice)?.Id ?? "";
        preset.Motion = _animator.Checked ? VishamosMotion.Animator : VishamosMotion.Tracking;
        preset.Gesture = _gesture.Checked;
        preset.KeepWeapon = KeepWeapon;
        preset.Weapon = SelectedValue(_main);
        preset.SubWeapon = _sub.Enabled ? SelectedValue(_sub) : null;
        if (_showOutfit)   // 칸이 숨겨져 있으면 저장된 의상과 색 프리셋을 그대로 둔다(명세 10 §3.4b)
        {
            preset.Outfit = SelectedOutfit.Outfit;
            preset.ColorPresetId = SelectedOutfit.PresetId;
        }
        var space = _space.SelectedItem as SpaceChoice;
        preset.Space = space?.Space ?? "";
        preset.SpacePresetId = space?.PresetId ?? "";
        preset.Start = _start.Checked;
    }
}
