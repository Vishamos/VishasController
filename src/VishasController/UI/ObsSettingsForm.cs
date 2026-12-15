namespace VishasController.UI;

/// <summary>
/// OBS 연결 설정 창(모달, 명세 08 §2.1). 주소만 입력한다. 비밀번호는 .env에 사용자가 직접 적고
/// 이 창은 위치 안내와 폴더 열기만 한다(명세 08 §2.1·§2.3).
/// </summary>
public sealed class ObsSettingsForm : Form
{
    readonly TextBox _url;

    public string Url => _url.Text.Trim();

    public ObsSettingsForm(string url)
    {
        Text = "OBS 연결 설정";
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
            ColumnCount = 1,
            Padding = new Padding(9),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));

        layout.Controls.Add(new Label { Text = "OBS WebSocket 주소 (예: ws://127.0.0.1:4455)", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        _url = new TextBox { Text = url, Dock = DockStyle.Fill };
        layout.Controls.Add(_url);

        // 환경 변수를 풀지 않고 글자 그대로 표시한다(방송 화면에 사용자 이름이 나오지 않게)
        layout.Controls.Add(new Label
        {
            Text = @"비밀번호는 %LOCALAPPDATA%\VishaSTD\controller\.env 의 OBS_PASSWORD",
            AutoSize = true, MaximumSize = new Size(320, 0), Margin = new Padding(3, 12, 3, 3),
        });
        var openFolder = new Button { Text = "폴더 열기", AutoSize = true };
        openFolder.Click += (_, _) =>
        {
            // OpenFolder의 사유는 서버 폴더 기준 문구라 쓰지 않는다
            if (ServerProcess.OpenFolder(AppSettings.DirPath) != null)
                MessageBox.Show(this, "폴더를 열지 못했습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        layout.Controls.Add(openFolder);

        var ok = new Button { Text = "확인", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(3, 12, 3, 3) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons);

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(layout);

        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            if (!AppSettings.TryParseServerUrl(Url, out Uri _))
            {
                MessageBox.Show(this, "주소는 ws:// 또는 wss:// 로 시작해야 합니다.", "OBS 연결 설정",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        };
    }
}
