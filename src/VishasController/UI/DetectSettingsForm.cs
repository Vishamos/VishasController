using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using VishasController.Detect;
using VishasController.Net;
using Mat = OpenCvSharp.Mat;

namespace VishasController.UI;

/// <summary>
/// 감지 설정 창(모달, 명세 08 §7). 감시용 장면 하나의 묶음·항목·영역·기준 이미지·판정 값·감지 키를 고친다.
/// 창이 열려 있는 동안 감시 장면을 반복 캡처해 항목 점수와 묶음 판정을 보여 준다(§7.6, 닫으면 멈춤).
/// 예외 메시지·경로는 화면에 쓰지 않고 예외 종류만 보인다(§8).
/// </summary>
public sealed class DetectSettingsForm : Form
{
    static readonly TimeSpan LivePeriod = TimeSpan.FromMilliseconds(100);   // §4.8
    static readonly TimeSpan LiveRetry = TimeSpan.FromSeconds(1);

    sealed record Orig(DetectGroup Group, string Name, List<(DetectItem Item, string Name)> Items);

    readonly string _sceneUuid;
    readonly ObsConnection _obs;
    readonly DetectConfig _config;
    readonly bool _loadFailed;
    readonly Dictionary<DetectItem, Mat> _images = new();   // 기준 이미지(저장 때 파일로 씀)
    readonly Dictionary<DetectItem, Label> _scoreLabels = new();
    readonly Dictionary<DetectItem, (DetectGroup Group, PictureBox Pic, Label Text)> _previews = new();
    readonly Dictionary<DetectGroup, Label> _judgeLabels = new();
    readonly Dictionary<DetectGroup, GroupJudge> _judges = new();
    readonly CancellationTokenSource _cts = new();
    List<Orig> _orig = new();   // 마지막으로 읽거나 저장한 때의 이름(파일 이름 변경·삭제 판단용)
    bool _dirty;
    Action<Rectangle>? _armed;     // `영역`을 눌러 스냅샷 드래그를 기다리는 대상
    Button? _armedButton;
    Font? _boldFont;

    readonly SnapshotView _view = new() { Dock = DockStyle.Fill };
    readonly Label _coords = new() { AutoSize = true, Margin = new Padding(12, 7, 3, 3) };
    readonly Label _zoomText = new() { AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
    readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
    readonly FlowLayoutPanel _groupsPanel = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
    };
    readonly Button _refresh = new() { Text = "스냅샷 새로 고침", AutoSize = true };

    public DetectSettingsForm(string sceneUuid, string sceneName, ObsConnection obs)
    {
        _sceneUuid = sceneUuid;
        _obs = obs;
        var loaded = DetectStore.Load(sceneUuid);
        _loadFailed = loaded == null;
        _config = loaded ?? new DetectConfig();
        foreach (var g in _config.Groups)
            foreach (var i in g.Items)
                if (DetectStore.ReadImage(sceneUuid, g.Name, i.Name) is { } m) _images[i] = m;
        SnapshotOrig();

        Text = $"감지 설정 - {sceneName}";
        Size = new Size(1400, 780);
        MinimumSize = new Size(900, 500);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        ShowInTaskbar = false;

        // 맨 위 한 줄(§7.0): 왼쪽 스냅샷 도구, 오른쪽 저장·닫기
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        _refresh.Click += async (_, _) => await RefreshSnapshotAsync();
        var zoomOut = new Button { Text = "−", AutoSize = true };
        var zoomIn = new Button { Text = "+", AutoSize = true };
        var fit = new Button { Text = "맞춤", AutoSize = true };
        zoomOut.Click += (_, _) => _view.ZoomBy(1f / 1.25f);
        zoomIn.Click += (_, _) => _view.ZoomBy(1.25f);
        fit.Click += (_, _) => _view.Fit();
        tools.Controls.AddRange([_refresh, zoomOut, _zoomText, zoomIn, fit, _coords]);
        _view.ZoomChanged += UpdateZoomText;
        _view.CanvasPointChanged += p => UpdateCoords(p);
        _view.RegionSelected += OnRegionSelected;
        UpdateZoomText();
        UpdateCoords(null);

        var save = new Button { Text = "저장", AutoSize = true };
        var close = new Button { Text = "닫기", AutoSize = true };
        save.Click += (_, _) => Save();
        close.Click += (_, _) => Close();
        // 도구 칸이 남는 너비를 모두 가져, 좌표 글자 길이가 바뀌어도 저장·닫기가 움직이지 않는다
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 1, Padding = new Padding(3),
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        top.Controls.Add(tools, 0, 0);
        top.Controls.Add(save, 1, 0);
        top.Controls.Add(close, 2, 0);

        // 왼쪽 스냅샷 | 조절 막대(§7.0a) | 오른쪽 묶음. 창 크기가 바뀌면 스냅샷 쪽만 늘고 줄어든다
        var body = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };

        // 오른쪽: 묶음 목록
        var add = new Button { Text = "+ 묶음 추가 ▼", AutoSize = true };
        var addMenu = new ContextMenuStrip();
        addMenu.Items.Add("토글", null, (_, _) => AddGroup(GroupKind.Toggle));
        addMenu.Items.Add("전환", null, (_, _) => AddGroup(GroupKind.Switch));
        add.Click += (_, _) => addMenu.Show(add, new Point(0, add.Height));
        var addBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        addBar.Controls.Add(add);
        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_groupsPanel);
        right.Controls.Add(addBar);
        _groupsPanel.SizeChanged += (_, _) => ResizeGroups();

        right.Dock = DockStyle.Fill;
        _view.Dock = DockStyle.Fill;
        body.Panel1.Controls.Add(_view);
        body.Panel2.Controls.Add(right);
        // 최소 폭·막대 위치는 컨트롤 크기가 정해진 뒤에 넣어야 예외가 나지 않는다. 막대 위치는 저장하지 않고 매번 55%
        Load += (_, _) =>
        {
            body.Panel2MinSize = LogicalToDeviceUnits(Panel2MinWidth);
            body.Panel1MinSize = LogicalToDeviceUnits(300);
            var max = body.Width - body.Panel2MinSize - body.SplitterWidth;
            body.SplitterDistance = Math.Clamp(body.Width * 55 / 100, body.Panel1MinSize, Math.Max(body.Panel1MinSize, max));
        };

        // 맨 아래: 상태 줄
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false };
        bottom.Controls.Add(_status);

        Controls.Add(body);
        Controls.Add(top);
        Controls.Add(bottom);
        CancelButton = close;

        RebuildGroups();

        Shown += async (_, _) =>
        {
            if (_loadFailed && MessageBox.Show(this,
                    "감지 설정 파일을 읽지 못했습니다. 비어 있는 설정으로 시작하며, 저장하면 덮어씁니다. 계속할까요?",
                    "감지 설정", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                Close();
                return;
            }
            await RefreshSnapshotAsync();
            await LiveLoopAsync(_cts.Token);
        };
        FormClosing += (_, e) =>
        {
            if (_dirty && MessageBox.Show(this, "저장하지 않은 변경이 있습니다. 그래도 닫을까요?", "감지 설정",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                e.Cancel = true;
        };
        FormClosed += (_, _) =>
        {
            _cts.Cancel();
            ClearPreviews();
            foreach (var m in _images.Values) m.Dispose();
            _images.Clear();
            _boldFont?.Dispose();
        };
    }

    // ───────── 상태 ─────────

    void SnapshotOrig() =>
        _orig = _config.Groups.Select(g => new Orig(g, g.Name, g.Items.Select(i => (i, i.Name)).ToList())).ToList();

    void Touch()
    {
        if (_dirty) return;
        _dirty = true;
        Text += " *";
    }

    void SetStatus(string text) => _status.Text = text;

    static string Describe(Exception e) => e.GetType().Name;

    void UpdateZoomText() => _zoomText.Text = $"{_view.Zoom * 100:0}%";

    void UpdateCoords(Point? p)
    {
        var sel = _view.Selection is { } s ? $"  선택 [{s.X}, {s.Y}, {s.Width}, {s.Height}]" : "";
        _coords.Text = (p is { } c ? $"x {c.X}  y {c.Y}" : "x -  y -") + sel;
    }

    // ───────── 스냅샷·캡처 ─────────

    /// <summary>감시 장면을 JPG로 받는다(명세 08 §5.2). 실패는 예외</summary>
    Task<byte[]> CaptureBytesAsync(CancellationToken ct) => DetectEngine.CaptureAsync(_obs, _sceneUuid, ct);

    async Task RefreshSnapshotAsync()
    {
        _refresh.Enabled = false;
        try
        {
            var bytes = await CaptureBytesAsync(_cts.Token);
            using var ms = new MemoryStream(bytes);
            using var tmp = new Bitmap(ms);
            _view.SetImage(new Bitmap(tmp));   // 스트림에서 떼어 낸 사본
            RefreshOverlays();
            SetStatus("");
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception e) { SetStatus($"스냅샷 실패 ({Describe(e)})"); }
        finally { if (!IsDisposed) _refresh.Enabled = true; }
    }

    /// <summary>항목 영역에서 기준 이미지를 잘라 저장해 둔다(§7.5). 파일은 저장 때 쓴다</summary>
    async Task CaptureItemAsync(DetectGroup g, DetectItem item)
    {
        var r = g.RegionOf(g.Items.IndexOf(item));
        if (r == null) { SetStatus("영역을 먼저 잡으세요"); return; }
        Mat? frame = null;
        try
        {
            var bytes = await CaptureBytesAsync(_cts.Token);
            frame = DetectEngine.Decode(bytes);
            if (frame == null) { SetStatus("캡처 실패 (이미지 해석 불가)"); return; }
            if (r[0] < 0 || r[1] < 0 || (long)r[0] + r[2] > frame.Width || (long)r[1] + r[3] > frame.Height)
            {
                SetStatus("영역이 캔버스 밖입니다");
                return;
            }
            using var crop = new Mat(frame, new OpenCvSharp.Rect(r[0], r[1], r[2], r[3]));
            if (_images.Remove(item, out var old)) old.Dispose();
            _images[item] = crop.Clone();
            if (_judges.TryGetValue(g, out var jg)) jg.Reset();
            UpdatePreview(item);
            Touch();
            SetStatus("기준 이미지를 캡처했습니다(저장 전)");
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception e) { SetStatus($"캡처 실패 ({Describe(e)})"); }
        finally { frame?.Dispose(); }
    }

    // ───────── 실시간 점수(§7.6) ─────────

    async Task LiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var wait = LivePeriod;
            var sw = Stopwatch.StartNew();
            Mat? frame = null;
            try
            {
                var bytes = await CaptureBytesAsync(ct);
                frame = await Task.Run(() => DetectEngine.Decode(bytes), ct);
                if (ct.IsCancellationRequested) break;
                if (frame != null) UpdateScores(frame);
                if (frame != null && _status.Text.StartsWith("실시간 점수 멈춤")) SetStatus("");   // 다시 성공하면 멈춤 표시만 지운다(다른 문구는 둔다)
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                SetStatus($"실시간 점수 멈춤 ({Describe(e)})");
                wait = LiveRetry;
            }
            finally { frame?.Dispose(); }

            var rest = wait - sw.Elapsed;
            if (rest > TimeSpan.Zero)
            {
                try { await Task.Delay(rest, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    void UpdateScores(Mat frame)
    {
        _boldFont ??= new Font(Font, FontStyle.Bold);
        foreach (var g in _config.Groups)
        {
            if (!_judgeLabels.TryGetValue(g, out var judgeLabel)) continue;
            var templates = new List<Mat>();
            foreach (var i in g.Items)
                if (_images.TryGetValue(i, out var m)) templates.Add(m);
            var scores = templates.Count == g.Items.Count ? DetectEngine.Score(frame, g, templates) : null;

            if (scores == null)
            {
                SetText(judgeLabel, g.Items.Count == 0 ? "항목 없음" : "영역·기준 이미지 필요");
                foreach (var i in g.Items) ShowScore(i, "-", false);
                continue;
            }
            var judge = _judges[g];
            judge.Feed(scores);
            for (var k = 0; k < g.Items.Count; k++)
            {
                var lead = judge.Leader == k;
                ShowScore(g.Items[k], scores[k].ToString("0.00") + (lead ? " ◀" : ""), lead);
            }
            SetText(judgeLabel, !judge.HasConfirmed ? "판정 중"
                : judge.Confirmed is { } c ? "판정: " + g.Items[c].Name : "판정: 선택 없음");
        }
    }

    void ShowScore(DetectItem item, string text, bool lead)
    {
        if (!_scoreLabels.TryGetValue(item, out var l)) return;
        SetText(l, text);
        var font = lead ? _boldFont! : Font;
        if (!ReferenceEquals(l.Font, font)) l.Font = font;
    }

    static void SetText(Label l, string text)
    {
        if (l.Text != text) l.Text = text;
    }

    // ───────── 영역 ─────────

    const string PickHint = "스냅샷에서 드래그해 영역을 잡으세요";

    /// <summary>영역 잡기 시작(§7.4a). 잡는 중인 단추를 다시 누르면 취소</summary>
    void Arm(Button button, Action<Rectangle> assign)
    {
        var again = _armedButton == button;
        CancelPick();
        if (again) return;
        _armed = assign;
        _armedButton = button;
        button.BackColor = Color.Gold;
        _view.Picking = true;
        SetStatus(PickHint);
    }

    /// <summary>영역 잡기를 끝내고 단추 색·커서·점선·선택 글자·안내를 되돌린다</summary>
    void CancelPick()
    {
        if (_armedButton != null) _armedButton.UseVisualStyleBackColor = true;
        _armed = null;
        _armedButton = null;
        _view.Picking = false;
        UpdateCoords(null);
        if (_status.Text == PickHint) SetStatus("");
    }

    /// <summary>영역 잡는 중의 Esc는 창을 닫지 않고 취소만 한다</summary>
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape && _armed != null)
        {
            CancelPick();
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    void OnRegionSelected(Rectangle r)
    {
        var assign = _armed;
        CancelPick();
        assign?.Invoke(r);
    }

    void RefreshOverlays()
    {
        _view.Overlays.Clear();
        foreach (var g in _config.Groups)
            for (var i = 0; i < g.Items.Count; i++)
                if (g.RegionOf(i) is { } r && (g.Kind == GroupKind.Toggle || i == 0))
                    _view.Overlays.Add(new Rectangle(r[0], r[1], r[2], r[3]));
        _view.Invalidate();
    }

    static string RegionText(int[]? r) =>
        r is { Length: 4 } ? $"{r[0]},{r[1]} {r[2]}×{r[3]}" : "영역 없음";

    // ───────── 묶음·항목 편집 ─────────

    void AddGroup(GroupKind kind)
    {
        var g = new DetectGroup
        {
            Name = UniqueName("묶음", _config.Groups.Select(x => x.Name)),
            Kind = kind,
        };
        g.Items.Add(new DetectItem { Name = "항목1" });
        _config.Groups.Add(g);
        Touch();
        RebuildGroups();
    }

    void RemoveGroup(DetectGroup g)
    {
        foreach (var i in g.Items) DropImage(i);
        _config.Groups.Remove(g);
        Touch();
        RebuildGroups();
    }

    void AddItem(DetectGroup g)
    {
        g.Items.Add(new DetectItem { Name = UniqueName("항목", g.Items.Select(x => x.Name)) });
        Touch();
        RebuildGroups();
    }

    void RemoveItem(DetectGroup g, DetectItem item)
    {
        DropImage(item);
        g.Items.Remove(item);
        Touch();
        RebuildGroups();
    }

    void DropImage(DetectItem item)
    {
        if (_images.Remove(item, out var m)) m.Dispose();
    }

    static string UniqueName(string prefix, IEnumerable<string> used)
    {
        var set = used.ToHashSet();
        var n = 1;
        while (set.Contains(prefix + n)) n++;
        return prefix + n;
    }

    // ───────── 화면 만들기 ─────────

    void RebuildGroups()
    {
        CancelPick();
        _groupsPanel.SuspendLayout();
        ClearPreviews();
        foreach (var c in _groupsPanel.Controls.Cast<Control>().ToList())
        {
            _groupsPanel.Controls.Remove(c);
            c.Dispose();
        }
        _scoreLabels.Clear();
        _keySlots.Clear();
        _judgeLabels.Clear();
        _judges.Clear();
        foreach (var g in _config.Groups)
        {
            _judges[g] = new GroupJudge(g);
            _groupsPanel.Controls.Add(BuildGroup(g));
        }
        foreach (var s in _keySlots) FillKeys(s);   // 나중에 만든 칸이 쓰는 키도 앞 칸 목록에서 뺀다
        ResizeGroups();
        _groupsPanel.ResumeLayout(true);
        RefreshOverlays();
    }

    void ResizeGroups()
    {
        var w = _groupsPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8;
        foreach (Control c in _groupsPanel.Controls) c.MinimumSize = new Size(Math.Max(300, w), 0);
    }

    static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Margin = new Padding(0) };

    static Label Lbl(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(6, 7, 3, 3) };

    /// <summary>항목 줄 구분선(§7.5b). 폭은 열에서 가장 넓은 줄에 맞춰지고, 스스로 열을 넓히지 않는다</summary>
    static Label Separator() => new()
    {
        AutoSize = false, Size = new Size(1, 1), Anchor = AnchorStyles.Left | AnchorStyles.Right,
        BackColor = SystemColors.ControlDark, Margin = new Padding(3, 2, 3, 2),
    };

    static Button Btn(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true };
        b.Click += (_, _) => click();
        return b;
    }

    GroupBox BuildGroup(DetectGroup g)
    {
        var box = new GroupBox { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
        var col = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            Location = new Point(6, 18),
        };
        box.Controls.Add(col);

        // 이름 줄
        var head = Row();
        head.Controls.Add(Lbl("묶음"));
        head.Controls.Add(NameBox(g.Name, v => g.Name = v, 140));
        head.Controls.Add(Lbl(g.Kind == GroupKind.Toggle ? "(토글)" : "(전환)"));
        if (g.Kind == GroupKind.Switch)
        {
            var regionButton = new Button { Text = "영역", AutoSize = true };
            regionButton.Click += (_, _) => Arm(regionButton, r => SetRegion(g, null, r));
            head.Controls.Add(regionButton);
            head.Controls.Add(Lbl(RegionText(g.Region)));
        }
        head.Controls.Add(Btn("삭제", () => RemoveGroup(g)));
        col.Controls.Add(head);

        // 판정 줄(§4.7)
        var judge = Row();
        judge.Controls.Add(Lbl("판정: 연속"));
        judge.Controls.Add(Num(g.ConfirmFrames, 1, 10, 1, 0, v => g.ConfirmFrames = (int)v, g));
        judge.Controls.Add(Lbl("최소 점수"));
        judge.Controls.Add(Num((decimal)g.MinScore, 0, 1, 0.05m, 2, v => g.MinScore = (double)v, g));
        judge.Controls.Add(Lbl("최소 차이"));
        judge.Controls.Add(Num((decimal)g.MinMargin, 0, 0.5m, 0.05m, 2, v => g.MinMargin = (double)v, g));
        var judgeLabel = Lbl("-");
        _judgeLabels[g] = judgeLabel;
        judge.Controls.Add(judgeLabel);
        col.Controls.Add(judge);

        // 항목 줄
        foreach (var item in g.Items.ToList())
        {
            col.Controls.Add(Separator());
            var row = Row();
            row.Controls.Add(NameBox(item.Name, v => item.Name = v, 90));
            row.Controls.Add(Lbl("키"));
            row.Controls.Add(KeyBox(() => item.Key, v => item.Key = v));
            if (g.Kind == GroupKind.Toggle)
            {
                var regionButton = new Button { Text = "영역", AutoSize = true };
                regionButton.Click += (_, _) => Arm(regionButton, r => SetRegion(g, item, r));
                row.Controls.Add(regionButton);
                row.Controls.Add(Lbl(RegionText(item.Region)));
            }
            row.Controls.Add(Btn("캡처", () => _ = CaptureItemAsync(g, item)));
            var pic = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Height = PreviewHeight, Width = PreviewHeight, Margin = new Padding(3) };
            var previewText = new Label { AutoSize = true, Margin = new Padding(0, 7, 3, 3) };
            _previews[item] = (g, pic, previewText);
            UpdatePreview(item);
            row.Controls.Add(pic);
            row.Controls.Add(previewText);
            var score = new Label { Text = "-", Width = 60, Margin = new Padding(6, 7, 3, 3) };
            _scoreLabels[item] = score;
            row.Controls.Add(score);
            var side = LogicalToDeviceUnits(26);   // §7.5a 정사각형
            var remove = new Button { Text = "−", AutoSize = false, Size = new Size(side, side) };
            remove.Click += (_, _) => RemoveItem(g, item);
            row.Controls.Add(remove);
            col.Controls.Add(row);
        }
        // "(없음)" 줄: 감지 키만(§7.3)
        col.Controls.Add(Separator());
        var none = Row();
        none.Controls.Add(Lbl("(없음)"));
        none.Controls.Add(Lbl("키"));
        none.Controls.Add(KeyBox(() => g.NoneKey, v => g.NoneKey = v));
        col.Controls.Add(none);
        col.Controls.Add(Btn("+ 항목", () => AddItem(g)));
        return box;
    }

    // ───────── 감지 키 목록(§4.11, §4.11a) ─────────

    /// <summary>목록 항목: 코드 null은 빈 값</summary>
    sealed record KeyChoice(int? Code)
    {
        public override string ToString() => Code is { } c ? ((Keys)c).ToString() : "";
    }

    sealed record KeySlot(ComboBox Combo, Func<int?> Get, Action<int?> Set);

    readonly List<KeySlot> _keySlots = new();
    bool _fillingKeys;

    /// <summary>감지 키 목록. 같은 감시 장면의 다른 곳에서 쓰는 키는 뺀다. 하나를 바꾸면 다른 목록을 다시 채운다</summary>
    ComboBox KeyBox(Func<int?> get, Action<int?> set)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70, Margin = new Padding(3) };
        var slot = new KeySlot(combo, get, set);
        _keySlots.Add(slot);
        FillKeys(slot);
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (_fillingKeys) return;
            set((combo.SelectedItem as KeyChoice)?.Code);
            Touch();
            foreach (var other in _keySlots) if (other != slot) FillKeys(other);
        };
        return combo;
    }

    void FillKeys(KeySlot slot)
    {
        var usedElsewhere = _keySlots.Where(s => s != slot).Select(s => s.Get()).OfType<int>().ToHashSet();
        var mine = slot.Get();
        _fillingKeys = true;
        try
        {
            slot.Combo.Items.Clear();
            slot.Combo.Items.Add(new KeyChoice(null));
            for (var c = PresetKey.DetectFirst; c <= PresetKey.DetectLast; c++)
                if (!usedElsewhere.Contains(c)) slot.Combo.Items.Add(new KeyChoice(c));
            var index = slot.Combo.Items.Cast<KeyChoice>().ToList().FindIndex(k => k.Code == mine);
            slot.Combo.SelectedIndex = Math.Max(0, index);
        }
        finally { _fillingKeys = false; }
    }

    const int PreviewHeight = 32;
    const int Panel2MinWidth = 480;   // 판정 줄 한 줄(연속·최소 점수·최소 차이·판정 글자)이 들어가는 폭 + 스크롤바 여유

    /// <summary>항목 줄의 기준 이미지 미리보기와 `미캡처`·`다시 캡처` 표시를 메모리 이미지 기준으로 갱신한다(§7.5)</summary>
    void UpdatePreview(DetectItem item)
    {
        if (!_previews.TryGetValue(item, out var p)) return;
        var old = p.Pic.Image;
        p.Pic.Image = null;
        old?.Dispose();
        if (!_images.TryGetValue(item, out var mat))
        {
            p.Pic.Width = PreviewHeight;
            p.Text.Text = "미캡처";
            p.Text.ForeColor = ForeColor;
            return;
        }
        try
        {
            OpenCvSharp.Cv2.ImEncode(".png", mat, out var bytes);
            using var ms = new MemoryStream(bytes);
            using var tmp = new Bitmap(ms);
            p.Pic.Image = new Bitmap(tmp);   // 스트림에서 떼어 낸 사본
            p.Pic.Width = Math.Clamp(PreviewHeight * mat.Width / Math.Max(1, mat.Height), 8, 120);
        }
        catch (Exception e)
        {
            SetStatus($"미리보기 실패 ({Describe(e)})");
        }
        var r = p.Group.RegionOf(p.Group.Items.IndexOf(item));
        var stale = r != null && (r[2] != mat.Width || r[3] != mat.Height);
        p.Text.Text = stale ? "다시 캡처" : "";
        p.Text.ForeColor = Color.Firebrick;
    }

    void ClearPreviews()
    {
        foreach (var p in _previews.Values) p.Pic.Image?.Dispose();
        _previews.Clear();
    }

    TextBox NameBox(string text, Action<string> set, int width)
    {
        var box = new HalfWidthTextBox { Text = text, Width = width, MaxLength = 32 };
        box.TextChanged += (_, _) => { set(box.Text); Touch(); };
        return box;
    }

    NumericUpDown Num(decimal value, decimal min, decimal max, decimal step, int places, Action<decimal> set, DetectGroup g)
    {
        var n = new NumericUpDown
        {
            Minimum = min, Maximum = max, Increment = step, DecimalPlaces = places, Width = 60,
            Value = Math.Clamp(value, min, max),
        };
        n.ValueChanged += (_, _) =>
        {
            set(n.Value);
            if (_judges.TryGetValue(g, out var j)) j.Reset();   // 바뀐 판정 값으로 바로 다시 센다(§7.6)
            Touch();
        };
        return n;
    }

    void SetRegion(DetectGroup g, DetectItem? item, Rectangle r)
    {
        var region = new[] { r.X, r.Y, r.Width, r.Height };
        if (item == null) g.Region = region; else item.Region = region;
        Touch();
        RebuildGroups();   // 영역 글자와 노란 테두리를 다시 그린다
    }

    // ───────── 저장(§7.7) ─────────

    bool NamesValid()
    {
        foreach (var g in _config.Groups)
        {
            if (!DetectConfig.IsValidName(g.Name) || g.Items.Any(i => !DetectConfig.IsValidName(i.Name)))
            {
                MessageBox.Show(this,
                    "이름은 1∼32자이며 \\ / : * ? \" < > | 와 제어 문자, 앞뒤 공백, 끝의 점, Windows 예약 이름(CON, NUL, COM1 등)을 쓸 수 없습니다.",
                    "감지 설정", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        return true;
    }

    void Save()
    {
        if (!NamesValid()) return;
        try
        {
            _config.DedupeNames();   // 파일 이름 변경 전에 최종 이름을 정한다(§4.4)

            // 지운 묶음·항목의 기준 이미지를 먼저 지운다(같은 이름으로 새로 만든 경우를 위해)
            foreach (var o in _orig.Where(o => !_config.Groups.Contains(o.Group)))
                DetectStore.DeleteGroup(_sceneUuid, o.Name);
            var kept = _orig.Where(o => _config.Groups.Contains(o.Group)).ToList();
            foreach (var o in kept.Where(o => o.Group.Name != o.Name))
                DetectStore.RenameGroup(_sceneUuid, o.Name, o.Group.Name);
            foreach (var o in kept)
                foreach (var (item, oldName) in o.Items)
                {
                    if (!o.Group.Items.Contains(item)) DetectStore.DeleteItem(_sceneUuid, o.Group.Name, oldName);
                    else if (item.Name != oldName) DetectStore.RenameItem(_sceneUuid, o.Group.Name, oldName, item.Name);
                }

            // 이름 바꾸기가 겹쳐 못 옮겨진 경우까지 덮도록 메모리의 이미지를 모두 쓴다
            foreach (var g in _config.Groups)
                foreach (var i in g.Items)
                    if (_images.TryGetValue(i, out var m)) DetectStore.WriteImage(_sceneUuid, g.Name, i.Name, m);

            DetectStore.Save(_sceneUuid, _config);
        }
        catch (Exception e)
        {
            // 경로가 섞일 수 있어 예외 종류만 보여 준다.
            MessageBox.Show(this, $"감지 설정을 저장하지 못했습니다. ({Describe(e)})", "감지 설정",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        SnapshotOrig();
        _dirty = false;
        Text = Text.TrimEnd('*', ' ');
        RebuildGroups();   // 겹친 이름에 붙은 _1 등을 화면에 반영
        SetStatus("저장했습니다");
    }
}
