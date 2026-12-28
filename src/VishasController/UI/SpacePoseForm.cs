using System.Text.Json;
using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 공간 설정 창(모달, 명세 12 §2.4a). 수정할 수 있는 면이 없는 공간용(면이 있는 공간은 SpaceSettingsForm): 지금 공간 안 캐릭터 위치(x·y·z·yaw)를 조정한다. 값은 바꾸면 바로 보낸다(확인·취소 없음).
/// 닫을 때(닫기·Esc·X) 입력 중인 값과 기다리는 값을 확정해 보낸다. 연결이 끊겨 닫을 때는 보내지 않는다.
/// </summary>
public sealed class SpacePoseForm : Form
{
    /// <summary>직접 입력 중인 값을 확정하는 숫자 칸(닫을 때 쓴다)</summary>
    internal class CommitBox : NumericUpDown
    {
        /// <summary>직접 입력 중이라 아직 값으로 확정하지 않았는지</summary>
        public bool Editing => UserEdit;

        public void Commit()
        {
            if (UserEdit) ValidateEditText();
        }
    }

    /// <summary>yaw 칸: 끝에서 ▲▼를 누르면 반대쪽으로 넘어간다(180에서 ▲ → −175, 명세 12 §2.4)</summary>
    internal sealed class WrapNumericUpDown : CommitBox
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

    /// <summary>슬라이더. TrackBar는 정수만 다루므로 값 ÷ 한 칸(step)으로 바꿔 쓴다</summary>
    internal sealed class PoseSlider : TrackBar
    {
        readonly decimal _step;

        public PoseSlider(decimal step)
        {
            _step = step;
            AutoSize = false;
            Size = new Size(280, 28);
            TickStyle = TickStyle.None;
            Anchor = AnchorStyles.Left;
        }

        public decimal Position => Value * _step;

        public void SetLimits(decimal min, decimal max)
        {
            SetRange(ToTick(min), ToTick(max));
            LargeChange = Math.Max(1, (Maximum - Minimum) / 20);
        }

        /// <summary>값 위치로 옮긴다. 범위 밖이면 끝에 붙는다(§2.4b)</summary>
        public void MoveTo(decimal value) => Value = Math.Clamp(ToTick(value), Minimum, Maximum);

        /// <summary>값이 슬라이더 양 끝 안에 있는지</summary>
        public bool Contains(decimal value) => value >= Minimum * _step && value <= Maximum * _step;

        int ToTick(decimal value) => (int)Math.Round(value / _step);
    }

    const int SendIntervalMs = 150;   // 값이 계속 바뀌는 동안 이 간격으로 한 번씩 보낸다(§2.5)
    const decimal PoseStep = 0.05m;
    static readonly Color OutOfRangeBack = Color.FromArgb(255, 224, 224);   // 슬라이더 범위 밖 값 칸 배경(§2.4b)

    readonly string _spaceId;
    readonly Action<string> _send;
    readonly PoseSlider _xSlider = new(PoseStep), _ySlider = new(PoseStep), _zSlider = new(PoseStep), _yawSlider = new(1);
    readonly List<CommitBox> _rangeBoxes = new();   // 슬라이더 양옆의 최소·최대 칸
    bool _rangeChanged;
    readonly CommitBox _x = PoseBox(), _y = PoseBox(), _z = PoseBox();
    readonly CommitBox _yaw = new WrapNumericUpDown { Minimum = -180, Maximum = 180, Increment = 5, DecimalPlaces = 0, Width = 60 };
    readonly Button _reset = new() { Text = "0으로", AutoSize = true };
    readonly System.Windows.Forms.Timer _sendTimer = new() { Interval = SendIntervalMs };   // 값이 바뀔 때만 돈다(상시 폴링 아님)

    bool _applying;   // 받은 값으로 칸을 맞추는 중이면 보내지 않는다(§2.5)
    bool _poseEnabled = true;   // 마지막 답에 space_pose가 있는지
    bool _noSend;   // 연결이 끊겨 닫는 중: 닫을 때 보내지 않는다
    int _unanswered;   // 보냈지만 config.get 답이 아직 안 온 위치 전송 수. 0보다 크면 위치 칸을 덮지 않는다(§2.6)

    static CommitBox PoseBox() =>
        new() { Minimum = -AxisRange.Limit, Maximum = AxisRange.Limit, Increment = PoseStep, DecimalPlaces = 2, Width = 70 };

    /// <param name="spaceId">위치를 조정할 지금 공간 id</param>
    /// <param name="config">창을 열 때의 config.get 답(space_pose가 있어야 한다)</param>
    /// <param name="range">슬라이더 범위. 창에서 고치면 이 객체를 바로 바꾼다</param>
    /// <param name="send">config.set으로 보낼 JSON 객체를 받는 쪽</param>
    /// <param name="saveRange">범위를 고쳤으면 닫을 때 한 번 부른다(설정 저장)</param>
    public SpacePoseForm(string spaceId, VishamosConfig config, PoseRangeSettings range, Action<string> send, Action saveRange)
    {
        _spaceId = spaceId;
        _send = send;
        Text = $"공간 설정 — {spaceId}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(9);

        // 줄마다: 이름 | 최소 | 슬라이더 | 최대 | 값
        var fields = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 5, Dock = DockStyle.Fill };
        AddAxisRow(fields, "x", _xSlider, _x, range.X);
        AddAxisRow(fields, "y", _ySlider, _y, range.Y);
        AddAxisRow(fields, "z", _zSlider, _z, range.Z);
        _yawSlider.SetLimits(_yaw.Minimum, _yaw.Maximum);
        AddRow(fields, "yaw", RangeLabel("-180"), _yawSlider, RangeLabel("180"), _yaw);

        var close = new Button { Text = "닫기", AutoSize = true, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right };
        CancelButton = close;   // Esc도 닫기
        var buttons = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _reset.Anchor = AnchorStyles.Left;
        buttons.Controls.Add(_reset, 0, 0);
        buttons.Controls.Add(close, 1, 0);

        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill };
        root.Controls.Add(fields);
        root.Controls.Add(buttons);
        Controls.Add(root);
        ActiveControl = _xSlider;   // 열자마자 휠을 굴려 최소 칸이 바뀌지 않게

        foreach (var (slider, box) in new[] { (_xSlider, _x), (_ySlider, _y), (_zSlider, _z), (_yawSlider, _yaw) })
        {
            slider.Scroll += (_, _) => box.Value = slider.Position;   // Scroll은 사용자가 움직일 때만 온다
            box.ValueChanged += (_, _) =>
            {
                ShowOnSlider(slider, box);
                if (!_applying) _sendTimer.Start();   // 이미 돌고 있으면 그대로 둬, 끄는 중에도 150ms마다 보낸다(§2.5)
            };
        }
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
        // 닫기·Esc·X 모두 여기를 지난다: 입력 중인 값을 확정하고 기다리는 위치를 바로 보낸다(§2.4a)
        FormClosing += (_, _) =>
        {
            foreach (var box in _rangeBoxes) box.Commit();
            if (_noSend) return;
            foreach (var box in new[] { _x, _y, _z, _yaw }) box.Commit();
            if (_sendTimer.Enabled)
            {
                _sendTimer.Stop();
                SendPose();
            }
        };
        FormClosed += (_, _) => { if (_rangeChanged) saveRange(); };   // 저장 실패 창이 위치 보내기를 막지 않게 닫은 뒤에
        Disposed += (_, _) => _sendTimer.Dispose();

        ApplyConfig(config);
    }

    /// <summary>x·y·z 한 줄. 최소·최대 칸은 슬라이더 범위만 바꾸고 위치 값은 건드리지 않는다(§2.4b)</summary>
    void AddAxisRow(TableLayoutPanel panel, string label, PoseSlider slider, CommitBox box, AxisRange range)
    {
        var min = RangeBox(range.Min);
        var max = RangeBox(range.Max);
        void Apply()
        {
            // 최소가 최대를 넘지 못하게 서로의 한계를 맞춘다
            min.Maximum = max.Value - AxisRange.MinGap;
            max.Minimum = min.Value + AxisRange.MinGap;
            slider.SetLimits(min.Value, max.Value);
            ShowOnSlider(slider, box);
        }
        Apply();
        void OnChanged(object? sender, EventArgs e)
        {
            Apply();
            range.Min = min.Value;
            range.Max = max.Value;
            _rangeChanged = true;
        }
        min.ValueChanged += OnChanged;
        max.ValueChanged += OnChanged;
        _rangeBoxes.Add(min);
        _rangeBoxes.Add(max);
        AddRow(panel, label, min, slider, max, box);
    }

    /// <summary>슬라이더를 칸 값에 맞추고, 값이 슬라이더 범위 밖이면 칸을 빨갛게 표시한다(§2.4b)</summary>
    internal static void ShowOnSlider(PoseSlider slider, CommitBox box)
    {
        slider.MoveTo(box.Value);
        var inside = slider.Contains(box.Value);
        box.ForeColor = inside ? SystemColors.WindowText : Color.Firebrick;
        box.BackColor = inside ? SystemColors.Window : OutOfRangeBack;
    }

    static void AddRow(TableLayoutPanel panel, string label, Control min, PoseSlider slider, Control max, CommitBox box)
    {
        box.Anchor = AnchorStyles.Left;
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        panel.Controls.Add(min);
        panel.Controls.Add(slider);
        panel.Controls.Add(max);
        panel.Controls.Add(box);
    }

    static CommitBox RangeBox(decimal value) =>
        new()
        {
            Minimum = -AxisRange.Limit, Maximum = AxisRange.Limit, Increment = AxisRange.MinGap, DecimalPlaces = 1,
            Value = value, Width = 56, Anchor = AnchorStyles.Left,
        };

    static Label RangeLabel(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.None };

    /// <summary>연결이 끊겨 닫는다. 기다리던 위치는 보내지 않는다(§2.4a)</summary>
    public void CloseWithoutSending()
    {
        _noSend = true;
        _sendTimer.Stop();
        Close();
    }

    /// <summary>config.get 답으로 칸을 맞춘다(§2.6). 다른 공간의 답이거나, 위치를 보내려고 기다리는 중·답을 기다리는 중이면 칸 값은 덮지 않는다</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        if (config.Space != _spaceId) return;
        var skipPose = _sendTimer.Enabled;
        if (_unanswered > 0 && --_unanswered > 0) skipPose = true;

        if (!skipPose && config.SpacePose is { } pose)
        {
            _applying = true;
            try
            {
                _x.Value = Clamp(pose.X, _x.Minimum, _x.Maximum);
                _y.Value = Clamp(pose.Y, _y.Minimum, _y.Maximum);
                _z.Value = Clamp(pose.Z, _z.Minimum, _z.Maximum);
                var yaw = (decimal)Math.Round(pose.Yaw);
                yaw = ((yaw + 180m) % 360m + 360m) % 360m - 180m;   // −180∼180으로 감는다
                // 180과 −180은 같은 방향이다. 그대로 넣으면 180까지 끈 슬라이더가 반대쪽 끝으로 튄다
                if ((yaw - _yaw.Value) % 360m != 0) _yaw.Value = yaw;
            }
            finally { _applying = false; }
        }

        // 답에 space_pose가 없으면 위치 칸과 "0으로" 비활성(§2.7)
        _poseEnabled = config.SpacePose != null;
        _x.Enabled = _y.Enabled = _z.Enabled = _yaw.Enabled = _reset.Enabled = _poseEnabled;
        _xSlider.Enabled = _ySlider.Enabled = _zSlider.Enabled = _yawSlider.Enabled = _poseEnabled;
    }

    static decimal Clamp(double v, decimal min, decimal max) => (decimal)Math.Clamp(v, (double)min, (double)max);

    /// <summary>위치 네 값을 한 config.set으로 보낸다(§2.5). 보내면 답을 기다리는 것으로 센다(§2.6)</summary>
    void SendPose()
    {
        if (!_poseEnabled) return;
        var pose = new Dictionary<string, double>
        {
            ["x"] = (double)_x.Value, ["y"] = (double)_y.Value, ["z"] = (double)_z.Value, ["yaw"] = (double)_yaw.Value,
        };
        _unanswered++;
        _send(JsonSerializer.Serialize(new Dictionary<string, object> { ["space_pose"] = pose }));
    }
}
