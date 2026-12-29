using System.Globalization;

namespace VishasController.UI;

/// <summary>
/// 색 프리셋 편집 창(모달, 명세 13 §2): 이름·눈·색 칸(의상의 색 항목들, 그림자, 림, 외곽선)을 고친다.
/// 확인 버튼 없이 값이 바로 넘어가도록 직접 만든 RGB 슬라이더와 헥사 입력을 쓴다(§2.3).
/// preview가 있으면(지금 쓰는 색 프리셋) 바꾼 값을 그 콜백으로 넘기고, 슬라이더는 100ms에 한 번까지 줄인다(§2.2a).
/// 결과: 저장 = DialogResult.OK(Result), 삭제 = Abort, 취소 = Cancel.
/// </summary>
public sealed class ColorPresetEditForm : Form
{
    const string NoEye = "(원래대로)";
    const int PreviewIntervalMs = 100;
    static readonly Color SelectedBack = Color.FromArgb(214, 232, 255);

    readonly ColorPreset _source;
    readonly Action<ColorPreset>? _preview;
    readonly IReadOnlyList<string> _items;   // 그 의상의 색 항목 이름(받은 순서, §1.2b). 색 칸은 이것들 다음에 그림자·림·외곽선
    readonly string?[] _values;              // 색 칸 값(항목 수 + 3). null = 원래대로
    int BodyCount => _items.Count;
    int ShadeIndex => BodyCount;
    int RimIndex => BodyCount + 1;
    int OutlineIndex => BodyCount + 2;
    string? _eye;
    int _selected;
    bool _updating;   // 코드가 칸을 맞추는 동안 변경 이벤트를 무시한다
    bool _dirty;      // 아직 못 보낸 슬라이더 값이 있다

    readonly HalfWidthTextBox _name = new() { Dock = DockStyle.Fill };
    readonly ComboBox _eyeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ListBox _list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24, IntegralHeight = false };
    readonly Panel _swatch = new() { Size = new Size(140, 56), BorderStyle = BorderStyle.FixedSingle };
    readonly Label _swatchText = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent };
    readonly CheckBox _original = new() { Text = "원래대로", AutoSize = true };
    readonly TrackBar[] _bars = new TrackBar[4];
    readonly Label[] _barLabels = new Label[4];
    readonly Label[] _barValues = new Label[4];
    readonly HalfWidthTextBox _hex = new() { Width = 120, CharacterCasing = CharacterCasing.Upper, MaxLength = 9 };
    readonly Label _hexError = new() { AutoSize = true, ForeColor = Color.Firebrick };
    readonly Button _save = new() { Text = "저장", DialogResult = DialogResult.OK };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = PreviewIntervalMs };

    /// <summary>저장했을 때의 값(편집 중인 값의 복사본)</summary>
    public ColorPreset? Result { get; private set; }

    /// <summary>바로 반영으로 Vishamos에 값을 한 번이라도 보냈는지(취소하면 열 때 값을 다시 보내야 한다)</summary>
    public bool PreviewSent { get; private set; }

    /// <param name="preset">고칠 색 프리셋(복사해서 쓴다. 새로 만들 때는 캐릭터·의상·이름이 채워진 것)</param>
    /// <param name="isNew">새로 만드는 중이면 삭제 버튼을 숨긴다</param>
    /// <param name="eyes">그 캐릭터의 눈 id 목록(§2.5). 못 받았으면 빈 목록</param>
    /// <param name="items">그 의상의 색 항목 이름(§1.2b). 못 받았거나 빈 목록이면 툰 색 3칸만 보인다(§2.4d)</param>
    /// <param name="preview">지금 쓰는 색 프리셋일 때만: 바뀐 값을 Vishamos로 보내는 콜백(§2.2)</param>
    public ColorPresetEditForm(ColorPreset preset, bool isNew, IReadOnlyList<string> eyes, IReadOnlyList<string> items, Action<ColorPreset>? preview)
    {
        _source = preset;
        _preview = preview;
        _items = items;
        _values = new string?[BodyCount + 3];
        for (var i = 0; i < BodyCount; i++) _values[i] = Canonical(preset.Colors.GetValueOrDefault(_items[i]), false);
        _values[ShadeIndex] = Canonical(preset.Shade, false);
        _values[RimIndex] = Canonical(preset.Rim, true);
        _values[OutlineIndex] = Canonical(preset.Outline, false);
        _eye = preset.Eye;

        Text = isNew ? "색 프리셋 추가" : "색 프리셋 편집";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        ShowInTaskbar = false;
        ClientSize = new Size(640, 430);

        // 위: 이름, 캐릭터·의상(글자), 눈
        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(6, 6, 6, 0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.Controls.Add(Caption("이름"), 0, 0);
        top.Controls.Add(_name, 1, 0);
        top.Controls.Add(Caption("캐릭터·의상"), 0, 1);
        top.Controls.Add(new Label { Text = $"{preset.Character} / {preset.Outfit}", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 6, 3, 3) }, 1, 1);
        top.Controls.Add(Caption("눈"), 0, 2);
        top.Controls.Add(_eyeBox, 1, 2);

        // 아래: 삭제·취소·저장
        var delete = new Button { Text = "삭제", DialogResult = DialogResult.Abort, Visible = !isNew };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
        bottom.Controls.AddRange([_save, cancel, delete]);
        CancelButton = cancel;

        // 가운데: 왼쪽 색 칸 목록, 오른쪽 편집
        _list.Width = 250;
        _list.Dock = DockStyle.Left;
        for (var i = 0; i < _values.Length; i++) _list.Items.Add(SlotName(i));
        _list.DrawItem += DrawSlot;
        _list.SelectedIndexChanged += (_, _) => { if (_list.SelectedIndex >= 0) { _selected = _list.SelectedIndex; RefreshEditor(); } };

        _swatch.Controls.Add(_swatchText);
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10, 0, 0, 0) };
        right.Controls.Add(_swatch);
        right.Controls.Add(_original);
        string[] barNames = ["R", "G", "B", "세기"];
        for (var i = 0; i < _bars.Length; i++)
        {
            var bar = _bars[i] = new TrackBar { Minimum = 0, Maximum = 255, TickStyle = TickStyle.None, Width = 240, AutoSize = false, Height = 28 };
            _barLabels[i] = new Label { Text = barNames[i], Width = 34, TextAlign = ContentAlignment.MiddleLeft };
            _barValues[i] = new Label { Width = 36, TextAlign = ContentAlignment.MiddleRight };
            bar.ValueChanged += (_, _) => OnBarChanged();
            var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            line.Controls.AddRange([_barLabels[i], bar, _barValues[i]]);
            right.Controls.Add(line);
        }
        var hexLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        hexLine.Controls.Add(new Label { Text = "헥사", Width = 34, TextAlign = ContentAlignment.MiddleLeft });
        hexLine.Controls.Add(_hex);
        hexLine.Controls.Add(_hexError);
        right.Controls.Add(hexLine);

        var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
        middle.Controls.Add(right);
        middle.Controls.Add(_list);

        Controls.Add(middle);
        Controls.Add(bottom);
        Controls.Add(top);
        AcceptButton = _save;

        // 눈: 목록 + 저장된 값이 목록에 없으면 그것도 보이고 유지한다(§2.5)
        _eyeBox.Items.Add(NoEye);
        foreach (var e in eyes) _eyeBox.Items.Add(e);
        if (_eye != null && !eyes.Contains(_eye)) _eyeBox.Items.Add(_eye);
        _eyeBox.SelectedItem = _eye ?? NoEye;
        _eyeBox.SelectedIndexChanged += (_, _) =>
        {
            if (_updating) return;
            _eye = _eyeBox.SelectedIndex <= 0 ? null : (string)_eyeBox.SelectedItem!;
            Send();
        };

        _name.Text = preset.Name;
        _name.TextChanged += (_, _) => _save.Enabled = _name.Text.Trim() != "";
        _save.Enabled = _name.Text.Trim() != "";

        _original.CheckedChanged += (_, _) => OnOriginalChanged();
        _hex.TextChanged += (_, _) => OnHexChanged();
        _timer.Tick += (_, _) => { if (_dirty) Send(); else _timer.Stop(); };
        _save.Click += (_, _) => { Flush(); Result = Build(); };   // 못 보낸 마지막 슬라이더 값을 먼저 보낸다
        FormClosed += (_, _) => _timer.Dispose();

        _list.SelectedIndex = 0;
    }

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 12, 3) };

    string SlotName(int i) => i < BodyCount ? _items[i] : i == ShadeIndex ? "그림자" : i == RimIndex ? "림" : "외곽선";

    bool IsRim(int i) => i == RimIndex;

    // ── 색 값 ────────────────────────────────────────────────

    /// <summary>#RRGGBB(림은 #RRGGBBAA)를 읽는다. 틀리면 null</summary>
    static int[]? Parse(string? hex, bool rim)
    {
        var len = rim ? 8 : 6;
        if (hex is null || hex.Length != len + 1 || hex[0] != '#') return null;
        var parts = new int[len / 2];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(hex.AsSpan(1 + i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parts[i])) return null;
        return parts;
    }

    static string Format(int[] parts) => "#" + string.Concat(parts.Select(p => p.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>저장된 값을 대문자로 맞춘다. 형식이 틀리면 null(원래대로)</summary>
    static string? Canonical(string? hex, bool rim) => Parse(hex, rim) is { } p ? Format(p) : null;

    static Color ToColor(int[] parts) => Color.FromArgb(parts[0], parts[1], parts[2]);

    // ── 화면 ────────────────────────────────────────────────

    void DrawSlot(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? SelectedBack : SystemColors.Window)) e.Graphics.FillRectangle(back, e.Bounds);
        var box = new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 4, 16, 16);
        var value = _values[e.Index];
        if (Parse(value, IsRim(e.Index)) is { } p)
        {
            using var fill = new SolidBrush(ToColor(p));
            e.Graphics.FillRectangle(fill, box);
        }
        e.Graphics.DrawRectangle(Pens.Gray, box);
        TextRenderer.DrawText(e.Graphics, SlotName(e.Index), e.Font, new Point(e.Bounds.X + 26, e.Bounds.Y + 3), SystemColors.WindowText);
        TextRenderer.DrawText(e.Graphics, value ?? "원래대로", e.Font, new Point(e.Bounds.X + 96, e.Bounds.Y + 3), value == null ? SystemColors.GrayText : SystemColors.WindowText);
    }

    /// <summary>고른 칸의 값으로 오른쪽 칸들을 맞춘다</summary>
    void RefreshEditor()
    {
        _updating = true;
        var rim = IsRim(_selected);
        var value = _values[_selected];
        _original.Checked = value == null;
        var parts = Parse(value, rim);
        for (var i = 0; i < _bars.Length; i++)
        {
            var used = i < (rim ? 4 : 3);
            _bars[i].Visible = _barLabels[i].Visible = _barValues[i].Visible = used;
            _bars[i].Enabled = value != null;
            var v = parts != null && i < parts.Length ? parts[i] : 255;
            _bars[i].Value = v;
            _barValues[i].Text = v.ToString(CultureInfo.InvariantCulture);
        }
        _hex.MaxLength = rim ? 9 : 7;
        _hex.Enabled = value != null;
        _hex.Text = value ?? "";
        _hexError.Text = "";
        _updating = false;
        UpdateSwatch();
    }

    void UpdateSwatch()
    {
        var parts = Parse(_values[_selected], IsRim(_selected));
        _swatch.BackColor = parts != null ? ToColor(parts) : SystemColors.Control;
        _swatchText.Text = parts == null ? "원래대로" : _selected < BodyCount ? "곱할 색" : "";
        if (parts != null) _swatchText.ForeColor = parts[0] * 299 + parts[1] * 587 + parts[2] * 114 > 128000 ? Color.Black : Color.White;
        _list.Invalidate();
    }

    // ── 편집 ────────────────────────────────────────────────

    void OnBarChanged()
    {
        if (_updating || _values[_selected] == null) return;
        var rim = IsRim(_selected);
        var parts = new int[rim ? 4 : 3];
        for (var i = 0; i < parts.Length; i++) parts[i] = _bars[i].Value;
        for (var i = 0; i < _bars.Length; i++) _barValues[i].Text = _bars[i].Value.ToString(CultureInfo.InvariantCulture);
        _values[_selected] = Format(parts);
        _updating = true;
        _hex.Text = _values[_selected]!;
        _hexError.Text = "";
        _updating = false;
        UpdateSwatch();
        Queue();
    }

    void OnHexChanged()
    {
        if (_updating || _values[_selected] == null) return;
        var rim = IsRim(_selected);
        var text = _hex.Text.Trim();
        var parts = Parse(text, rim);
        if (parts == null)
        {
            _hexError.Text = rim ? "#RRGGBBAA 형식" : "#RRGGBB 형식";
            return;
        }
        _hexError.Text = "";
        _values[_selected] = Format(parts);
        _updating = true;
        for (var i = 0; i < parts.Length; i++)
        {
            _bars[i].Value = parts[i];
            _barValues[i].Text = parts[i].ToString(CultureInfo.InvariantCulture);
        }
        _updating = false;
        UpdateSwatch();
        Send();
    }

    void OnOriginalChanged()
    {
        if (_updating) return;
        _values[_selected] = _original.Checked ? null : IsRim(_selected) ? "#FFFFFF80" : "#FFFFFF";   // 흰색은 원본과 같다(§2.4b)
        RefreshEditor();
        Send();
    }

    // ── 바로 반영 ───────────────────────────────────────────

    ColorPreset Build()
    {
        var colors = new Dictionary<string, string?>(_source.Colors);   // 받은 목록에 없는 저장 항목은 그대로 둔다(§2.4d)
        for (var i = 0; i < BodyCount; i++) colors[_items[i]] = _values[i];
        return new()
        {
            Id = _source.Id,
            Name = _name.Text.Trim(),
            Character = _source.Character,
            Outfit = _source.Outfit,
            Colors = colors,
            Shade = _values[ShadeIndex],
            Rim = _values[RimIndex],
            Outline = _values[OutlineIndex],
            Eye = _eye,
            Favorite = _source.Favorite,
        };
    }

    /// <summary>슬라이더 값: 처음은 바로, 그 뒤는 100ms마다 마지막 값 하나(손을 떼면 마지막 틱이 마지막 값을 보낸다). 움직임이 멎으면 타이머가 선다</summary>
    void Queue()
    {
        if (_preview == null) return;
        if (_timer.Enabled) _dirty = true;
        else
        {
            Send();
            _timer.Start();
        }
    }

    /// <summary>보내지 못한 값이 있으면 보낸다(저장 직전)</summary>
    void Flush()
    {
        if (_dirty) Send();
    }

    void Send()
    {
        _dirty = false;
        if (_preview == null) return;
        PreviewSent = true;
        _preview(Build());
    }
}
