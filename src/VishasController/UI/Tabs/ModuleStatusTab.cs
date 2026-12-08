namespace VishasController.UI.Tabs;

/// <summary>
/// 시냅스 › 상태 하위 탭: 모듈 줄 3개(시냅스 ⏻ ⚙️ / 바디·페이스 ⏻ ▶️ ⚙️).
/// 바디·페이스 점은 서버가 알려 주는 기기 연결 상태로 칠하고(명세 03 §2.6) 상태 글자는 비운다(§2.10).
/// 시냅스가 등록됐을 때만 시냅스 줄 아래에 들여 써서 보인다(명세 02 §3.1).
/// </summary>
public sealed class ModuleStatusTab : UserControl
{
    const int ChildIndent = 24;   // 바디·페이스 줄 들여쓰기(px)

    readonly ModuleRow _synapse;
    readonly ModuleRow _body;
    readonly ModuleRow _face;

    /// <summary>모듈 줄의 ⚙️를 눌렀을 때</summary>
    public event Action<Module>? SettingsClicked;

    /// <summary>모듈 줄의 ⏻를 눌렀을 때</summary>
    public event Action<Module>? RunClicked;

    /// <summary>모듈 줄의 ▶️/⏹️를 눌렀을 때</summary>
    public event Action<Module>? ToggleClicked;

    public ModuleStatusTab()
    {
        Padding = new Padding(6);
        _synapse = AddRow(Module.Synapse, hasToggle: false, TrayIcons.ColorOf(Health.Warning));
        _synapse.SetState(Health.Warning, "-");
        _body = AddRow(Module.Body, hasToggle: true, TrayIcons.PendingColor);
        _face = AddRow(Module.Face, hasToggle: true, TrayIcons.PendingColor);
        foreach (var row in new[] { _body, _face })
        {
            row.Padding = new Padding(ChildIndent, 0, 0, 0);   // Dock 배치는 Margin을 무시하므로 Padding으로 들여 쓴다
            row.Visible = false;
        }
    }

    ModuleRow AddRow(Module module, bool hasToggle, Color dot)
    {
        var row = new ModuleRow(module, hasToggle, dot) { Dock = DockStyle.Top };
        row.SettingsClicked += () => SettingsClicked?.Invoke(module);
        row.RunClicked += () => RunClicked?.Invoke(module);
        row.ToggleClicked += () => ToggleClicked?.Invoke(module);
        Controls.Add(row);
        row.BringToFront();   // Dock=Top은 나중에 넣은 것이 위로 가므로 순서를 맞춘다
        return row;
    }

    /// <summary>바디·페이스 줄 점을 바꾼다(상태 글자는 비움, 명세 03 §2.10).</summary>
    public void SetDevices(Health body, Health face)
    {
        _body.SetState(body, "");
        _face.SetState(face, "");
    }

    /// <summary>바디 줄 ▶️/⏹️ 모양과 활성 여부를 바꾼다(명세 05 §6.2).</summary>
    public void SetBodyToggle(bool on, bool enabled) => _body.SetToggle(on, enabled);

    /// <summary>시냅스 줄의 점·상태 글자·⏻를 바꾸고, 등록 여부에 따라 바디·페이스 줄을 보이거나 숨긴다.</summary>
    public void SetSynapse(Health health, string text, bool registered, bool runEnabled)
    {
        _synapse.SetState(health, text);
        _synapse.SetRunMode(shutdown: registered);   // 등록 뒤 ⏻는 서버 끄기(명세 05 §1.1)
        _synapse.SetRunEnabled(runEnabled);
        _body.Visible = registered;
        _face.Visible = registered;
    }
}
