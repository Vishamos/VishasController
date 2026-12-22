using System.Text.Json.Nodes;
using VishasController.Net;
using CommitBox = VishasController.UI.SpacePoseForm.CommitBox;
using PoseSlider = VishasController.UI.SpacePoseForm.PoseSlider;
using WrapNumericUpDown = VishasController.UI.SpacePoseForm.WrapNumericUpDown;

namespace VishasController.UI;

/// <summary>
/// 공간 설정 팝업(모달, 명세 12 §5.2): 투명 공간이 아닌 공간의 공간 프리셋 고르기·추가·삭제, 배경 면 편집, 캐릭터 위치, 소품.
/// 면이 없는 공간(`stage` 같은 맵)은 "배경" 묶음만 숨긴다(§5.0a).
/// 값은 바꾸면 바로 보내고(§5.3b) 컨트롤러에 저장한다(§5.6). 취소는 없다. 보내는 내용은 바뀐 면 하나(`space_faces`) 또는 위치(`space_pose`)뿐이다.
/// 연결이 끊겨 닫을 때는 보내지 않는다(저장은 한다, §5.3i).
/// </summary>
public sealed class SpaceSettingsForm : Form
{
    /// <summary>프리셋 목록의 한 줄. Preset이 null이고 IsAdd가 아니면 "원본"</summary>
    sealed record PresetItem(SpacePreset? Preset, bool IsAdd, string Text)
    {
        public override string ToString() => Text;
    }

    static readonly Dictionary<string, string> FaceNames = new() { ["back"] = "뒷면", ["floor"] = "바닥", ["ceiling"] = "천장", ["left"] = "왼쪽", ["right"] = "오른쪽" };
    const string OriginalFace = "원래 면";   // image가 null인 항목(§5.2f)
    const int SendIntervalMs = 150;   // 값이 계속 바뀌는 동안 이 간격으로 한 번씩 보낸다(§5.3b)
    const int SaveDelayMs = 1000;     // 마지막 변경 1초 뒤에 저장한다(§5.6)
    const int FitWaitMs = 3000;       // 맞춤 답을 기다리는 가장 긴 시간(§5.3g)
    const decimal PoseStep = 0.05m;
    const decimal SizeStep = 0.1m;
    const string NoObjectImage = "그림 없음";   // 소품 image가 null인 항목(§4.7)
    static readonly Color OutOfRangeBack = Color.FromArgb(255, 224, 224);   // 슬라이더 범위 밖 값 칸 배경(§5.2g)

    readonly string _spaceId;
    readonly IReadOnlyList<string> _faceIds;
    readonly PoseRangeSettings _poseRange;
    readonly SpacePresetBook _book;
    readonly Action<string> _send;
    readonly Action<string> _apply;
    readonly Action _requestImages;
    readonly Action _requestObjects;
    VishamosConfig _config;
    IReadOnlyList<string> _images;
    IReadOnlyList<VishamosObjectKind>? _kinds;

    readonly ListBox _list = new() { Width = 150, Height = 320, IntegralHeight = false };
    readonly TextBox _name = new() { Width = 200 };
    readonly Button _delete = new() { Text = "삭제", AutoSize = true };
    readonly GroupBox _bg = new() { Text = "배경", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly GroupBox _poseGroup = new() { Text = "캐릭터 위치", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly CheckedListBox _faceList = new() { Width = 110, IntegralHeight = false, CheckOnClick = false };
    readonly ComboBox _image = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly Button _imageRefresh = new() { Text = "⟳", Width = 28, Height = 24 };
    readonly Button _fit = new() { Text = "맞춤", AutoSize = true };
    readonly PoseSlider _fXs = new(PoseStep), _fYs = new(PoseStep), _fZs = new(PoseStep), _fSizeS = new(SizeStep);
    readonly CommitBox _fX = Box(-100, 100, PoseStep, 2), _fY = Box(-100, 100, PoseStep, 2), _fZ = Box(-100, 100, PoseStep, 2), _fSize = Box(0.1m, 200, SizeStep, 2);
    readonly CommitBox _repX = Box(1, 100, 1, 0), _repY = Box(1, 100, 1, 0);
    readonly PoseSlider _pXs = new(PoseStep), _pYs = new(PoseStep), _pZs = new(PoseStep), _pYawS = new(1);
    readonly CommitBox _pX = Box(-AxisRange.Limit, AxisRange.Limit, PoseStep, 2), _pY = Box(-AxisRange.Limit, AxisRange.Limit, PoseStep, 2), _pZ = Box(-AxisRange.Limit, AxisRange.Limit, PoseStep, 2);
    readonly CommitBox _pYaw = new WrapNumericUpDown { Minimum = -180, Maximum = 180, Increment = 5, DecimalPlaces = 0, Width = 60 };
    // 소품 절(§4.7)
    readonly GroupBox _objGroup = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly CheckedListBox _objList = new() { Width = 170, Height = 130, IntegralHeight = false, CheckOnClick = false };
    readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly Button _objAdd = new() { Text = "추가", AutoSize = true };
    readonly Button _objDelete = new() { Text = "고른 소품 삭제", AutoSize = true };
    readonly ComboBox _oImage = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly Button _oRefresh = new() { Text = "⟳", Width = 28, Height = 24 };
    readonly PoseSlider _oXs = new(PoseStep), _oYs = new(PoseStep), _oZs = new(PoseStep), _oSizeS = new(SizeStep), _oRxs = new(1), _oRys = new(1), _oRzs = new(1);
    readonly CommitBox _oX = Box(-100, 100, PoseStep, 2), _oY = Box(-100, 100, PoseStep, 2), _oZ = Box(-100, 100, PoseStep, 2), _oSize = Box(0.1m, 200, SizeStep, 2);
    readonly CommitBox _oRx = Box(-180, 180, 1, 0), _oRy = Box(-180, 180, 1, 0), _oRz = Box(-180, 180, 1, 0);
    readonly List<Control> _objFields = new();   // 고른 소품이 없으면 끄는 칸(그림 콤보는 따로)
    readonly Dictionary<string, HashSet<string>> _pendingObjs = new();   // 150ms를 기다리는 소품 uid → 바뀐 값 이름
    readonly List<CommitBox> _rangeBoxes = new();   // 슬라이더 양옆의 최소·최대 칸
    readonly List<Control> _needImage = new();      // 그림이 "원래 면"이면 끄는 칸(§5.2f)
    readonly System.Windows.Forms.Timer _sendTimer = new() { Interval = SendIntervalMs };   // 값이 바뀔 때만 돈다(상시 폴링 아님)
    readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = SaveDelayMs };
    readonly System.Windows.Forms.Timer _fitTimer = new() { Interval = FitWaitMs };
    readonly HashSet<string> _pendingFaces = new();   // 150ms를 기다리는 면
    string _fitFace = "";
    readonly DeckSettings _deck;
    readonly Button _star;   // 고른 것(원본 또는 프리셋)을 덱에 보이기(명세 16 §3.2a)

    SpacePreset? _current;   // 고른 공간 프리셋. null이면 원본
    bool _filling;           // 칸을 채우는 동안 바뀜 이벤트로 보내거나 고치지 않는다
    bool _noSend;            // 연결이 끊겨 닫는 중
    bool _pendingPose;
    bool _poseEnabled;       // 마지막 답에 space_pose가 있는지
    bool _fitting;           // 맞춤 답을 기다리는 중: 배경 칸과 프리셋 목록을 잠근다(§5.3g)
    bool _dirty;             // 저장하지 않은 프리셋 값이 있다
    bool _rangeChanged;
    int _unanswered;         // 보냈지만 config.get 답이 아직 안 온 config.set 수(§5.3g)

    static CommitBox Box(decimal min, decimal max, decimal step, int decimals) =>
        new() { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = decimals == 0 ? 60 : 70 };

    /// <param name="spaceId">설정할 지금 공간 id</param>
    /// <param name="faceIds">그 공간의 수정할 수 있는 면 id(spaces.get의 faces). 면이 없는 공간이면 빈 목록</param>
    /// <param name="config">창을 열 때의 config.get 답</param>
    /// <param name="poseRange">위치 슬라이더 범위. 창에서 고치면 이 객체를 바로 바꾼다</param>
    /// <param name="images">배경 그림 목록. 아직 못 받았으면 null</param>
    /// <param name="kinds">소품 종류 목록. 아직 못 받았으면 null</param>
    /// <param name="send">config.set으로 보낼 JSON 객체를 받는 쪽</param>
    /// <param name="apply">프리셋을 골랐을 때(공간 프리셋 id, ""은 원본). 공간·면·위치를 함께 보내는 일은 받는 쪽이 한다(§5.4a)</param>
    /// <param name="requestImages">그림 목록 ⟳</param>
    /// <param name="requestObjects">소품 종류 목록 ⟳(소품 절의 ⟳는 그림 목록도 함께 요청한다)</param>
    /// <param name="deck">원본의 즐겨찾기를 담은 설정 객체</param>
    /// <param name="favoriteChanged">☆로 즐겨찾기를 바꾼 뒤(저장은 받는 쪽이 한다)</param>
    public SpaceSettingsForm(string spaceId, IReadOnlyList<string> faceIds, VishamosConfig config, PoseRangeSettings poseRange, SpacePresetBook book,
        IReadOnlyList<string>? images, IReadOnlyList<VishamosObjectKind>? kinds, Action<string> send, Action<string> apply, Action requestImages, Action requestObjects,
        DeckSettings deck, Action favoriteChanged)
    {
        _deck = deck;
        _star = FavoriteButton.Create(false, () =>
        {
            var on = _current == null ? DeckSettings.Toggle(_deck.SpaceOrigins, spaceId) : _current.Favorite = !_current.Favorite;
            favoriteChanged();
            return on;
        });
        _spaceId = spaceId;
        _faceIds = faceIds;
        _config = config;
        _poseRange = poseRange;
        _book = book;
        _images = images ?? [];
        _send = send;
        _apply = apply;
        _requestImages = requestImages;
        _requestObjects = requestObjects;
        _kinds = kinds;
        _poseEnabled = config.SpacePose != null;
        _current = book.Current(spaceId);

        Text = $"공간 설정 — {spaceId}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(9);

        // 배경: 면 목록 | 고른 면의 칸
        foreach (var id in faceIds) _faceList.Items.Add(FaceNames.GetValueOrDefault(id, id));
        _faceList.Height = Math.Max(100, faceIds.Count * _faceList.ItemHeight + 6);
        var imageRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        imageRow.Controls.Add(new Label { Text = "그림", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        imageRow.Controls.Add(_image);
        imageRow.Controls.Add(_imageRefresh);
        imageRow.Controls.Add(_fit);
        new ToolTip().SetToolTip(_imageRefresh, "그림 목록 새로 고침");
        var faceFields = NewTable(5);
        var fr = book.FaceRange;
        AddRanged(faceFields, "x", _fXs, _fX, fr.X, -FaceRangeSettings.PosLimit, FaceRangeSettings.PosLimit, FaceRangeSettings.PosGap, OnFaceChanged);
        AddRanged(faceFields, "y", _fYs, _fY, fr.Y, -FaceRangeSettings.PosLimit, FaceRangeSettings.PosLimit, FaceRangeSettings.PosGap, OnFaceChanged);
        AddRanged(faceFields, "z", _fZs, _fZ, fr.Z, -FaceRangeSettings.PosLimit, FaceRangeSettings.PosLimit, FaceRangeSettings.PosGap, OnFaceChanged);
        AddRanged(faceFields, "크기", _fSizeS, _fSize, fr.Size, FaceRangeSettings.SizeMin, FaceRangeSettings.SizeMax, FaceRangeSettings.SizeGap, OnFaceChanged);
        var repeatRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        repeatRow.Controls.Add(new Label { Text = "반복 가로", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        repeatRow.Controls.Add(_repX);
        repeatRow.Controls.Add(new Label { Text = "세로", AutoSize = true, Margin = new Padding(9, 7, 3, 3) });
        repeatRow.Controls.Add(_repY);
        _repX.ValueChanged += (_, _) => { if (!_filling) OnFaceChanged(); };
        _repY.ValueChanged += (_, _) => { if (!_filling) OnFaceChanged(); };
        var faceRight = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(9, 0, 0, 0) };
        faceRight.Controls.Add(imageRow);
        faceRight.Controls.Add(faceFields);
        faceRight.Controls.Add(repeatRow);
        var bgTable = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(6) };
        bgTable.Controls.Add(_faceList);
        bgTable.Controls.Add(faceRight);
        bgTable.Dock = DockStyle.Fill;   // (0,0)에 두면 제목과 위·왼쪽 테두리를 덮는다(§4.6b)
        _bg.Controls.Add(bgTable);
        _bg.Visible = faceIds.Count > 0;   // 면이 없는 공간(§5.0a)
        _needImage.AddRange([_fit, _fX, _fXs, _fY, _fYs, _fZ, _fZs, _fSize, _fSizeS, _repX, _repY]);

        // 캐릭터 위치
        var poseFields = NewTable(5);
        AddRanged(poseFields, "x", _pXs, _pX, _poseRange.X, -AxisRange.Limit, AxisRange.Limit, AxisRange.MinGap, OnPoseChanged);
        AddRanged(poseFields, "y", _pYs, _pY, _poseRange.Y, -AxisRange.Limit, AxisRange.Limit, AxisRange.MinGap, OnPoseChanged);
        AddRanged(poseFields, "z", _pZs, _pZ, _poseRange.Z, -AxisRange.Limit, AxisRange.Limit, AxisRange.MinGap, OnPoseChanged);
        _pYawS.SetLimits(_pYaw.Minimum, _pYaw.Maximum);
        _pYawS.Width = 200;
        poseFields.Controls.Add(new Label { Text = "yaw", AutoSize = true, Anchor = AnchorStyles.Left });
        poseFields.Controls.Add(new Label { Text = "-180", AutoSize = true, Anchor = AnchorStyles.None });
        poseFields.Controls.Add(_pYawS);
        poseFields.Controls.Add(new Label { Text = "180", AutoSize = true, Anchor = AnchorStyles.None });
        _pYaw.Anchor = AnchorStyles.Left;
        poseFields.Controls.Add(_pYaw);
        Bind(_pYawS, _pYaw, OnPoseChanged);
        poseFields.Padding = new Padding(6);
        poseFields.Dock = DockStyle.Fill;
        _poseGroup.Controls.Add(poseFields);

        BuildObjectGroup();

        var nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        nameRow.Controls.Add(_star);
        nameRow.Controls.Add(new Label { Text = "이름", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        nameRow.Controls.Add(_name);
        nameRow.Controls.Add(_delete);
        // 탭 둘(§4.6): "공간"(배경, 캐릭터 위치)과 "소품". 열 때마다 첫 탭(공간)이 선택된다(§4.6a)
        var spaceContent = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0) };
        spaceContent.Controls.Add(_bg);
        spaceContent.Controls.Add(_poseGroup);
        var tabs = new TabControl { Margin = new Padding(0) };
        var spacePage = new TabPage("공간") { AutoScroll = true, Padding = new Padding(3) };
        var objPage = new TabPage("소품") { AutoScroll = true, Padding = new Padding(3) };
        spacePage.Controls.Add(spaceContent);
        objPage.Controls.Add(_objGroup);
        tabs.TabPages.Add(spacePage);
        tabs.TabPages.Add(objPage);
        // 탭 안이 화면보다 길어지면 탭 안에서 세로로 스크롤한다(§4.6)
        var sp = spaceContent.GetPreferredSize(Size.Empty);
        var op = _objGroup.GetPreferredSize(Size.Empty);
        var maxHeight = (Screen.PrimaryScreen?.WorkingArea.Height ?? 900) - 160 - nameRow.GetPreferredSize(Size.Empty).Height;
        var contentH = Math.Max(sp.Height, op.Height);
        var scrolls = contentH + 40 > maxHeight;
        tabs.Size = new Size(Math.Max(sp.Width, op.Width) + (scrolls ? SystemInformation.VerticalScrollBarWidth : 0) + 16, Math.Min(contentH + 40, maxHeight));
        var right = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(9, 0, 0, 0) };
        right.Controls.Add(nameRow);
        right.Controls.Add(tabs);

        var left = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        left.Controls.Add(new Label { Text = "프리셋", AutoSize = true });
        left.Controls.Add(_list);

        var close = new Button { Text = "닫기", AutoSize = true, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right };
        CancelButton = close;   // Esc도 닫기
        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill };
        root.Controls.Add(left, 0, 0);
        root.Controls.Add(right, 1, 0);
        root.Controls.Add(close, 1, 1);
        Controls.Add(root);
        ActiveControl = _list;   // 열자마자 휠을 굴려 값이 바뀌지 않게

        // 이벤트
        Bind(_fXs, _fX, OnFaceChanged);
        Bind(_fYs, _fY, OnFaceChanged);
        Bind(_fZs, _fZ, OnFaceChanged);
        Bind(_fSizeS, _fSize, OnFaceChanged);
        _list.SelectedIndexChanged += (_, _) => OnListSelected();
        _faceList.SelectedIndexChanged += (_, _) =>
        {
            if (_filling) return;
            Flush();   // 다른 면을 고르기 전에 기다리던 값을 보낸다(§5.3b)
            _filling = true;
            try { LoadFace(); }
            finally { _filling = false; }
            UpdateEnabled();
        };
        _faceList.ItemCheck += (_, e) =>
        {
            if (_filling || _current == null) return;
            var id = _faceIds[e.Index];
            FaceEdit(id).On = e.NewValue == CheckState.Checked;
            _pendingFaces.Add(id);
            MarkDirty();
            Flush();   // 체크박스는 바로 보낸다(§5.3b)
        };
        _image.SelectedIndexChanged += (_, _) =>
        {
            if (_filling || _current == null || FaceId is not { } id) return;
            FaceEdit(id).Image = _image.SelectedIndex <= 0 ? null : (string)_image.SelectedItem!;
            _pendingFaces.Add(id);
            MarkDirty();
            Flush();   // 그림은 바로 보낸다(§5.3b)
            UpdateEnabled();
        };
        _imageRefresh.Click += (_, _) => _requestImages();
        _oRefresh.Click += (_, _) =>
        {
            _requestImages();
            _requestObjects();
        };
        _objAdd.Click += (_, _) => AddObject();
        _objDelete.Click += (_, _) => DeleteObject();
        _objList.SelectedIndexChanged += (_, _) =>
        {
            if (_filling) return;
            Flush();   // 다른 소품을 고르기 전에 기다리던 값을 보낸다(§5.3b와 같음)
            _filling = true;
            try { LoadObject(); }
            finally { _filling = false; }
            UpdateObjEnabled();
        };
        _objList.ItemCheck += (_, e) =>
        {
            if (_filling || _current == null || e.Index >= _current.Objects.Count) return;
            var o = _current.Objects[e.Index];
            o.On = e.NewValue == CheckState.Checked;
            QueueObj(o.Uid, "on");
            MarkDirty();
            Flush();   // 체크박스는 바로 보낸다(§4.4)
        };
        _oImage.SelectedIndexChanged += (_, _) =>
        {
            if (_filling || CurObj is not { } o) return;
            o.Image = _oImage.SelectedIndex <= 0 ? null : (string)_oImage.SelectedItem!;
            QueueObj(o.Uid, "image");
            MarkDirty();
            Flush();   // 그림은 바로 보낸다(§4.4)
        };
        _kind.SelectedIndexChanged += (_, _) => UpdateObjEnabled();
        _fit.Click += (_, _) => Fit();
        _delete.Click += (_, _) => DeleteCurrent();
        _name.Leave += (_, _) => CommitName();
        _name.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            CommitName();
        };
        _sendTimer.Tick += (_, _) => Flush();
        _saveTimer.Tick += (_, _) => SaveNow();
        _fitTimer.Tick += (_, _) => EndFit();
        // 닫기·Esc·X 모두 여기를 지난다: 입력 중인 값을 확정하고 기다리는 값을 바로 보낸다(§5.3b)
        FormClosing += (_, _) =>
        {
            foreach (var box in _rangeBoxes) box.Commit();
            CommitName();
            if (!_noSend)
            {
                foreach (var box in new[] { _fX, _fY, _fZ, _fSize, _repX, _repY, _pX, _pY, _pZ, _pYaw, _oX, _oY, _oZ, _oSize, _oRx, _oRy, _oRz }) box.Commit();
                Flush();
            }
            _sendTimer.Stop();
            _saveTimer.Stop();
            _fitTimer.Stop();
        };
        FormClosed += (_, _) => { if (_dirty || _rangeChanged) _book.Save(); };   // 저장 실패 창이 보내기를 막지 않게 닫은 뒤에(§5.6)
        Disposed += (_, _) =>
        {
            _sendTimer.Dispose();
            _saveTimer.Dispose();
            _fitTimer.Dispose();
        };

        _filling = true;
        try
        {
            FillImages(null);
            FillKinds();
            if (_faceList.Items.Count > 0) _faceList.SelectedIndex = 0;
        }
        finally { _filling = false; }
        RebuildList();
        LoadCurrent();
    }

    // ── 화면 만들기 ─────────────────────────────────────────

    static TableLayoutPanel NewTable(int columns) =>
        new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = columns, Margin = new Padding(0) };

    /// <summary>슬라이더를 끌면 칸을 바꾸고(Scroll은 사용자가 움직일 때만 온다), 칸이 바뀌면 슬라이더를 맞추고 보낸다</summary>
    void Bind(PoseSlider slider, CommitBox box, Action changed)
    {
        slider.Width = 200;
        slider.Scroll += (_, _) => box.Value = slider.Position;
        box.ValueChanged += (_, _) =>
        {
            SpacePoseForm.ShowOnSlider(slider, box);
            if (!_filling) changed();
        };
    }

    /// <summary>한 줄: 이름 | 최소 | 슬라이더 | 최대 | 값. 최소·최대 칸은 슬라이더 범위만 바꾼다(§5.2g)</summary>
    void AddRanged(TableLayoutPanel panel, string label, PoseSlider slider, CommitBox box, AxisRange range, decimal limitMin, decimal limitMax, decimal gap, Action changed) =>
        AddRanged(panel, label, slider, box, range.Min, range.Max, limitMin, limitMax, gap, (min, max) => { range.Min = min; range.Max = max; }, changed);

    void AddRanged(TableLayoutPanel panel, string label, PoseSlider slider, CommitBox box, FaceAxisRange range, decimal limitMin, decimal limitMax, decimal gap, Action changed) =>
        AddRanged(panel, label, slider, box, range.Min, range.Max, limitMin, limitMax, gap, (min, max) => { range.Min = min; range.Max = max; }, changed);

    void AddRanged(TableLayoutPanel panel, string label, PoseSlider slider, CommitBox box, decimal min, decimal max, decimal limitMin, decimal limitMax, decimal gap,
        Action<decimal, decimal> store, Action changed)
    {
        var minBox = RangeBox(min, limitMin, limitMax, gap);
        var maxBox = RangeBox(max, limitMin, limitMax, gap);
        void Apply()
        {
            // 최소가 최대를 넘지 못하게 서로의 한계를 맞춘다
            minBox.Maximum = maxBox.Value - gap;
            maxBox.Minimum = minBox.Value + gap;
            slider.SetLimits(minBox.Value, maxBox.Value);
            SpacePoseForm.ShowOnSlider(slider, box);
        }
        Apply();
        void OnChanged(object? sender, EventArgs e)
        {
            Apply();
            store(minBox.Value, maxBox.Value);
            _rangeChanged = true;
        }
        minBox.ValueChanged += OnChanged;
        maxBox.ValueChanged += OnChanged;
        _rangeBoxes.Add(minBox);
        _rangeBoxes.Add(maxBox);
        Bind(slider, box, changed);
        box.Anchor = AnchorStyles.Left;
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        panel.Controls.Add(minBox);
        panel.Controls.Add(slider);
        panel.Controls.Add(maxBox);
        panel.Controls.Add(box);
    }

    static CommitBox RangeBox(decimal value, decimal min, decimal max, decimal gap) =>
        new() { Minimum = min, Maximum = max, Increment = gap, DecimalPlaces = 1, Value = value, Width = 60, Anchor = AnchorStyles.Left };

    // ── 값 읽고 쓰기 ────────────────────────────────────────

    string? FaceId => _faceList.SelectedIndex >= 0 && _faceList.SelectedIndex < _faceIds.Count ? _faceIds[_faceList.SelectedIndex] : null;

    /// <summary>화면에 보일 면 값: 고른 프리셋의 값, 원본이면 마지막 답의 값</summary>
    SpaceFace FaceView(string id) => _current?.Faces.GetValueOrDefault(id) ?? _config.SpaceFaces?.GetValueOrDefault(id) ?? new SpaceFace();

    /// <summary>고친 프리셋의 면 값(없으면 기본값으로 만든다)</summary>
    SpaceFace FaceEdit(string id)
    {
        if (!_current!.Faces.TryGetValue(id, out var face)) _current.Faces[id] = face = new SpaceFace();
        return face;
    }

    /// <summary>화면에 보일 위치: 고른 프리셋의 위치, 원본이면 기록한 원본 위치(없으면 마지막 답의 위치)</summary>
    SpacePoseSetting PoseView() =>
        _current?.Pose ?? _book.OriginPose(_spaceId) ?? (_config.SpacePose is { } p ? SpacePoseSetting.From(p) : new SpacePoseSetting());

    SpacePoseSetting PoseFromBoxes() => new() { X = (double)_pX.Value, Y = (double)_pY.Value, Z = (double)_pZ.Value, Yaw = (double)_pYaw.Value };

    static decimal Fit(double v, CommitBox box) => Math.Clamp((decimal)v, box.Minimum, box.Maximum);

    void SetPoseBoxes(SpacePoseSetting pose)
    {
        _pX.Value = Fit(pose.X, _pX);
        _pY.Value = Fit(pose.Y, _pY);
        _pZ.Value = Fit(pose.Z, _pZ);
        // 180과 −180은 같은 방향이다. 그대로 넣으면 180까지 끈 슬라이더가 반대쪽 끝으로 튄다
        var yaw = (decimal)pose.Yaw;
        if ((yaw - _pYaw.Value) % 360m != 0) _pYaw.Value = yaw;
    }

    /// <summary>고른 것(원본 또는 공간 프리셋)의 값으로 모든 칸을 채운다. 보내지 않는다</summary>
    void LoadCurrent()
    {
        _filling = true;
        try
        {
            _name.Text = _current?.Name ?? "원본";
            _star.Text = FavoriteButton.Glyph(_current?.Favorite ?? _deck.SpaceOrigins.Contains(_spaceId));
            SetPoseBoxes(PoseView());
            for (var i = 0; i < _faceIds.Count; i++) _faceList.SetItemChecked(i, FaceView(_faceIds[i]).On);
            LoadFace();
        }
        finally { _filling = false; }
        RebuildObjects(0);
        UpdateEnabled();
    }

    /// <summary>고른 면의 칸을 채운다(_filling 안에서 부른다)</summary>
    void LoadFace()
    {
        if (FaceId is not { } id) return;
        var face = FaceView(id);
        FillImages(face.Image);
        _fX.Value = Fit(face.X, _fX);
        _fY.Value = Fit(face.Y, _fY);
        _fZ.Value = Fit(face.Z, _fZ);
        _fSize.Value = Fit(face.Size, _fSize);
        _repX.Value = Math.Clamp(face.RepeatX, (int)_repX.Minimum, (int)_repX.Maximum);
        _repY.Value = Math.Clamp(face.RepeatY, (int)_repY.Minimum, (int)_repY.Maximum);
    }

    /// <summary>그림 콤보를 채운다. 저장된 그림이 목록에 없어도 그 이름을 보인다(§5.3f). _filling 안에서 부른다</summary>
    void FillImages(string? selected)
    {
        _image.Items.Clear();
        _image.Items.Add(OriginalFace);
        foreach (var name in _images) _image.Items.Add(name);
        if (selected != null && !_image.Items.Contains(selected)) _image.Items.Add(selected);
        _image.SelectedIndex = selected == null ? 0 : _image.Items.IndexOf(selected);
    }

    /// <summary>소품 그림 콤보를 채운다(FillImages와 같은 방식). _filling 안에서 부른다</summary>
    void FillObjImages(string? selected)
    {
        _oImage.Items.Clear();
        _oImage.Items.Add(NoObjectImage);
        foreach (var name in _images) _oImage.Items.Add(name);
        if (selected != null && !_oImage.Items.Contains(selected)) _oImage.Items.Add(selected);
        _oImage.SelectedIndex = selected == null ? 0 : _oImage.Items.IndexOf(selected);
    }

    void UpdateEnabled()
    {
        var original = _current == null;
        _list.Enabled = !_fitting;
        _name.Enabled = _delete.Enabled = !original && !_fitting;
        _bg.Enabled = !original && !_fitting;
        var hasImage = !original && FaceId is { } id && FaceView(id).Image != null;
        foreach (var c in _needImage) c.Enabled = hasImage;
        _poseGroup.Enabled = _poseEnabled;
    }

    // ── 목록 ────────────────────────────────────────────────

    /// <summary>"+ 추가"를 쓸 수 있는지: 면이 있는 공간을 원본에서 만들려면 마지막 답에 space_faces가 있어야 한다(§5.3c)</summary>
    bool CanAdd => _current != null || _faceIds.Count == 0 || _config.SpaceFaces != null;

    /// <summary>프리셋 목록을 다시 채우고 고른 것을 고른다. 고르기 이벤트는 일으키지 않는다</summary>
    void RebuildList()
    {
        var wasFilling = _filling;
        _filling = true;
        try
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Items.Add(new PresetItem(null, false, "원본"));
            foreach (var p in _book.PresetsOf(_spaceId)) _list.Items.Add(new PresetItem(p, false, p.Name));
            _list.Items.Add(new PresetItem(null, true, CanAdd ? "+ 추가" : "+ 추가 (값을 받지 못함)"));
            _list.SelectedIndex = _current == null ? 0 : _list.Items.Cast<PresetItem>().ToList().FindIndex(i => i.Preset == _current);
            _list.EndUpdate();
        }
        finally { _filling = wasFilling; }
    }

    void OnListSelected()
    {
        if (_filling || _list.SelectedItem is not PresetItem item) return;
        if (item.IsAdd)
        {
            AddPreset();
            return;
        }
        if (item.Preset == _current) return;
        Flush();
        CommitName();
        _current = item.Preset;
        Apply();   // 고르면 바로 적용한다(§5.3a)
        LoadCurrent();
    }

    /// <summary>고른 것을 Vishamos에 적용한다: 공간·면·위치를 함께 보낸다(§5.4a, 받는 쪽이 만든다)</summary>
    void Apply()
    {
        if (_noSend) return;
        _unanswered++;
        _apply(_current?.Id ?? "");
    }

    /// <summary>지금 고른 것을 복사해 "프리셋 N"을 만들고 바로 쓴다(§5.3c). 원본에서 만들면 위치를 원본 위치로 처음 기록한다(§5.1d)</summary>
    void AddPreset()
    {
        Flush();
        CommitName();
        Dictionary<string, SpaceFace> faces;
        SpacePoseSetting pose;
        List<SpaceObject>? objects = null;   // 원본에서 만들면 소품 없음(§4.11)
        var nextObject = 1;
        if (_current != null)
        {
            faces = _current.Faces.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
            pose = _current.Pose.Clone();
            objects = _current.Objects.Select(o => o.Clone()).ToList();
            nextObject = _current.NextObjectNumber;
        }
        else if (CanAdd)
        {
            var known = _config.SpaceFaces;   // 면이 없는 공간이면 면 값은 비워 둔다(§5.0a)
            faces = _faceIds.ToDictionary(id => id, id => (known?.GetValueOrDefault(id) ?? new SpaceFace()).Clone());
            pose = _config.SpacePose is { } p ? SpacePoseSetting.From(p) : new SpacePoseSetting();
            if (_book.OriginPose(_spaceId) == null) _book.SetOriginPose(_spaceId, pose.Clone());
        }
        else
        {
            RebuildList();   // 고를 수 없으면 있던 줄로 되돌린다
            return;
        }
        _current = _book.Add(_spaceId, faces, pose, objects, nextObject);
        RebuildList();
        Apply();
        LoadCurrent();
    }

    void DeleteCurrent()
    {
        if (_current == null) return;
        if (MessageBox.Show(this, $"{_current.Name}을(를) 지울까요? 원본으로 바뀝니다", "공간 설정", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Flush();
        var id = _current.Id;
        _current = null;
        _book.Delete(id);
        RebuildList();
        Apply();   // 원본을 적용한다
        LoadCurrent();
    }

    /// <summary>이름을 저장한다(칸을 떠날 때·Enter·닫을 때). 비우면 이전 이름으로 되돌린다(§5.3d)</summary>
    void CommitName()
    {
        if (_current == null || _fitting) return;
        var text = _name.Text.Trim();
        if (text == "")
        {
            _name.Text = _current.Name;
            return;
        }
        if (text == _current.Name) return;
        _current.Name = text;
        RebuildList();
        _book.Save();
        _book.RaiseChanged();
    }

    // ── 바꾸고 보내기 ───────────────────────────────────────

    /// <summary>고른 면의 칸이 바뀌었다: 프리셋에 쓰고 150ms 뒤에(계속 바뀌면 150ms마다) 보낸다(§5.3b)</summary>
    void OnFaceChanged()
    {
        if (_current == null || FaceId is not { } id) return;
        var face = FaceEdit(id);
        face.X = (double)_fX.Value;
        face.Y = (double)_fY.Value;
        face.Z = (double)_fZ.Value;
        face.Size = (double)_fSize.Value;
        face.RepeatX = (int)_repX.Value;
        face.RepeatY = (int)_repY.Value;
        _pendingFaces.Add(id);
        _sendTimer.Start();   // 이미 돌고 있으면 그대로 둬, 끄는 중에도 150ms마다 보낸다
        MarkDirty();
    }

    /// <summary>위치 칸이 바뀌었다: 프리셋(원본이면 원본 위치)에 쓰고 150ms 뒤에 보낸다(§5.3b, §5.1d)</summary>
    void OnPoseChanged()
    {
        var pose = PoseFromBoxes();
        if (_current != null) _current.Pose = pose;
        else _book.SetOriginPose(_spaceId, pose);
        _pendingPose = true;
        _sendTimer.Start();
        MarkDirty();
    }

    void MarkDirty()
    {
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();   // 마지막 변경 1초 뒤에 저장한다(§5.6)
    }

    void SaveNow()
    {
        _saveTimer.Stop();
        if (!_dirty) return;
        _dirty = false;
        _book.Save();
    }

    /// <summary>기다리던 값을 바로 보낸다: 바뀐 면은 한 config.set의 space_faces로, 위치는 space_pose로(§5.3b)</summary>
    void Flush()
    {
        _sendTimer.Stop();
        if (_noSend)
        {
            _pendingFaces.Clear();
            _pendingPose = false;
            _pendingObjs.Clear();
            return;
        }
        if (_pendingFaces.Count > 0)
        {
            var faces = new JsonObject();
            foreach (var id in _pendingFaces)
                if (_current?.Faces.TryGetValue(id, out var face) == true) faces[id] = face.ToJson();
            _pendingFaces.Clear();
            if (faces.Count > 0) Send(new JsonObject { ["space_faces"] = faces });
        }
        if (_pendingPose)
        {
            _pendingPose = false;
            if (_poseEnabled) Send(new JsonObject { ["space_pose"] = PoseFromBoxes().ToJson() });
        }
        if (_pendingObjs.Count > 0)
        {
            // 값 하나 바꾸기: 바뀐 소품의 바뀐 값만 space_objects로 보낸다(§4.12)
            var objects = new JsonObject();
            foreach (var (uid, keys) in _pendingObjs)
            {
                if (_current?.Objects.FirstOrDefault(o => o.Uid == uid) is not { } o) continue;
                var values = new JsonObject();
                foreach (var key in keys) values[key] = o.ValueOf(key);
                objects[uid] = values;
            }
            _pendingObjs.Clear();
            if (objects.Count > 0) Send(new JsonObject { ["space_objects"] = objects });
        }
    }

    void Send(JsonObject data)
    {
        _unanswered++;
        _send(data.ToJsonString());
    }

    // ── 맞춤 ────────────────────────────────────────────────

    /// <summary>기다리던 값을 먼저 보낸 뒤 space_face_fit을 보내고, 답을 기다리는 동안 배경 칸과 프리셋 목록을 잠근다(§5.3g)</summary>
    void Fit()
    {
        if (_current == null || _fitting || FaceId is not { } id) return;
        Flush();
        _fitting = true;
        _fitFace = id;
        Send(new JsonObject { ["space_face_fit"] = id });
        _fitTimer.Start();
        UpdateEnabled();
    }

    void EndFit()
    {
        _fitTimer.Stop();
        if (!_fitting) return;
        _fitting = false;
        UpdateEnabled();
    }

    // ── 소품 ────────────────────────────────────────────────

    SpaceObject? CurObj => _current != null && _objList.SelectedIndex >= 0 && _objList.SelectedIndex < _current.Objects.Count ? _current.Objects[_objList.SelectedIndex] : null;

    /// <summary>배치 목록의 이름: "&lt;종류 id&gt; &lt;번호&gt;". 번호는 같은 종류 안의 순서(§4.7)</summary>
    string ObjName(int index)
    {
        var objects = _current!.Objects;
        return $"{objects[index].Preset} {objects.Take(index + 1).Count(o => o.Preset == objects[index].Preset)}";
    }

    void BuildObjectGroup()
    {
        var left = NewTable(1);
        left.Controls.Add(_objList);
        left.Controls.Add(_kind);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        buttons.Controls.Add(_objAdd);
        buttons.Controls.Add(_objDelete);
        left.Controls.Add(buttons);

        var imageRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        imageRow.Controls.Add(new Label { Text = "그림", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        imageRow.Controls.Add(_oImage);
        imageRow.Controls.Add(_oRefresh);
        new ToolTip().SetToolTip(_oRefresh, "그림·소품 종류 목록 새로 고침");
        var fields = NewTable(5);
        var range = _book.ObjectRange;
        AddRanged(fields, "x", _oXs, _oX, range.X, -ObjectRangeSettings.PosLimit, ObjectRangeSettings.PosLimit, ObjectRangeSettings.PosGap, OnObjChanged);
        AddRanged(fields, "y", _oYs, _oY, range.Y, -ObjectRangeSettings.PosLimit, ObjectRangeSettings.PosLimit, ObjectRangeSettings.PosGap, OnObjChanged);
        AddRanged(fields, "z", _oZs, _oZ, range.Z, -ObjectRangeSettings.PosLimit, ObjectRangeSettings.PosLimit, ObjectRangeSettings.PosGap, OnObjChanged);
        AddFixed(fields, "rx", _oRxs, _oRx);
        AddFixed(fields, "ry", _oRys, _oRy);
        AddFixed(fields, "rz", _oRzs, _oRz);
        AddRanged(fields, "크기", _oSizeS, _oSize, range.Size, ObjectRangeSettings.SizeMin, ObjectRangeSettings.SizeMax, ObjectRangeSettings.SizeGap, OnObjChanged);
        _objFields.AddRange([_oXs, _oX, _oYs, _oY, _oZs, _oZ, _oRxs, _oRx, _oRys, _oRy, _oRzs, _oRz, _oSizeS, _oSize]);

        var right = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(9, 0, 0, 0) };
        right.Controls.Add(imageRow);
        right.Controls.Add(fields);
        var table = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(6) };
        table.Controls.Add(left);
        table.Controls.Add(right);
        table.Dock = DockStyle.Fill;
        _objGroup.Controls.Add(table);
        _objGroup.Text = $"소품 0 / {SpaceObject.MaxCount}";
    }

    /// <summary>범위가 고정인 한 줄(회전 −180∼180): 이름 | −180 | 슬라이더 | 180 | 값</summary>
    void AddFixed(TableLayoutPanel panel, string label, PoseSlider slider, CommitBox box)
    {
        slider.SetLimits(box.Minimum, box.Maximum);
        Bind(slider, box, OnObjChanged);
        box.Anchor = AnchorStyles.Left;
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        panel.Controls.Add(new Label { Text = "-180", AutoSize = true, Anchor = AnchorStyles.None });
        panel.Controls.Add(slider);
        panel.Controls.Add(new Label { Text = "180", AutoSize = true, Anchor = AnchorStyles.None });
        panel.Controls.Add(box);
    }

    /// <summary>소품 종류 콤보를 채운다. 이미 고른 종류가 목록에 있으면 유지한다</summary>
    void FillKinds()
    {
        var was = _filling;
        _filling = true;
        try
        {
            var keep = _kind.SelectedItem as string;
            _kind.Items.Clear();
            foreach (var k in _kinds ?? []) _kind.Items.Add(k.Id);
            _kind.SelectedIndex = _kind.Items.Count == 0 ? -1 : Math.Max(0, _kind.Items.IndexOf(keep ?? ""));
        }
        finally { _filling = was; }
    }

    /// <summary>배치 목록을 다시 채우고 select번째(범위 안으로)를 고른다. 보내지 않는다</summary>
    void RebuildObjects(int select)
    {
        var was = _filling;
        _filling = true;
        try
        {
            _objList.BeginUpdate();
            _objList.Items.Clear();
            var count = _current?.Objects.Count ?? 0;
            for (var i = 0; i < count; i++) _objList.Items.Add(ObjName(i), _current!.Objects[i].On);
            if (count > 0) _objList.SelectedIndex = Math.Clamp(select, 0, count - 1);
            _objList.EndUpdate();
            _objGroup.Text = $"소품 {count} / {SpaceObject.MaxCount}";
            LoadObject();
        }
        finally { _filling = was; }
        UpdateObjEnabled();
    }

    /// <summary>고른 소품의 값으로 칸을 채운다(_filling 안에서 부른다)</summary>
    void LoadObject()
    {
        if (CurObj is not { } o) return;
        FillObjImages(o.Image);
        _oX.Value = Fit(o.X, _oX);
        _oY.Value = Fit(o.Y, _oY);
        _oZ.Value = Fit(o.Z, _oZ);
        _oRx.Value = Fit(o.Rx, _oRx);
        _oRy.Value = Fit(o.Ry, _oRy);
        _oRz.Value = Fit(o.Rz, _oRz);
        _oSize.Value = Fit(o.Size, _oSize);
    }

    void UpdateObjEnabled()
    {
        var has = _current != null;   // 원본이면 소품 절 전체가 비활성(§4.3)
        _objGroup.Enabled = has;
        var cur = CurObj;
        foreach (var c in _objFields) c.Enabled = cur != null;
        var allowImage = cur != null && _kinds?.FirstOrDefault(k => k.Id == cur.Preset)?.Image != false;   // 종류를 모를 때는 막지 않는다
        _oImage.Enabled = allowImage;
        _kind.Enabled = has && _kinds != null;
        _objAdd.Enabled = has && _kind.SelectedIndex >= 0 && _current!.Objects.Count < SpaceObject.MaxCount;
        _objDelete.Enabled = cur != null;
    }

    void QueueObj(string uid, string key)
    {
        if (!_pendingObjs.TryGetValue(uid, out var keys)) _pendingObjs[uid] = keys = new HashSet<string>();
        keys.Add(key);
    }

    /// <summary>고른 소품의 칸이 바뀌었다: 바뀐 값만 소품에 쓰고 150ms 뒤에(계속 바뀌면 150ms마다) 보낸다(§4.4)</summary>
    void OnObjChanged()
    {
        if (CurObj is not { } o) return;
        var changes = new (string Key, double Old, decimal Now, Action<double> Set)[]
        {
            ("x", o.X, _oX.Value, v => o.X = v), ("y", o.Y, _oY.Value, v => o.Y = v), ("z", o.Z, _oZ.Value, v => o.Z = v),
            ("rx", o.Rx, _oRx.Value, v => o.Rx = v), ("ry", o.Ry, _oRy.Value, v => o.Ry = v), ("rz", o.Rz, _oRz.Value, v => o.Rz = v),
            ("size", o.Size, _oSize.Value, v => o.Size = v),
        };
        foreach (var (key, old, now, set) in changes)
        {
            if (Math.Abs(old - (double)now) < 1e-9) continue;
            set((double)now);
            QueueObj(o.Uid, key);
        }
        _sendTimer.Start();
        MarkDirty();
    }

    /// <summary>고른 종류로 새 소품을 만들고 고른다. 소품 전체를 space_objects_set으로 보내고 바로 저장한다(§4.9, §4.12)</summary>
    void AddObject()
    {
        if (_current == null || _kind.SelectedItem is not string kind || _current.Objects.Count >= SpaceObject.MaxCount) return;
        Flush();
        _current.Objects.Add(new SpaceObject { Uid = _current.NewUid(), Preset = kind });
        _book.Save();
        SendObjectsSet();
        RebuildObjects(_current.Objects.Count - 1);
    }

    /// <summary>고른 소품을 지우고 다음(없으면 이전) 소품을 고른다. 확인 창은 없다(§4.7, §4.9)</summary>
    void DeleteObject()
    {
        if (_current == null || _objList.SelectedIndex < 0 || _objList.SelectedIndex >= _current.Objects.Count) return;
        Flush();
        var index = _objList.SelectedIndex;
        _current.Objects.RemoveAt(index);
        _book.Save();
        SendObjectsSet();
        RebuildObjects(index);
    }

    void SendObjectsSet()
    {
        if (_noSend || _current == null) return;
        Send(new JsonObject { ["space_objects_set"] = _book.ObjectsJson(_current) });
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    /// <summary>연결이 끊겨 닫는다. 기다리던 값은 보내지 않고 저장은 한다(§5.3i)</summary>
    public void CloseWithoutSending()
    {
        _noSend = true;
        _sendTimer.Stop();
        Close();
    }

    /// <summary>배경 그림 목록 답(§5.3f). 고른 면의 그림 콤보를 다시 채운다</summary>
    public void SetImages(IReadOnlyList<string> images)
    {
        _images = images;
        _filling = true;
        try
        {
            FillImages(FaceId is { } id ? FaceView(id).Image : null);
            FillObjImages(CurObj?.Image);
        }
        finally { _filling = false; }
    }

    /// <summary>소품 종류 목록 답(§4.10). 종류 콤보를 다시 채우고 [추가]·그림 콤보의 활성을 맞춘다</summary>
    public void SetObjectKinds(IReadOnlyList<VishamosObjectKind>? kinds)
    {
        _kinds = kinds;
        FillKinds();
        UpdateObjEnabled();
    }

    /// <summary>config.get 답(§5.3g·§5.3h). 맞춤을 기다릴 때 말고는 공간 프리셋의 값을 덮지 않는다. 다른 공간의 답은 쓰지 않는다</summary>
    public void ApplyConfig(VishamosConfig config)
    {
        if (config.Space != _spaceId) return;
        _config = config;
        if (_unanswered > 0) _unanswered--;

        if (_fitting)
        {
            // 바뀐 값은 config.get 답으로만 온다: 그 면의 위치·크기를 칸과 프리셋에 옮긴다
            if (_current != null && config.SpaceFaces?.GetValueOrDefault(_fitFace) is { } fitted)
            {
                var face = FaceEdit(_fitFace);
                face.X = fitted.X;
                face.Y = fitted.Y;
                face.Z = fitted.Z;
                face.Size = fitted.Size;
                MarkDirty();
                if (FaceId == _fitFace)
                {
                    _filling = true;
                    try { LoadFace(); }
                    finally { _filling = false; }
                }
            }
            if (_unanswered <= 0) EndFit();
        }
        else if (_current == null && _book.OriginPose(_spaceId) == null && _unanswered == 0 && !_sendTimer.Enabled && config.SpacePose is { } pose)
        {
            // 기록이 없는 원본의 위치는 Vishamos의 값을 그대로 보인다
            _filling = true;
            try { SetPoseBoxes(SpacePoseSetting.From(pose)); }
            finally { _filling = false; }
        }

        _poseEnabled = config.SpacePose != null;
        UpdateEnabled();
        if (_list.Items.Count > 0 && _list.Items[^1] is PresetItem { IsAdd: true } add && add.Text.StartsWith("+ 추가 (") == CanAdd) RebuildList();
    }
}
