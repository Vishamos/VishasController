namespace VishasController.UI;

/// <summary>
/// 모듈 ⚙️ 설정 창(모달). 바디·페이스: 실행 경로, 자동 켜기, 자동 실행.
/// 시냅스: 서버 폴더(명세 03 §2.1)와 폴더 열기·비밀 값 입력, 서버 주소, 서버 자동 종료 시간, 서버 끄기(§4), 자동 실행.
/// 서버 값은 등록됐을 때만 바꿀 수 있다.
/// </summary>
public sealed class ModuleSettingsForm : Form
{
    readonly TextBox _path;
    readonly bool _isFolder;   // 시냅스는 실행 파일이 아니라 서버 폴더를 고른다
    readonly CheckBox? _autoActivate;
    readonly CheckBox _autoRun;
    readonly TextBox? _url;
    readonly NumericUpDown? _minutes;
    readonly Button? _shutdown;
    bool _registered;
    int? _loadedMinutes;   // 서버에서 받은 자동 종료 시간. 받기 전에는 null(칸 비활성)

    /// <summary>시냅스 창의 "서버 끄기"에서 확인 창까지 "예"를 눌렀을 때</summary>
    public event Action? ShutdownRequested;

    public string ExecutablePath => _path.Text.Trim();
    public bool AutoActivate => _autoActivate?.Checked ?? false;
    /// <summary>자동 실행 체크 값. 저장만 하고 실제 실행은 Proc-1.</summary>
    public bool AutoRun => _autoRun.Checked;
    /// <summary>시냅스 창에서만 쓴다. 다른 모듈은 빈 문자열.</summary>
    public string ServerUrl => _url?.Text.Trim() ?? "";
    /// <summary>서버에서 받은 값과 달라진 자동 종료 시간. 바뀌지 않았거나 지금 바꿀 수 없으면 null.</summary>
    public int? ChangedShutdownMinutes =>
        _minutes != null && _minutes.Enabled && _loadedMinutes is int loaded && (int)_minutes.Value != loaded
            ? (int)_minutes.Value : null;

    /// <param name="serverUrl">시냅스면 지금 서버 주소, 다른 모듈은 null(입력칸 없음)</param>
    /// <param name="registered">시냅스가 등록(🟢)됐는지. 서버 끄기·자동 종료 시간을 쓸 수 있는지 정한다</param>
    public ModuleSettingsForm(Module module, ModuleSettings current, string? serverUrl, bool registered = false)
    {
        _registered = registered;
        _isFolder = module == Module.Synapse;
        Text = $"{module.DisplayName()} 설정";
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
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        layout.Controls.Add(new Label { Text = _isFolder ? "서버 폴더" : "실행 경로", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        layout.SetColumnSpan(layout.Controls[^1], 2);
        _path = new TextBox { Text = current.Path, Dock = DockStyle.Fill };
        var browse = new Button { Text = "찾아보기…", AutoSize = true };
        browse.Click += (_, _) => Browse();
        layout.Controls.Add(_path);
        layout.Controls.Add(browse);

        if (_isFolder)
        {
            // 서버 폴더가 있을 때만 누를 수 있다(명세 03 §4.5). 입력칸 값을 바로 쓴다(저장 전이어도)
            var openFolder = new Button { Text = "서버 폴더 열기", AutoSize = true };
            openFolder.Click += (_, _) => ShowError(ServerProcess.OpenFolder(ExecutablePath));
            var setSecret = new Button { Text = "치지직 Client Secret 입력", AutoSize = true };
            setSecret.Click += (_, _) => ShowError(ServerProcess.RunSetSecret(ExecutablePath));
            void UpdateFolderButtons() => openFolder.Enabled = setSecret.Enabled = ServerProcess.IsUsableFolder(ExecutablePath);
            _path.TextChanged += (_, _) => UpdateFolderButtons();
            UpdateFolderButtons();

            var folderButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            folderButtons.Controls.Add(openFolder);
            folderButtons.Controls.Add(setSecret);
            layout.Controls.Add(folderButtons);
            layout.SetColumnSpan(folderButtons, 2);
        }

        if (module is Module.Body or Module.Face)
        {
            _autoActivate = new CheckBox { Text = "실행하면 기능도 켜기", Checked = current.AutoActivate, AutoSize = true, Margin = new Padding(3, 9, 3, 3) };
            layout.Controls.Add(_autoActivate);
            layout.SetColumnSpan(_autoActivate, 2);
        }

        if (serverUrl != null)
        {
            var label = new Label { Text = "서버 주소 (예: ws://<서버 PC IP>:4000)", AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
            layout.Controls.Add(label);
            layout.SetColumnSpan(label, 2);
            _url = new TextBox { Text = serverUrl, Dock = DockStyle.Fill };
            layout.Controls.Add(_url);
            layout.SetColumnSpan(_url, 2);

            var minutesLabel = new Label { Text = "컨트롤러가 꺼진 뒤 서버 자동 종료(분, 0 = 끄지 않음)", AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
            layout.Controls.Add(minutesLabel);
            layout.SetColumnSpan(minutesLabel, 2);
            _minutes = new NumericUpDown { Minimum = 0, Maximum = MaxShutdownMinutes, Width = 80, Enabled = false };
            layout.Controls.Add(_minutes);
            layout.SetColumnSpan(_minutes, 2);

            // 방송 중 잘못 누르면 채팅이 끊기므로 확인 창을 거친다(명세 03 §4.1)
            _shutdown = new Button { Text = "서버 끄기", AutoSize = true, Enabled = registered, Margin = new Padding(3, 12, 3, 3) };
            _shutdown.Click += (_, _) =>
            {
                var answer = MessageBox.Show(this, "서버를 끕니다. 방송 중이면 채팅을 받지 못하게 됩니다.\n서버를 끌까요?", "서버 끄기",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Yes) ShutdownRequested?.Invoke();
            };
            layout.Controls.Add(_shutdown);
            layout.SetColumnSpan(_shutdown, 2);
        }

        var autoRunText = module == Module.Synapse ? "컨트롤러가 켜지면 자동 실행" : "시냅스가 연결되면 자동 실행";
        _autoRun = new CheckBox { Text = autoRunText, Checked = current.AutoRun, AutoSize = true, Margin = new Padding(3, 9, 3, 3) };
        layout.Controls.Add(_autoRun);
        layout.SetColumnSpan(_autoRun, 2);

        var ok = new Button { Text = "확인", Width = 75, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "취소", Width = 75, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 12, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons);
        layout.SetColumnSpan(buttons, 2);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        FormClosing += (sender, e) =>
        {
            if (DialogResult == DialogResult.OK && _url != null && !AppSettings.TryParseServerUrl(ServerUrl, out _))
            {
                MessageBox.Show(this, "ws:// 또는 wss:// 로 시작하는 주소를 입력하세요.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        };
    }

    /// <summary>자동 종료 시간 칸의 한도(명세 03 §4.4)</summary>
    public const int MaxShutdownMinutes = 1440;

    /// <summary>시냅스 등록 여부가 바뀌었을 때. 등록이 풀리면 서버 값을 바꿀 수 없다.</summary>
    public void SetRegistered(bool registered)
    {
        _registered = registered;
        if (_shutdown != null) _shutdown.Enabled = registered;
        if (_minutes != null) _minutes.Enabled = registered && _loadedMinutes != null;
    }

    /// <summary>서버가 보낸 자동 종료 시간을 칸에 넣는다. 칸 범위(0∼1440) 밖이면 칸을 비활성으로 둔다.</summary>
    public void SetShutdownMinutes(int minutes)
    {
        if (_minutes == null) return;
        if (minutes < 0 || minutes > MaxShutdownMinutes)
        {
            _loadedMinutes = null;
            _minutes.Enabled = false;
            return;
        }
        _loadedMinutes = minutes;
        _minutes.Value = minutes;
        _minutes.Enabled = _registered;
    }

    void ShowError(string? error)
    {
        if (error != null) MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void Browse()
    {
        if (_isFolder)
        {
            using var folderDlg = new FolderBrowserDialog { Description = "서버 폴더(VishaCore.js가 있는 폴더)", UseDescriptionForTitle = true };
            if (ServerProcess.IsUsableFolder(ExecutablePath)) folderDlg.InitialDirectory = ExecutablePath;
            if (folderDlg.ShowDialog(this) == DialogResult.OK) _path.Text = folderDlg.SelectedPath;
            return;
        }
        using var dlg = new OpenFileDialog
        {
            Filter = "프로그램 (*.exe)|*.exe|모든 파일 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (ExecutablePath.Length > 0)
        {
            // 입력칸이 잘못된 경로여도 대화상자는 열려야 하므로 예외를 삼킨다
            try { dlg.InitialDirectory = Path.GetDirectoryName(ExecutablePath) ?? ""; }
            catch { /* 경로 형식 오류 */ }
        }
        if (dlg.ShowDialog(this) == DialogResult.OK) _path.Text = dlg.FileName;
    }
}
