using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// OBS 탭의 "방송" 하위 탭(명세 14 §1.1). 이번에는 마이크 입력 선택과 음소거 토글(§3.1·§3.7)만 있다.
/// 방송 정보(치지직 상태·제목·카테고리, §2)는 이 아래에 붙는다.
/// </summary>
public sealed class ObsBroadcastPage : UserControl
{
    sealed record Choice(string Uuid, string Name, string Text)
    {
        public override string ToString() => Text;
    }

    readonly ComboBox _mic = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    readonly CheckBox _mute = new() { Text = "마이크 음소거", Appearance = Appearance.Button, AutoSize = true, Enabled = false };
    readonly Label _state = new() { AutoSize = true, Margin = new Padding(12, 8, 3, 3) };
    IReadOnlyList<ObsInputInfo> _inputs = [];
    string _uuid = "";
    string _name = "";
    bool _muted;
    bool _updating;   // 코드가 콤보 상자를 채우는 동안 선택 이벤트를 무시한다

    /// <summary>마이크 입력 드롭다운을 열 때(목록을 새로 받는다, 명세 14 §3.1)</summary>
    public event Action? MicListRequested;

    /// <summary>마이크 입력을 골랐을 때(inputUuid, 이름). 고르지 않음은 ("", "")</summary>
    public event Action<string, string>? MicChosen;

    /// <summary>"마이크 음소거"를 눌렀을 때</summary>
    public event Action? MicToggleRequested;

    public ObsBroadcastPage()
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        row.Controls.Add(new Label { Text = "마이크 입력", AutoSize = true, Margin = new Padding(3, 7, 0, 3) });
        row.Controls.Add(_mic);
        row.SetFlowBreak(_mic, true);
        row.Controls.Add(_mute);
        row.Controls.Add(_state);
        Controls.Add(row);

        _mic.DropDown += (_, _) => MicListRequested?.Invoke();
        _mic.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || _mic.SelectedItem is not Choice c) return;
            MicChosen?.Invoke(c.Uuid, c.Name);
        };
        // 눌러도 모양은 OBS 이벤트가 올 때까지 그대로 둔다(§3.7)
        _mute.Click += (_, _) =>
        {
            _mute.Checked = _muted;
            MicToggleRequested?.Invoke();
        };
        Rebuild();
        SetMic(MicState.Unknown, "", "");
    }

    /// <summary>마이크 상태와 대상 입력을 화면에 맞춘다</summary>
    public void SetMic(MicState state, string uuid, string name)
    {
        _muted = state == MicState.Off;
        _mute.Checked = _muted;
        _mute.Enabled = state != MicState.Unknown;
        _state.Text = state switch { MicState.On => "켜짐", MicState.Off => "꺼짐 (음소거)", _ => "모름" };
        if (uuid == _uuid && name == _name) return;
        _uuid = uuid;
        _name = name;
        Rebuild();
    }

    /// <summary>드롭다운 목록을 새로 받은 것으로 바꾼다</summary>
    public void SetMicInputs(IReadOnlyList<ObsInputInfo> inputs)
    {
        _inputs = inputs;
        Rebuild();
    }

    void Rebuild()
    {
        _updating = true;
        try
        {
            _mic.Items.Clear();
            _mic.Items.Add(new Choice("", "", "(고르지 않음)"));
            foreach (var i in _inputs) _mic.Items.Add(new Choice(i.Uuid, i.Name, i.Name));
            var index = 0;
            for (var n = 1; n < _mic.Items.Count; n++)
                if (((Choice)_mic.Items[n]!).Uuid == _uuid) index = n;
            if (_uuid != "" && index == 0)
                index = _mic.Items.Add(new Choice(_uuid, _name, $"{_name} (찾을 수 없음)"));   // 저장된 대상이 목록에 없을 때도 보이게
            _mic.SelectedIndex = index;
        }
        finally { _updating = false; }
    }
}
