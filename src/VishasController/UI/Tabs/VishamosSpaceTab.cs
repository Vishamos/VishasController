using System.Text.Json;
using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 › 공간 하위 탭(명세 12 §2): 공간 목록(줄마다 ▶ 전환)과 지금 공간 안 캐릭터 위치(x·y·z·yaw) 조정.
/// 연결 상태·config.get 답은 다른 하위 탭과 같은 값을 받아 각자 자기 칸을 맞춘다. 보내는 일은 이벤트로 넘기고 TrayContext가 한다.
/// </summary>
public sealed class VishamosSpaceTab : UserControl
{
    /// <summary>yaw 칸: 끝에서 ▲▼를 누르면 반대쪽으로 넘어간다(180에서 ▲ → −175, 명세 12 §2.4)</summary>
    sealed class WrapNumericUpDown : NumericUpDown
    {
        public override void UpButton()
        {
            if (Value + Increment > Maximum) Value = Value + Increment - (Maximum - Minimum);
            else base.UpButton();
        }

        public override void DownButton()
        {
            if (Value - Increment < Minimum) Value = Value - Increment + (Maximum - Minimum);
            else base.DownButton();
        }
    }

    static readonly Color CurrentBack = Color.FromArgb(214, 232, 252);   // 지금 Vishamos 공간 줄 배경(캐릭터 탭과 같은 색)
    const int SquareSize = 28;   // 프리셋 탭 ▶ 버튼과 같은 크기
    const int SendDelayMs = 150;   // 마지막 변경 뒤 이만큼 더 바뀌지 않으면 한 번 보낸다(§2.5)
    const decimal PoseLimit = 10m;
    const decimal PoseStep = 0.05m;

    readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(9, 3, 9, 3) };
    readonly Font _rowFont = new(FontFamily.GenericMonospace, Control.DefaultFont.SizeInPoints);
    readonly Button _refresh;
    readonly GroupBox _poseGroup = new()
    {
        Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(6, 3, 6, 6), Margin = new Padding(9, 6, 9, 3),
    };
    readonly NumericUpDown _x = PoseBox(), _y = PoseBox(), _z = PoseBox();
    readonly NumericUpDown _yaw = new WrapNumericUpDown { Minimum = -180, Maximum = 180, Increment = 5, DecimalPlaces = 0, Width = 60 };
    readonly Button _reset = new() { Text = "0으로", AutoSize = true };
    readonly System.Windows.Forms.Timer _sendTimer = new() { Interval = SendDelayMs };   // 값이 바뀔 때만 돈다(상시 폴링 아님)

    string? _appliedSpace;    // [P]: 마지막으로 적용한 프리셋의 공간(§2.2)
    string? _selectedSpace;   // [*]: 사용자 선택 값의 공간

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null(§2.7)
    IReadOnlyList<VishamosSpace>? _spaces;
    bool _applying;   // 받은 값으로 칸을 맞추는 중이면 보내지 않는다(§2.5)
    int _unanswered;  // 보냈지만 config.get 답이 아직 안 온 위치 전송 수. 0보다 크면 위치 칸을 덮지 않는다(§2.6)

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    /// <summary>공간 목록에서 지금과 다른 줄의 ▶를 눌렀을 때. 인자는 공간 id와, 보내려고 기다리던 위치가 있으면 그 config.set JSON(space보다 먼저 보낸다, §2.3)</summary>
    public event Action<string, string?>? SpaceChosen;

    static NumericUpDown PoseBox() =>
        new() { Minimum = -PoseLimit, Maximum = PoseLimit, Increment = PoseStep, DecimalPlaces = 2, Width = 70 };

    public VishamosSpaceTab()
    {
        // ⟳는 명세 07 §1.2a와 같은 정사각형 아이콘 버튼
        var iconFont = new Font(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = iconFont, Enabled = false, Anchor = AnchorStyles.Right };
        var side = _refresh.GetPreferredSize(Size.Empty).Height;
        _refresh.Size = new Size(side, side);
        new ToolTip().SetToolTip(_refresh, "새로 고침");
        _refresh.Click += (_, _) => Reload();

        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "공간", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, 0);
        top.Controls.Add(_refresh, 1, 0);

        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var poseRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Dock = DockStyle.Fill };
        AddPoseField(poseRow, "x", _x);
        AddPoseField(poseRow, "y", _y);
        AddPoseField(poseRow, "z", _z);
        AddPoseField(poseRow, "yaw", _yaw);
        _reset.Margin = new Padding(12, 3, 3, 3);
        poseRow.Controls.Add(_reset);
        _poseGroup.Controls.Add(poseRow);

        foreach (var box in new[] { _x, _y, _z, _yaw })
            box.ValueChanged += (_, _) =>
            {
                if (_applying) return;
                _sendTimer.Stop();   // 150ms 안에 또 바뀌면 다시 센다(§2.5)
                _sendTimer.Start();
            };
        _sendTimer.Tick += (_, _) =>
        {
            _sendTimer.Stop();
            SendPose();
        };
        _reset.Click += (_, _) =>
        {
            _applying = true;
            try { _x.Value = _y.Value = _z.Value = _yaw.Value = 0; }
            finally { _applying = false; }
            _sendTimer.Stop();
            SendPose();
        };
        Disposed += (_, _) => _sendTimer.Dispose();

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(6) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(top);
        root.Controls.Add(_list);
        root.Controls.Add(_poseGroup);
        Controls.Add(root);

        VisibleChanged += (_, _) => { if (Visible) Reload(); };   // 공간 하위 탭이 보이게 될 때(§2.8 ①)
        UpdateView(true);
    }

    static void AddPoseField(FlowLayoutPanel panel, string label, NumericUpDown box)
    {
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(6, 6, 2, 3) });
        panel.Controls.Add(box);
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>서버가 알려 준 11의 연결 상태. 연결이 없다가 생기면 보이는 동안 다시 읽고(§2.8 ②), 없어지면 받은 답을 잊는다(§2.7)</summary>
    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected)
        {
            _config = null;
            _sendTimer.Stop();
            _unanswered = 0;
        }
        UpdateView(true);
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    /// <summary>Vishamos의 config.get 답(config.set 뒤의 답 포함). 목록 강조와 위치 칸을 맞춘다(§2.6)</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        _config = config;
        // 보내려고 기다리는 중이거나 보낸 뒤 답이 오기 전에 또 보냈으면 위치 칸을 덮지 않는다
        var skipPose = _sendTimer.Enabled;
        if (_unanswered > 0 && --_unanswered > 0) skipPose = true;
        UpdateView(!skipPose);
    }

    /// <summary>[P]·[*] 표시를 바꾼다(§2.2). 프리셋 적용·사용자 선택 값이 바뀔 때 부른다</summary>
    public void SetMarks(string? applied, string? selected)
    {
        _appliedSpace = applied is { Length: > 0 } ? applied : null;
        _selectedSpace = selected is { Length: > 0 } ? selected : null;
        UpdateView(false);
    }

    /// <summary>spaces.get 답(연결이 없어 비웠으면 null). 공간 목록을 맞춘다(§2.2)</summary>
    public void SetSpaces(IReadOnlyList<VishamosSpace>? spaces)
    {
        _spaces = spaces;
        UpdateView(false);
    }

    // ── 화면 ────────────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    void Reload()
    {
        if (!IsConnected) return;
        _unanswered = 0;   // 답이 끝내 안 온 전송이 있어도 막힌 채로 두지 않는다
        GetRequested?.Invoke();
    }

    /// <summary>위치 네 값을 한 config.set으로 보낸다(§2.5)</summary>
    void SendPose()
    {
        if (PoseJson() is { } json) SetRequested?.Invoke(json);
    }

    /// <summary>보낼 위치 config.set JSON. 보낼 수 없으면 null. 돌려주면 보낸 것으로 센다(§2.6)</summary>
    string? PoseJson()
    {
        if (!IsConnected || _config?.SpacePose == null) return null;
        var pose = new Dictionary<string, double>
        {
            ["x"] = (double)_x.Value, ["y"] = (double)_y.Value, ["z"] = (double)_z.Value, ["yaw"] = (double)_yaw.Value,
        };
        _unanswered++;
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["space_pose"] = pose });
    }

    /// <summary>§2.2 공간 목록. 줄마다 ▶ 전환 버튼, 지금 Vishamos 공간 줄은 배경을 바꾸고 버튼을 막는다. enabled가 false면 버튼 모두 비활성(§2.7)</summary>
    void UpdateList(VishamosConfig? config, bool enabled)
    {
        _list.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        _list.RowStyles.Clear();
        if (_spaces is { } spaces)
        {
            foreach (var s in spaces)
            {
                var mark = s.Id == _selectedSpace ? "[*]" : s.Id == _appliedSpace ? "[P]" : "   ";
                AddRow(s.Id, $"{mark} {s.Id}", config, enabled);
            }
        }
        else if (config?.Space is { } only) AddRow(only, $"    {only}", config, enabled);
        else AddRow(null, "공간 목록을 받지 못했습니다", config, enabled);
        _list.ResumeLayout();
    }

    void AddRow(string? id, string text, VishamosConfig? config, bool enabled)
    {
        bool current = id != null && id == config?.Space;
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1,
            BackColor = current ? CurrentBack : Color.Transparent,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SquareSize + 6));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var go = new Button { Text = "▶", Size = new Size(SquareSize, SquareSize), Enabled = enabled && id != null && !current };
        go.Click += (_, _) =>   // 줄 자체를 누르는 것은 아무것도 보내지 않는다(§2.3)
        {
            if (id == null) return;
            // 기다리는 위치는 옛 공간 것이라 space보다 먼저 보낸다. 직접 입력은 ▶를 누르며 칸을 떠날 때 확정되어 여기 오기 전에 타이머가 돈다
            string? pose = null;
            if (_sendTimer.Enabled)
            {
                _sendTimer.Stop();
                pose = PoseJson();
            }
            SpaceChosen?.Invoke(id, pose);
        };
        row.Controls.Add(go, 0, 0);
        row.Controls.Add(new Label { Text = text, Font = _rowFont, UseMnemonic = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }, 1, 0);
        _list.Controls.Add(row);
    }

    static decimal Clamp(double v, decimal min, decimal max) => (decimal)Math.Clamp(v, (double)min, (double)max);

    /// <summary>applyPose가 false면 위치 칸 값은 그대로 두고 켜짐·제목만 맞춘다(§2.6)</summary>
    void UpdateView(bool applyPose)
    {
        var config = _config;
        bool linked = IsConnected && config != null;
        UpdateList(config, linked && _spaces != null);

        _poseGroup.Text = $"위치 ({config?.Space ?? "–"})";
        if (applyPose && config?.SpacePose is { } pose)
        {
            _applying = true;
            try
            {
                _x.Value = Clamp(pose.X, _x.Minimum, _x.Maximum);
                _y.Value = Clamp(pose.Y, _y.Minimum, _y.Maximum);
                _z.Value = Clamp(pose.Z, _z.Minimum, _z.Maximum);
                var yaw = (decimal)Math.Round(pose.Yaw);
                yaw = ((yaw + 180m) % 360m + 360m) % 360m - 180m;   // −180∼180으로 감는다
                _yaw.Value = yaw;
            }
            finally { _applying = false; }
        }

        // §2.7: 연결이 없으면 모두 비활성, 답을 받기 전이면 ⟳만, 답에 space_pose가 없으면 위치 칸과 "0으로" 비활성
        _refresh.Enabled = IsConnected;
        bool poseEnabled = linked && config!.SpacePose != null;
        _x.Enabled = _y.Enabled = _z.Enabled = _yaw.Enabled = _reset.Enabled = poseEnabled;
    }
}
