using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 프리셋 편집 창(모달, 명세 10 §3.4). 이름, OBS 장면, 캐릭터·게임·의상(글자 칸), "시작 시", 삭제.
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
    readonly TextBox _character = new() { Dock = DockStyle.Fill };
    readonly TextBox _game = new() { Dock = DockStyle.Fill };
    readonly TextBox _outfit = new() { Dock = DockStyle.Fill };
    readonly CheckBox _start = new() { Text = "시작 시", AutoSize = true };

    /// <param name="preset">고칠 프리셋. 새로 추가하면 null</param>
    /// <param name="scenes">지금 OBS에서 받은 장면 목록(연결이 없으면 비어 있다)</param>
    public PresetEditForm(PresetSetting? preset, IReadOnlyList<ObsSceneInfo> scenes)
    {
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

        if (preset != null)
        {
            _name.Text = preset.Name;
            _character.Text = preset.Character;
            _game.Text = preset.Game ?? "";
            _outfit.Text = preset.Outfit;
            _start.Checked = preset.Start;
        }

        AddRow(layout, "이름", _name);
        AddRow(layout, "OBS 장면", _scene);
        AddRow(layout, "캐릭터", _character);
        AddRow(layout, "게임 (비워도 됨)", _game);
        AddRow(layout, "의상", _outfit);
        layout.Controls.Add(new Label(), 0, 5);
        layout.Controls.Add(_start, 1, 5);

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
        layout.Controls.Add(buttons, 0, 6);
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
        preset.Character = _character.Text.Trim();
        preset.Game = _game.Text.Trim() is { Length: > 0 } g ? g : null;
        preset.Outfit = _outfit.Text.Trim();
        preset.Start = _start.Checked;
    }
}
