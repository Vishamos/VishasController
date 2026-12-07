using System.Text.Json;
using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 공간 위치 창(모달, 명세 12 §2.4a): 지금 공간 안 캐릭터 위치(x·y·z·yaw)를 조정한다. 값은 바꾸면 바로 보낸다(확인·취소 없음).
/// 닫을 때(닫기·Esc·X) 입력 중인 값과 기다리는 값을 확정해 보낸다. 연결이 끊겨 닫을 때는 보내지 않는다.
/// </summary>
public sealed class SpacePoseForm : Form
{
    /// <summary>직접 입력 중인 값을 확정하는 숫자 칸(닫을 때 쓴다)</summary>
    class CommitBox : NumericUpDown
    {
        public void Commit()
        {
            if (UserEdit) ValidateEditText();
        }
    }

    /// <summary>yaw 칸: 끝에서 ▲▼를 누르면 반대쪽으로 넘어간다(180에서 ▲ → −175, 명세 12 §2.4)</summary>
    sealed class WrapNumericUpDown : CommitBox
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

    const int SendDelayMs = 150;   // 마지막 변경 뒤 이만큼 더 바뀌지 않으면 한 번 보낸다(§2.5)
    const decimal PoseLimit = 10m;
    const decimal PoseStep = 0.05m;

    readonly string _spaceId;
    readonly Action<string> _send;
    readonly CommitBox _x = PoseBox(), _y = PoseBox(), _z = PoseBox();
    readonly CommitBox _yaw = new WrapNumericUpDown { Minimum = -180, Maximum = 180, Increment = 5, DecimalPlaces = 0, Width = 60 };
    readonly Button _reset = new() { Text = "0으로", AutoSize = true };
    readonly System.Windows.Forms.Timer _sendTimer = new() { Interval = SendDelayMs };   // 값이 바뀔 때만 돈다(상시 폴링 아님)

    bool _applying;   // 받은 값으로 칸을 맞추는 중이면 보내지 않는다(§2.5)
    bool _poseEnabled = true;   // 마지막 답에 space_pose가 있는지
    bool _noSend;   // 연결이 끊겨 닫는 중: 닫을 때 보내지 않는다
    int _unanswered;   // 보냈지만 config.get 답이 아직 안 온 위치 전송 수. 0보다 크면 위치 칸을 덮지 않는다(§2.6)

    static CommitBox PoseBox() =>
        new() { Minimum = -PoseLimit, Maximum = PoseLimit, Increment = PoseStep, DecimalPlaces = 2, Width = 70 };

    /// <param name="spaceId">위치를 조정할 지금 공간 id</param>
    /// <param name="config">창을 열 때의 config.get 답(space_pose가 있어야 한다)</param>
    /// <param name="send">config.set으로 보낼 JSON 객체를 받는 쪽</param>
    public SpacePoseForm(string spaceId, VishamosConfig config, Action<string> send)
    {
        _spaceId = spaceId;
        _send = send;
        Text = $"위치 — {spaceId}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(9);

        var fields = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Fill };
        AddPoseField(fields, "x", _x);
        AddPoseField(fields, "y", _y);
        AddPoseField(fields, "z", _z);
        AddPoseField(fields, "yaw", _yaw);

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
        // 닫기·Esc·X 모두 여기를 지난다: 입력 중인 값을 확정하고 기다리는 위치를 바로 보낸다(§2.4a)
        FormClosing += (_, _) =>
        {
            if (_noSend) return;
            foreach (var box in new[] { _x, _y, _z, _yaw }) box.Commit();
            if (_sendTimer.Enabled)
            {
                _sendTimer.Stop();
                SendPose();
            }
        };
        Disposed += (_, _) => _sendTimer.Dispose();

        ApplyConfig(config);
    }

    static void AddPoseField(FlowLayoutPanel panel, string label, NumericUpDown box)
    {
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(6, 6, 2, 3) });
        panel.Controls.Add(box);
    }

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
                _yaw.Value = yaw;
            }
            finally { _applying = false; }
        }

        // 답에 space_pose가 없으면 위치 칸과 "0으로" 비활성(§2.7)
        _poseEnabled = config.SpacePose != null;
        _x.Enabled = _y.Enabled = _z.Enabled = _yaw.Enabled = _reset.Enabled = _poseEnabled;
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
