using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 프리셋 편집 창(모달, 명세 10 §3.4). 이름, OBS 장면, 감시 장면(게임 장면일 때만), 캐릭터·의상(목록에서 고르거나 직접 입력), 게임(글자 칸), 공간(목록 또는 직접 입력, 비우면 바꾸지 않음), "시작 시", 삭제.
/// 새로 추가할 때는 삭제 버튼을 숨긴다. 삭제하면 DialogResult.Abort로 닫힌다.
/// </summary>
public sealed class PresetEditForm : Form
{
    sealed record SceneChoice(string Uuid, string Name)
    {
        public override string ToString() => Name;
    }

    readonly TextBox _name = new() { Dock = DockStyle.Fill };
    readonly ComboBox _scene = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox _character = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
    readonly ComboBox _watch = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly IReadOnlyDictionary<string, ObsSceneSetting> _sceneSettings;
    readonly IReadOnlyList<ObsSceneInfo> _watchers;
    readonly string _initialSceneUuid;
    readonly string _initialWatchUuid;
    readonly TextBox _game = new() { Dock = DockStyle.Fill };
    readonly ComboBox _outfit = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
    readonly ComboBox _space = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
    const string NoSpace = "(바꾸지 않음)";   // 공간 칸의 빈 값 항목(명세 10 §3.4)
    readonly IReadOnlyList<CharacterChoice> _characters;

    /// <summary>캐릭터 목록 항목. 보이는 글자는 `id (대화)`/`id (게임)`, 저장·전송은 Id만(명세 10 §3.4)</summary>
    sealed record CharacterChoice(VishamosCharacter Source)
    {
        public string Id => Source.Id;
        public override string ToString() => $"{Source.Id} ({(Source.IsGame ? "게임" : "대화")})";
    }

    readonly CheckBox _start = new() { Text = "시작 시", AutoSize = true };

    /// <param name="preset">고칠 프리셋. 새로 추가하면 null</param>
    /// <param name="scenes">지금 OBS에서 받은 장면 목록(연결이 없으면 비어 있다)</param>
    /// <param name="characters">Vishamos 캐릭터 목록. 연결이 없어 받지 못했으면 null(직접 입력만 된다)</param>
    /// <param name="spaces">Vishamos 공간 목록. 연결이 없어 받지 못했으면 null(직접 입력만 된다)</param>
    /// <param name="sceneSettings">장면 종류·감시 장면 연결(명세 08 §3.6). 감시 장면 칸이 쓴다</param>
    /// <param name="watchers">감시용 장면 목록(감시 장면 칸의 항목)</param>
    public PresetEditForm(PresetSetting? preset, IReadOnlyList<ObsSceneInfo> scenes, IReadOnlyList<VishamosCharacter>? characters = null,
        IReadOnlyDictionary<string, ObsSceneSetting>? sceneSettings = null, IReadOnlyList<ObsSceneInfo>? watchers = null,
        IReadOnlyList<VishamosSpace>? spaces = null)
    {
        _sceneSettings = sceneSettings ?? new Dictionary<string, ObsSceneSetting>();
        _watchers = watchers ?? [];
        _initialSceneUuid = preset?.SceneUuid ?? "";
        _initialWatchUuid = preset?.WatchUuid ?? "";
        _characters = (characters ?? []).Select(c => new CharacterChoice(c)).ToList();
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

        _scene.Items.Add(new SceneChoice("", "(없음)"));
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
            _character.Text = DisplayOf(preset.Character);
            _game.Text = preset.Game ?? "";
            _outfit.Text = preset.Outfit;
            _space.Text = preset.Space == "" ? NoSpace : preset.Space;
            _start.Checked = preset.Start;
        }

        AddRow(layout, "이름", _name);
        AddRow(layout, "OBS 장면", _scene);
        AddRow(layout, "감시 장면", _watch);
        _character.Items.AddRange(_characters.Cast<object>().ToArray());
        RefreshOutfits();
        _character.TextChanged += (_, _) => RefreshOutfits();
        AddRow(layout, "캐릭터", _character);
        AddRow(layout, "게임 (비워도 됨)", _game);
        AddRow(layout, "의상", _outfit);
        _space.Items.Add(NoSpace);
        foreach (var s in spaces ?? []) _space.Items.Add(s.Id);
        if (preset == null) _space.Text = NoSpace;
        AddRow(layout, "공간", _space);
        layout.Controls.Add(new Label(), 0, 7);
        layout.Controls.Add(_start, 1, 7);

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
        }
        layout.Controls.Add(buttons, 0, 8);
        layout.SetColumnSpan(buttons, 2);

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(layout);

        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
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
        _watch.Items.Add(new SceneChoice("", "(바꾸지 않음)"));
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

    /// <summary>목록에 있는 캐릭터 id면 `id (대화)` 꼴로, 없으면 그대로(목록에 없는 저장값도 보인다)</summary>
    string DisplayOf(string id) => _characters.FirstOrDefault(c => c.Id == id)?.ToString() ?? id;

    /// <summary>칸의 글자를 캐릭터 id로 되돌린다. 목록 항목의 보이는 글자면 id, 아니면 직접 입력한 글자</summary>
    string CharacterId()
    {
        var text = _character.Text.Trim();
        return _characters.FirstOrDefault(c => c.ToString() == text)?.Id ?? text;
    }

    /// <summary>고른 캐릭터의 의상 목록으로 바꾼다. 입력한 의상 글자는 유지한다</summary>
    void RefreshOutfits()
    {
        var id = CharacterId();
        var text = _outfit.Text;
        _outfit.Items.Clear();
        if (_characters.FirstOrDefault(c => c.Id == id) is { } c)
            _outfit.Items.AddRange(c.Source.Outfits.Cast<object>().ToArray());
        _outfit.Text = text;
    }

    static void AddRow(TableLayoutPanel layout, string label, Control input)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 9, 3) });
        layout.Controls.Add(input);
    }

    /// <summary>입력한 값을 프리셋에 넣는다(확인으로 닫았을 때 부른다). "시작 시"는 호출한 쪽이 다른 프리셋과 맞춘다.</summary>
    public void WriteTo(PresetSetting preset)
    {
        preset.Name = _name.Text.Trim();
        var scene = _scene.SelectedItem as SceneChoice;
        preset.SceneUuid = scene?.Uuid ?? "";
        preset.SceneName = scene is { Uuid: not "" } ? scene.Name : "";
        preset.WatchUuid = _watch.Enabled ? (_watch.SelectedItem as SceneChoice)?.Uuid ?? "" : "";
        preset.Character = CharacterId();
        preset.Game = _game.Text.Trim() is { Length: > 0 } g ? g : null;
        preset.Outfit = _outfit.Text.Trim();
        preset.Space = _space.Text.Trim() is { Length: > 0 } sp && sp != NoSpace ? sp : "";
        preset.Start = _start.Checked;
    }
}
