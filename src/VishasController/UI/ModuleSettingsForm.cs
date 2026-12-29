using VishasController.Net;

namespace VishasController.UI;

/// <summary>기기 설정 칸 하나(명세 05 §1.7). 자식(모듈)이 목록으로 넘기면 부모 창이 숫자 칸을 만든다.</summary>
public sealed record DeviceField(string Key, string Label, decimal Min, decimal Max, int Decimals, decimal Increment);

/// <summary>
/// 모듈 ⚙️ 설정 창(모달, 명세 05 §1.4·§1.7). 모든 모듈이 같은 부모 창을 쓰고 모듈이 다른 것만 자식으로 채운다.
/// 칸 순서: 경로 → 모듈 고유 칸 → 기기 설정 → 자동 실행 → [확인] [취소].
/// 바디·페이스: 실행 경로, 실행하면 기능도 켜기, 자동 실행. 비샤모스: 실행 경로, 기기 설정(재접속 간격·등록 대기).
/// 시냅스: 서버 폴더(명세 05 §2.1)와 폴더 열기·비밀 값 입력, 서버 주소, 기기 설정(서버 자동 종료 시간), 자동 실행.
/// 서버 끄기는 시냅스 줄의 ⏻다(명세 05 §4.1). 기기 설정 값은 받는 쪽이 연결돼 있을 때만 바꿀 수 있다.
/// </summary>
public sealed class ModuleSettingsForm : Form
{
    /// <summary>시냅스 기기 설정 칸 키(서버 자동 종료 시간, 명세 05 §4.4). 서버에는 TrayContext가 별도 메시지로 보낸다.</summary>
    public const string ShutdownKey = "ControllerShutdownMinutes";

    /// <summary>자동 종료 시간 칸의 한도(명세 05 §4.4)</summary>
    public const int MaxShutdownMinutes = 1440;

    /// <summary>기기 설정 칸과 받은 값. 받기 전·범위 밖이면 Loaded가 null(칸 비활성)</summary>
    sealed class DeviceBox
    {
        public required DeviceField Field { get; init; }
        public required NumericUpDown Box { get; init; }
        public decimal? Loaded { get; set; }
    }

    readonly TextBox _path;
    readonly bool _isFolder;   // 시냅스는 실행 파일이 아니라 서버 폴더를 고른다
    readonly CheckBox? _autoActivate;
    readonly CheckBox? _autoRun;
    readonly TextBox? _url;
    readonly Dictionary<string, DeviceBox> _deviceBoxes = new();
    bool _deviceLinked;

    public string ExecutablePath => _path.Text.Trim();
    public bool AutoActivate => _autoActivate?.Checked ?? false;
    /// <summary>자동 실행 체크 값. 저장만 하고 실제 실행은 Proc-1. 체크가 없는 모듈(비샤모스)은 false.</summary>
    public bool AutoRun => _autoRun?.Checked ?? false;
    /// <summary>시냅스 창에서만 쓴다. 다른 모듈은 빈 문자열.</summary>
    public string ServerUrl => _url?.Text.Trim() ?? "";

    /// <summary>받은 값과 달라진 기기 설정 칸(키 → 값). 바뀐 것이 없거나 지금 바꿀 수 없으면 빈 표.</summary>
    public Dictionary<string, decimal> ChangedDeviceValues
    {
        get
        {
            var changed = new Dictionary<string, decimal>();
            foreach (var (key, d) in _deviceBoxes)
                if (d.Box.Enabled && d.Loaded is decimal loaded && d.Box.Value != loaded) changed[key] = d.Box.Value;
            return changed;
        }
    }

    /// <summary>모듈별 기기 설정 칸 목록(자식이 부모에 넘기는 것, 명세 05 §1.7). 없는 모듈은 빈 목록.</summary>
    static DeviceField[] FieldsOf(Module module) => module switch
    {
        Module.Synapse => [new(ShutdownKey, "컨트롤러가 꺼진 뒤 서버 자동 종료(분, 0 = 끄지 않음)", 0, MaxShutdownMinutes, 0, 1)],
        Module.Vishamos =>
        [
            new(MessageParser.ReconnectSecKey, "재접속 간격(초)", 0.1m, 60m, 1, 0.5m),
            new(MessageParser.RegisterTimeoutSecKey, "등록 대기(초)", 0.1m, 60m, 1, 0.5m),
        ],
        Module.Body =>
        [
            new(MessageParser.SeatRadiusMKey, "자리 반경(m, 0 = 끔)", 0, 5, 1, 0.1m),
            new(MessageParser.DisconnectPauseMinKey, "서버 끊긴 뒤 멈출 때까지(분, 0 = 끔)", 0, 60, 1, 0.5m),
            new(MessageParser.ReconnectSecKey, "재접속 간격(초)", 0.1m, 60m, 1, 0.5m),
            new(MessageParser.RegisterTimeoutSecKey, "등록 대기(초)", 0.1m, 60m, 1, 0.5m),
        ],
        _ => [],
    };

    /// <summary>"기준 자세 다시 재기" 버튼을 눌렀을 때(바디만, 명세 05 §6.4). [확인]과 상관없이 바로 보낸다</summary>
    public event Action? CalibrateClicked;

    readonly Button? _calibrate;
    readonly Label? _calibrateNote;

    /// <summary>"기준 자세 다시 재기" 버튼의 활성 여부와 오른쪽 안내 글자(바디만, 명세 05 §6.5)</summary>
    public void SetCalibration(bool enabled, string note)
    {
        if (_calibrate == null || _calibrateNote == null) return;
        _calibrate.Enabled = enabled;
        _calibrateNote.Text = note;
    }

    /// <param name="serverUrl">시냅스면 지금 서버 주소, 다른 모듈은 null(입력칸 없음)</param>
    /// <param name="deviceLinked">받는 쪽이 연결돼 있는지(시냅스는 등록 🟢, 비샤모스는 11 연결). 기기 설정 칸을 쓸 수 있는지 정한다</param>
    public ModuleSettingsForm(Module module, ModuleSettings current, string? serverUrl, bool deviceLinked = false)
    {
        _deviceLinked = deviceLinked;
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
        _path = new HalfWidthTextBox { Text = current.Path, Dock = DockStyle.Fill };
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
            _url = new HalfWidthTextBox { Text = serverUrl, Dock = DockStyle.Fill };
            layout.Controls.Add(_url);
            layout.SetColumnSpan(_url, 2);
        }

        // 기기 설정(명세 05 §1.7): 자식이 넘긴 목록으로 숫자 칸을 만든다. 값을 받기 전에는 비활성
        var fields = FieldsOf(module);
        if (fields.Length > 0)
        {
            var heading = new Label { Text = "기기 설정", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 15, 3, 0) };
            layout.Controls.Add(heading);
            layout.SetColumnSpan(heading, 2);
        }
        bool inline = module == Module.Body;   // 바디만 이름표는 왼쪽, 숫자 칸은 오른쪽에 한 줄로(명세 05 §1.8)
        foreach (var field in fields)
        {
            var label = new Label { Text = field.Label, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            if (inline) { label.MaximumSize = new Size(310, 0); label.Anchor = AnchorStyles.Left; }
            layout.Controls.Add(label);
            if (!inline) layout.SetColumnSpan(label, 2);
            var box = new NumericUpDown
            {
                Minimum = field.Min, Maximum = field.Max, DecimalPlaces = field.Decimals, Increment = field.Increment,
                Width = 80, Enabled = false,
            };
            layout.Controls.Add(box);
            if (!inline) layout.SetColumnSpan(box, 2);
            _deviceBoxes[field.Key] = new DeviceBox { Field = field, Box = box };
        }

        if (module == Module.Body)
        {
            // 기기 설정 칸 아래: 누르는 즉시 보내는 버튼과 상태 안내(명세 05 §6.4·§6.5)
            _calibrate = new Button { Text = "기준 자세 다시 재기", AutoSize = true, Enabled = false, Margin = new Padding(3, 9, 3, 3) };
            _calibrate.Click += (_, _) => CalibrateClicked?.Invoke();
            _calibrateNote = new Label { AutoSize = true, Margin = new Padding(6, 15, 3, 3) };
            var calibrateRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            calibrateRow.Controls.Add(_calibrate);
            calibrateRow.Controls.Add(_calibrateNote);
            layout.Controls.Add(calibrateRow);
            layout.SetColumnSpan(calibrateRow, 2);
        }

        if (module != Module.Vishamos)   // 비샤모스는 자동 실행이 없다(경로뿐)
        {
            var autoRunText = module == Module.Synapse ? "컨트롤러가 켜지면 자동 실행" : "시냅스가 연결되면 자동 실행";
            _autoRun = new CheckBox { Text = autoRunText, Checked = current.AutoRun, AutoSize = true, Margin = new Padding(3, 9, 3, 3) };
            layout.Controls.Add(_autoRun);
            layout.SetColumnSpan(_autoRun, 2);
        }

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

    /// <summary>
    /// 받는 쪽 연결 여부가 바뀌었을 때. 연결이 없으면 기기 설정 값을 바꿀 수 없다.
    /// 연결이 없다가 생겼으면 true(창이 열려 있는 동안 값을 다시 읽어야 한다).
    /// </summary>
    public bool SetDeviceLinked(bool linked)
    {
        bool gained = linked && !_deviceLinked;
        _deviceLinked = linked;
        foreach (var d in _deviceBoxes.Values) d.Box.Enabled = linked && d.Loaded != null;
        return gained;
    }

    /// <summary>받은 기기 설정 값을 칸에 넣는다. null이거나 칸 범위 밖이면 그 칸을 비활성으로 둔다. 모르는 키는 무시.</summary>
    public void SetDeviceValue(string key, double? value)
    {
        if (!_deviceBoxes.TryGetValue(key, out var d)) return;
        if (value is not double v || v < (double)d.Field.Min || v > (double)d.Field.Max)
        {
            d.Loaded = null;
            d.Box.Enabled = false;
            return;
        }
        // 칸의 소수 자리로 맞춰 비교한다(받은 값이 자리보다 길어도 바뀐 것으로 보지 않게)
        var rounded = Math.Round((decimal)v, d.Field.Decimals);
        // 사용자가 고친 칸(칸 값 ≠ 마지막으로 받은 값)은 덮지 않고 받은 값만 갱신한다(명세 05 §1.7a)
        bool edited = d.Loaded is decimal previous && d.Box.Value != previous;
        d.Loaded = rounded;
        if (!edited) d.Box.Value = rounded;
        d.Box.Enabled = _deviceLinked;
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
