using System.Text.Json.Nodes;
using VishasController.Net;
using CommitBox = VishasController.UI.SpacePoseForm.CommitBox;
using PoseSlider = VishasController.UI.SpacePoseForm.PoseSlider;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 › UI 하위 탭(명세 18 §2): UI 오브젝트(front_objects)의 목록·추가·삭제와 고른 것의 값.
/// 값은 Vishamos가 저장한다. 컨트롤러는 마지막 config.get 답만 메모리에 두고, 바뀐 값만 config.set으로 보낸다.
/// </summary>
public sealed class VishamosUiTab : UserControl
{
    const int SendIntervalMs = 150;       // 값이 계속 바뀌는 동안 이 간격으로 한 번씩 보낸다(§2.6)
    const int AddWaitMs = 5000;           // 추가한 것이 답에 나타나기를 기다리는 가장 긴 시간
    const string NoImage = "그림 없음";   // image가 null인 항목
    const decimal Step = 0.01m;

    readonly Label _title = new() { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    readonly Button _refresh;
    readonly CheckedListBox _list = new() { Width = 220, Height = 220, IntegralHeight = false, CheckOnClick = false };
    readonly Label _unsupported = new()
    {
        Text = "이 Vishamos 버전에는 UI 오브젝트가 없습니다", Size = new Size(220, 220), ForeColor = SystemColors.GrayText, Visible = false,
    };
    readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly Button _add = new() { Text = "추가", AutoSize = true };
    readonly Button _delete = new() { Text = "삭제", AutoSize = true };

    readonly TableLayoutPanel _fields = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Margin = new Padding(9, 6, 3, 3) };
    readonly ComboBox _image = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly Button _imageRefresh = new() { Text = "⟳", Width = 28, Height = 24 };
    readonly PoseSlider _xSlider = new(Step), _ySlider = new(Step), _sizeSlider = new(Step), _rzSlider = new(1);
    readonly CommitBox _x = Box(-2, 2, Step, 2), _y = Box(-2, 2, Step, 2), _size = Box(0.01m, 5, Step, 2);
    readonly CommitBox _rz = Box(-180, 180, 1, 0), _order = Box(0, 99, 1, 0);
    readonly Button _center = new() { Text = "가운데로", AutoSize = true };
    readonly System.Windows.Forms.Timer _sendTimer = new() { Interval = SendIntervalMs };   // 값이 바뀔 때만 돈다(상시 폴링 아님)

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null
    IReadOnlyList<VishamosObjectKind>? _kinds;
    IReadOnlyList<string> _images = [];
    string? _selected;         // 고른 줄의 uid
    string? _loaded;           // 값 칸에 채워 둔 uid
    string _listKey = "";      // 지금 목록의 uid와 이름. 같으면 다시 만들지 않는다
    readonly HashSet<string> _pending = new();   // 150ms를 기다리는 값 이름(_loaded의 것)
    int _unanswered;           // 보냈지만 config.get 답이 아직 안 온 수. 0보다 크면 값 칸을 덮지 않는다(§2.6)
    HashSet<string>? _beforeAdd;   // [추가]를 보낼 때 있던 uid. 그 뒤 처음 늘어난 것을 고른다
    int _addAnswers;           // 추가를 거부했다고 보기까지 남은 답 수
    long _addDeadline;
    bool _filling;             // 칸을 채우는 동안에는 보내지 않는다

    /// <summary>config.get을 보내 달라는 요청(탭이 보일 때, 연결이 생길 때, ⟳)</summary>
    public event Action? GetRequested;

    /// <summary>config.set을 보내 달라는 요청. 인자는 바꿀 키만 담은 JSON 객체</summary>
    public event Action<string>? SetRequested;

    /// <summary>space_images.get을 보내 달라는 요청</summary>
    public event Action? ImagesRequested;

    /// <summary>space_objects.get을 보내 달라는 요청</summary>
    public event Action? ObjectsRequested;

    static CommitBox Box(decimal min, decimal max, decimal step, int decimals) =>
        new() { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = 70, Anchor = AnchorStyles.Left };

    public VishamosUiTab()
    {
        var iconFont = new Font(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
        _refresh = new Button { Text = ModuleRow.RefreshGlyph, Font = iconFont };
        var side = _refresh.GetPreferredSize(Size.Empty).Height;
        _refresh.Size = new Size(side, side);
        var tips = new ToolTip();
        tips.SetToolTip(_refresh, "새로 고침");
        tips.SetToolTip(_imageRefresh, "그림 목록 새로 고침");

        var titleRow = Row(_title, _refresh);
        var addRow = Row(_kind, _add, _delete);
        var left = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.AddRange([titleRow, _list, _unsupported, addRow]);

        AddField("그림", Row(_image, _imageRefresh));
        AddSlider("x", _xSlider, _x, -1, 1);
        AddSlider("y", _ySlider, _y, -1, 1);
        AddSlider("크기", _sizeSlider, _size, 0.01m, 2);
        AddSlider("회전", _rzSlider, _rz, -180, 180);
        AddField("순서", Row(_order, new Label { Text = "클수록 앞", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 7, 3, 3) }));
        AddField("", _center);
        _order.ValueChanged += (_, _) => Queue("order");

        // 폭이 모자라면 값 칸이 목록 아래로 내려가고 세로로 스크롤한다(§2.1)
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(6) };
        root.Controls.Add(left);
        root.Controls.Add(_fields);
        Controls.Add(root);

        _refresh.Click += (_, _) => Reload();
        _imageRefresh.Click += (_, _) => ImagesRequested?.Invoke();
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_filling || Objects is not { } objects || _list.SelectedIndex < 0 || _list.SelectedIndex >= objects.Count) return;
            Flush();   // 다른 것을 고르기 전에 기다리던 값을 보낸다
            _selected = objects[_list.SelectedIndex].Uid;
            UpdateView();
        };
        _list.ItemCheck += (_, e) =>
        {
            if (_filling || Objects is not { } objects || e.Index >= objects.Count) return;
            Send(VishamosFrontObject.SetJson(objects[e.Index].Uid, new JsonObject { ["on"] = e.NewValue == CheckState.Checked }));
        };
        _kind.SelectedIndexChanged += (_, _) => UpdateEnabled();
        _add.Click += (_, _) => Add();
        _delete.Click += (_, _) => Delete();
        _image.SelectionChangeCommitted += (_, _) =>
        {
            Queue("image");
            Flush();   // 그림은 바로 보낸다(§2.6)
        };
        _center.Click += (_, _) =>
        {
            _filling = true;
            try { _x.Value = _y.Value = 0; }
            finally { _filling = false; }
            Queue("x");
            Queue("y");
            Flush();
        };
        _sendTimer.Tick += (_, _) => Flush();
        Disposed += (_, _) => _sendTimer.Dispose();
        VisibleChanged += (_, _) => { if (Visible) Reload(); };   // §2.8
        UpdateView();
    }

    // ── 화면 만들기 ─────────────────────────────────────────

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
        row.Controls.AddRange(controls);
        return row;
    }

    /// <summary>한 줄: 이름 | 내용(두 열)</summary>
    void AddField(string label, Control content)
    {
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        _fields.Controls.Add(content);
        _fields.SetColumnSpan(content, 2);
    }

    /// <summary>한 줄: 이름 | 슬라이더 | 값. 슬라이더 범위는 고정이고 밖의 값은 끝에 둔 채 칸에 실제 값을 보인다(§2.4)</summary>
    void AddSlider(string label, PoseSlider slider, CommitBox box, decimal min, decimal max)
    {
        slider.Width = 200;
        slider.SetLimits(min, max);
        slider.Scroll += (_, _) => box.Value = slider.Position;   // Scroll은 사용자가 움직일 때만 온다
        var key = box == _x ? "x" : box == _y ? "y" : box == _size ? "size" : "rz";
        box.ValueChanged += (_, _) =>
        {
            SpacePoseForm.ShowOnSlider(slider, box);
            Queue(key);
        };
        SpacePoseForm.ShowOnSlider(slider, box);
        _fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        _fields.Controls.Add(slider);
        _fields.Controls.Add(box);
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected)   // 끊기면 받은 값을 비우고 기다리던 값은 보내지 않는다(§1.2)
        {
            _config = null;
            _sendTimer.Stop();
            _pending.Clear();
            _unanswered = 0;
            _beforeAdd = null;
        }
        UpdateView();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    public void ApplyConfig(VishamosConfig config)
    {
        _config = config;
        if (_unanswered > 0) _unanswered--;
        if (_beforeAdd != null)
        {
            var added = Objects?.FirstOrDefault(o => !_beforeAdd.Contains(o.Uid));
            if (added != null && Environment.TickCount64 <= _addDeadline)
            {
                Flush();
                _selected = added.Uid;
                _beforeAdd = null;
            }
            else if (--_addAnswers <= 0 || Environment.TickCount64 > _addDeadline) _beforeAdd = null;   // 거부됨
        }
        UpdateView();
    }

    public void SetImages(IReadOnlyList<string>? images)
    {
        _images = images ?? [];
        if (CurrentObject is { } o)
        {
            // 고른 값이 아직 답에 없으면 콤보의 값을 그대로 둔다
            _filling = true;
            try { FillImages(_unanswered > 0 ? SelectedImage : o.Image); }
            finally { _filling = false; }
        }
    }

    public void SetObjectKinds(IReadOnlyList<VishamosObjectKind>? kinds)
    {
        _kinds = kinds;
        var ids = (kinds ?? []).Select(k => k.Id).ToList();
        if (!ids.SequenceEqual(_kind.Items.Cast<string>()))
        {
            var keep = _kind.SelectedItem as string;
            _kind.Items.Clear();
            foreach (var id in ids) _kind.Items.Add(id);
            _kind.SelectedIndex = ids.Count == 0 ? -1 : Math.Max(0, ids.IndexOf(keep ?? ""));
        }
        UpdateEnabled();
    }

    // ── 화면 맞추기 ─────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    IReadOnlyList<VishamosFrontObject>? Objects => _config?.FrontObjects;

    VishamosFrontObject? CurrentObject => Objects?.FirstOrDefault(o => o.Uid == _selected);

    void Reload()
    {
        if (!IsConnected) return;
        _unanswered = 0;   // 답이 빠진 전송이 있어도 새로 고치면 받은 값을 따른다
        GetRequested?.Invoke();
        ObjectsRequested?.Invoke();
        ImagesRequested?.Invoke();
    }

    /// <summary>받은 값으로 목록과 값 칸을 맞춘다. 고른 줄은 uid로 유지하고, 바뀐 것만 고친다(§2.6). 보내지 않는다</summary>
    void UpdateView()
    {
        var objects = Objects ?? [];
        var names = VishamosFrontObject.Names(objects);
        _filling = true;
        try
        {
            _title.Text = $"UI 오브젝트 {objects.Count} / {VishamosFrontObject.MaxCount}";
            var unsupported = _config != null && _config.FrontObjects == null;
            _list.Visible = !unsupported;
            _unsupported.Visible = unsupported;

            // 고른 것이 없어졌으면 그 자리(없으면 이전 줄)를 고른다
            if (objects.Count > 0 && !objects.Any(o => o.Uid == _selected))
                _selected = objects[Math.Clamp(_list.SelectedIndex, 0, objects.Count - 1)].Uid;

            var key = string.Join("\n", objects.Select((o, i) => $"{o.Uid}:{names[i]}"));
            if (key != _listKey)
            {
                _listKey = key;
                _list.BeginUpdate();
                _list.Items.Clear();
                for (var i = 0; i < objects.Count; i++) _list.Items.Add(names[i], objects[i].On);
                _list.EndUpdate();
            }
            else if (_unanswered == 0)
            {
                for (var i = 0; i < objects.Count; i++)
                    if (_list.GetItemChecked(i) != objects[i].On) _list.SetItemChecked(i, objects[i].On);
            }
            var index = objects.ToList().FindIndex(o => o.Uid == _selected);
            if (_list.SelectedIndex != index) _list.SelectedIndex = index;

            if (CurrentObject is { } current) LoadFields(current);
            else
            {
                _loaded = null;
                _sendTimer.Stop();
                _pending.Clear();
            }
        }
        finally { _filling = false; }
        UpdateEnabled();
    }

    /// <summary>값 칸을 채운다(_filling 안에서 부른다). 같은 것을 보고 있을 때는 바꾸는 중이거나 보내는 중인 값을 덮지 않는다</summary>
    void LoadFields(VishamosFrontObject o)
    {
        bool other = o.Uid != _loaded;
        if (other)
        {
            _sendTimer.Stop();
            _pending.Clear();
            _loaded = o.Uid;
        }
        else if (_unanswered > 0) return;

        if (other || !_pending.Contains("image")) FillImages(o.Image);
        LoadValue("x", _x, _xSlider, o.X, other);
        LoadValue("y", _y, _ySlider, o.Y, other);
        LoadValue("size", _size, _sizeSlider, o.Size, other);
        LoadValue("rz", _rz, _rzSlider, o.Rz, other);
        LoadValue("order", _order, null, o.Order, other);
    }

    void LoadValue(string key, CommitBox box, PoseSlider? slider, double value, bool other)
    {
        if (!other && (_pending.Contains(key) || box.Editing || slider?.Capture == true)) return;
        var next = (decimal)Math.Clamp(value, (double)box.Minimum, (double)box.Maximum);
        // 180과 −180은 같은 방향이다. 그대로 넣으면 180까지 끈 슬라이더가 반대쪽 끝으로 튄다
        if (!other && key == "rz" && (next - box.Value) % 360m == 0) return;
        box.Value = next;
    }

    string? SelectedImage => _image.SelectedIndex <= 0 ? null : (string)_image.SelectedItem!;

    /// <summary>그림 콤보를 맞춘다. 저장된 그림이 목록에 없어도 그 이름을 보인다. 항목이 같으면 다시 채우지 않는다</summary>
    void FillImages(string? selected)
    {
        var items = new List<string> { NoImage };
        items.AddRange(_images);
        if (selected != null && !items.Contains(selected)) items.Add(selected);
        if (!items.SequenceEqual(_image.Items.Cast<string>()))
        {
            _image.Items.Clear();
            foreach (var item in items) _image.Items.Add(item);
        }
        var index = selected == null ? 0 : items.IndexOf(selected);
        if (_image.SelectedIndex != index) _image.SelectedIndex = index;
    }

    void UpdateEnabled()
    {
        var supported = IsConnected && Objects != null;
        var current = supported ? CurrentObject : null;
        _refresh.Enabled = IsConnected;
        _list.Enabled = _kind.Enabled = supported;
        _add.Enabled = supported && _kind.SelectedIndex >= 0 && Objects!.Count < VishamosFrontObject.MaxCount;
        _delete.Enabled = current != null;
        _fields.Enabled = current != null;
        _image.Enabled = current != null && _kinds?.FirstOrDefault(k => k.Id == current.Preset)?.Image != false;   // 종류를 모를 때는 막지 않는다
    }

    // ── 보내기 ──────────────────────────────────────────────

    /// <summary>값 칸이 바뀌었다: 150ms 뒤에(계속 바뀌면 150ms마다) 보낸다</summary>
    void Queue(string key)
    {
        if (_filling || _loaded == null) return;
        _pending.Add(key);
        _sendTimer.Start();   // 이미 돌고 있으면 그대로 둬, 끄는 중에도 150ms마다 보낸다
    }

    /// <summary>기다리던 값을 바로 보낸다: 고른 것의 바뀐 값만</summary>
    void Flush()
    {
        _sendTimer.Stop();
        if (_loaded == null || _pending.Count == 0) return;
        var keys = _pending.ToList();   // 칸의 Value를 읽으면 입력 중인 값이 확정되며 _pending이 바뀔 수 있다
        _pending.Clear();
        var values = new JsonObject();
        foreach (var key in keys)
            values[key] = key switch
            {
                "image" => SelectedImage,
                "x" => (double)Math.Round(_x.Value, 2),
                "y" => (double)Math.Round(_y.Value, 2),
                "size" => (double)Math.Round(_size.Value, 2),
                "rz" => (int)Math.Round(_rz.Value),
                _ => (int)Math.Round(_order.Value),
            };
        Send(VishamosFrontObject.SetJson(_loaded, values));
    }

    void Send(string data)
    {
        if (!IsConnected) return;
        _unanswered++;
        SetRequested?.Invoke(data);
    }

    /// <summary>고른 종류를 화면 가운데에 놓는다. 답에 새로 생긴 uid를 고른다(§2.3)</summary>
    void Add()
    {
        if (Objects is not { } objects || _kind.SelectedItem is not string kind || objects.Count >= VishamosFrontObject.MaxCount) return;
        Flush();
        _beforeAdd = objects.Select(o => o.Uid).ToHashSet();
        Send(new JsonObject { ["front_object_add"] = kind }.ToJsonString());
        _addAnswers = _unanswered;   // 앞서 보낸 것의 답과 이번 답까지 늘지 않으면 거부된 것
        _addDeadline = Environment.TickCount64 + AddWaitMs;
    }

    /// <summary>고른 것을 지우고 다음 줄(없으면 이전 줄)을 고른다. 확인 창은 없다(§2.3)</summary>
    void Delete()
    {
        if (Objects is not { } objects || CurrentObject is not { } current) return;
        Flush();
        var index = objects.ToList().FindIndex(o => o.Uid == current.Uid);
        var next = index + 1 < objects.Count ? objects[index + 1] : index > 0 ? objects[index - 1] : null;
        Send(VishamosFrontObject.SetJson(current.Uid, null));
        if (next == null) return;
        _selected = next.Uid;
        UpdateView();
    }
}
