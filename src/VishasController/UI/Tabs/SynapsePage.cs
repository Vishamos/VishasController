namespace VishasController.UI.Tabs;

/// <summary>
/// 시냅스 탭: 하위 탭 3개(상태, 프리셋, 단축키). 하위 탭에는 점이 없다.
/// </summary>
public sealed class SynapsePage : UserControl
{
    readonly ModuleStatusTab _status = new();
    readonly PresetTab _presets = new();

    /// <summary>상태 하위 탭 모듈 줄의 ⚙️를 눌렀을 때</summary>
    public event Action<Module>? SettingsClicked;

    /// <summary>상태 하위 탭 모듈 줄의 ⏻를 눌렀을 때</summary>
    public event Action<Module>? RunClicked;

    /// <summary>상태 하위 탭 모듈 줄의 ▶️/⏹️를 눌렀을 때</summary>
    public event Action<Module>? ToggleClicked;

    /// <summary>프리셋 하위 탭 줄의 ⚙️를 눌렀을 때</summary>
    public event Action<PresetSetting>? PresetEditClicked;

    /// <summary>프리셋 하위 탭 줄의 키 편집 버튼을 눌렀을 때</summary>
    public event Action<PresetSetting>? PresetKeyEditClicked;

    /// <summary>프리셋 하위 탭 줄의 ▶를 눌렀을 때</summary>
    public event Action<PresetSetting>? PresetApplyClicked;

    /// <summary>프리셋 하위 탭의 "+ 프리셋 추가"를 눌렀을 때</summary>
    public event Action? PresetAddClicked;

    /// <summary>프리셋 줄의 ☆를 눌렀을 때</summary>
    public event Action? FavoriteChanged;

    readonly TabControl _tabs = new() { Dock = DockStyle.Fill };

    /// <summary>"프리셋" 하위 탭을 고른다(덱의 ⚙)</summary>
    public void ShowPresets() => _tabs.SelectedIndex = 1;

    public SynapsePage()
    {
        var tabs = _tabs;
        AddPage(tabs, "상태", _status);
        AddPage(tabs, "프리셋", _presets);
        AddPage(tabs, "단축키", new HotkeyTab());
        Controls.Add(tabs);

        _status.SettingsClicked += m => SettingsClicked?.Invoke(m);
        _status.RunClicked += m => RunClicked?.Invoke(m);
        _status.ToggleClicked += m => ToggleClicked?.Invoke(m);
        _presets.EditClicked += p => PresetEditClicked?.Invoke(p);
        _presets.KeyEditClicked += p => PresetKeyEditClicked?.Invoke(p);
        _presets.ApplyClicked += p => PresetApplyClicked?.Invoke(p);
        _presets.AddClicked += () => PresetAddClicked?.Invoke();
        _presets.FavoriteChanged += () => FavoriteChanged?.Invoke();
    }

    /// <summary>프리셋 하위 탭 목록을 다시 그린다(명세 10 §3.1).</summary>
    /// <summary>프리셋 줄의 공간 글자를 만드는 함수(명세 12 §5.5c)</summary>
    public void SetSpaceText(Func<PresetSetting, string> text) => _presets.SpaceText = text;

    public void SetCharacterIds(IReadOnlyList<string>? ids) => _presets.SetCharacterIds(ids);

    public void SetSpaceIds(IReadOnlyList<string>? ids) => _presets.SetSpaceIds(ids);

    public void SetPresets(IReadOnlyList<PresetSetting> presets, PresetSetting? lastApplied, Func<PresetSetting, bool> keyEditEnabled) =>
        _presets.SetPresets(presets, lastApplied, keyEditEnabled);

    static void AddPage(TabControl tabs, string title, UserControl content)
    {
        content.Dock = DockStyle.Fill;
        var page = new TabPage(title) { UseVisualStyleBackColor = true };
        page.Controls.Add(content);
        tabs.TabPages.Add(page);
    }

    /// <summary>상태 하위 탭의 바디·페이스 줄 점을 바꾼다.</summary>
    public void SetDevices(Health body, Health face) => _status.SetDevices(body, face);

    /// <summary>상태 하위 탭의 바디 줄 ▶️/⏹️를 바꾼다.</summary>
    public void SetBodyToggle(bool on, bool enabled) => _status.SetBodyToggle(on, enabled);

    /// <summary>상태 하위 탭의 시냅스 줄과 바디·페이스 줄 표시를 바꾼다.</summary>
    public void SetSynapse(Health health, string text, bool registered, bool runEnabled) =>
        _status.SetSynapse(health, text, registered, runEnabled);
}
