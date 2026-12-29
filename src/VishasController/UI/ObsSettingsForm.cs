namespace VishasController.UI;

/// <summary>
/// OBS 연결 설정 창(모달, 명세 08 §2.1). 주소와 스크린샷 폴더(명세 15 §5.2a)를 입력한다. 비밀번호는 .env에 사용자가 직접 적고
/// 이 창은 위치 안내와 폴더 열기만 한다(명세 08 §2.1·§2.3).
/// </summary>
public sealed class ObsSettingsForm : Form
{
    readonly TextBox _url;
    readonly TextBox _screenshotFolder;

    public string Url => _url.Text.Trim();

    /// <summary>""은 정하지 않음. [확인]으로 닫혔으면 전체 경로다</summary>
    public string ScreenshotFolder => _screenshotFolder.Text.Trim();

    public ObsSettingsForm(string url, string screenshotFolder)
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
        _url = new HalfWidthTextBox { Text = url, Dock = DockStyle.Fill };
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

        layout.Controls.Add(new Label { Text = "스크린샷 폴더 (비우면 저장하지 않음)", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
        _screenshotFolder = new HalfWidthTextBox { Text = screenshotFolder, Dock = DockStyle.Fill };
        layout.Controls.Add(_screenshotFolder);
        var browse = new Button { Text = "찾아보기", AutoSize = true };
        browse.Click += (_, _) =>
        {
            // 지금 값을 시작 위치로 주지 않는다: 꺼진 PC의 네트워크 경로면 창이 멈춘다
            using var picker = new FolderBrowserDialog { Description = "스크린샷 폴더", UseDescriptionForTitle = true };
            if (picker.ShowDialog(this) == DialogResult.OK) _screenshotFolder.Text = picker.SelectedPath;
        };
        var openScreenshots = new Button { Text = "스크린샷 폴더 열기", AutoSize = true };
        openScreenshots.Click += async (_, _) => await OpenScreenshotFolderAsync(openScreenshots);
        var folderButtons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        folderButtons.Controls.Add(browse);
        folderButtons.Controls.Add(openScreenshots);
        layout.Controls.Add(folderButtons);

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
            else if (ScreenshotFolder != "" && !Path.IsPathFullyQualified(ScreenshotFolder))
            {
                // 폴더가 있는지는 보지 않는다: 꺼진 PC의 네트워크 경로를 확인하면 화면이 멈춘다(명세 15 §5.2a)
                MessageBox.Show(this, @"스크린샷 폴더는 C:\폴더 나 \\PC이름\폴더 처럼 전체 경로로 넣어야 합니다.", "OBS 연결 설정",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        };
    }

    /// <summary>입력 칸의 폴더를 탐색기로 연다. 폴더인지 보는 일은 백그라운드에서 한다(응답 없는 네트워크 경로)</summary>
    async Task OpenScreenshotFolderAsync(Button button)
    {
        var folder = ScreenshotFolder;
        button.Enabled = false;
        var opened = false;
        try
        {
            // 폴더일 때만 연다: 탐색기에 파일 경로를 주면 그 파일이 실행된다
            if (Path.IsPathFullyQualified(folder) && await Task.Run(() => Directory.Exists(folder)).WaitAsync(TimeSpan.FromSeconds(10)))
                opened = ServerProcess.OpenExplorer(folder) == null;
        }
        catch (Exception) { /* 시간 초과 등. 아래에서 알린다(예외 글자에는 경로가 들어갈 수 있음) */ }
        if (IsDisposed) return;
        button.Enabled = true;
        if (!opened) MessageBox.Show(this, "폴더를 열지 못했습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
