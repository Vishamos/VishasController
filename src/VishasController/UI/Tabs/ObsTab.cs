using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// OBS 탭: 위에 연결 상태(색 점 + 글자)와 "⚙ 연결 설정"(명세 08 §2.1·§2.5).
/// 장면 전환·마이크·녹음 자리는 아직 비활성(명세 03 §3.4).
/// </summary>
public sealed class ObsTab : UserControl
{
    readonly Label _dot = new() { Text = "●", AutoSize = true, Margin = new Padding(3, 6, 0, 3) };
    readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 12, 3) };

    /// <summary>"⚙ 연결 설정"을 눌렀을 때</summary>
    public event Action? SettingsClicked;

    public ObsTab()
    {
        var scenes = new GroupBox { Text = "장면", Dock = DockStyle.Fill };
        scenes.Controls.Add(new ListBox { Dock = DockStyle.Fill, Enabled = false });
        var sceneButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        sceneButtons.Controls.Add(new Button { Text = "전환", AutoSize = true, Enabled = false });
        scenes.Controls.Add(sceneButtons);

        var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        controls.Controls.Add(new CheckBox { Text = "마이크 음소거", Appearance = Appearance.Button, AutoSize = true, Enabled = false });
        controls.Controls.Add(new Button { Text = "녹음 시작", AutoSize = true, Enabled = false });
        controls.Controls.Add(new Label { Text = "방송 상태: -", AutoSize = true, Enabled = false, Margin = new Padding(12, 8, 3, 3) });

        var settings = new Button { Text = "⚙ 연결 설정", AutoSize = true };
        settings.Click += (_, _) => SettingsClicked?.Invoke();
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        top.Controls.Add(_dot);
        top.Controls.Add(_status);
        top.Controls.Add(settings);

        Controls.Add(scenes);
        Controls.Add(controls);
        Controls.Add(top);   // 나중에 넣은 것이 먼저 배치되어 맨 위에 온다

        SetLink(ObsLink.Disconnected);
    }

    /// <summary>연결 상태를 점과 글자로 보인다.</summary>
    public void SetLink(ObsLink link)
    {
        var (health, text) = link switch
        {
            ObsLink.Connected => (Health.Ok, "연결됨"),
            ObsLink.Connecting => (Health.Warning, "연결 중"),
            _ => (Health.Error, "연결 안 됨"),
        };
        _dot.ForeColor = TrayIcons.ColorOf(health);
        _status.Text = text;
    }
}
