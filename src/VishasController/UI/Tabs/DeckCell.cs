namespace VishasController.UI.Tabs;

/// <summary>덱 버튼 하나. Click이 null이면 버튼이 아니라 작은 제목("주무기")이고, Dim이면 흐린 안내 글자("연결 안 됨")다.</summary>
sealed record DeckItem(string Text, bool Current = false, Action? Click = null, bool Enabled = true, bool Dim = false);

/// <summary>
/// 덱의 칸 하나(명세 16 §1.4∼§1.9): 제목과 ⚙, 아래에 칸 폭 전체의 버튼들. 넘치면 이 칸만 세로로 스크롤한다.
/// 버튼 구성이 전과 같으면 다시 만들지 않고 강조·활성·동작만 바꾼다(스크롤 위치 유지).
/// </summary>
sealed class DeckCell : Panel
{
    static readonly Color CurrentBack = Color.FromArgb(214, 232, 252);   // 각 탭의 강조와 같은 색
    const int SquareSize = 28;

    readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(3, 0, 3, 3) };
    string? _key;   // 지금 만들어진 구성

    /// <param name="settings">⚙를 눌렀을 때 할 일(그 설정이 있는 탭으로 이동)</param>
    public DeckCell(string title, Font iconFont, Action settings)
    {
        Dock = DockStyle.Fill;
        BorderStyle = BorderStyle.FixedSingle;
        var gear = new Button { Text = ModuleRow.SettingsGlyph, Font = iconFont, Size = new Size(SquareSize, SquareSize) };
        new ToolTip().SetToolTip(gear, "설정");
        gear.Click += (_, _) => settings();
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        header.Controls.Add(new Label { Text = title, AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
        header.Controls.Add(gear);
        Controls.Add(_body);
        Controls.Add(header);   // 나중에 넣은 것이 먼저 배치되어 맨 위에 온다
    }

    /// <summary>버튼 대신 흐린 글자 한 줄("연결 안 됨" 등)</summary>
    public void SetMessage(string message)
    {
        var key = "message\n" + message;
        if (key == _key) return;
        _key = key;
        Rebuild([new Label { Text = message, ForeColor = SystemColors.GrayText, AutoSize = false, Height = Font.Height + 12, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft }]);
    }

    /// <summary>버튼 목록을 보인다. 비어 있으면 안내 글자(§2 빈 칸)</summary>
    public void SetItems(IReadOnlyList<DeckItem> items)
    {
        if (items.Count == 0)
        {
            SetMessage("⚙에서 ☆로 추가");
            return;
        }
        var key = "items\n" + string.Join("\n", items.Select(i => $"{i.Click == null}:{i.Dim}:{i.Text}"));
        if (key != _key)
        {
            _key = key;
            Rebuild(items.Select(Create).ToList());
        }
        // Dock.Top은 거꾸로 넣었으므로 i번째 항목은 뒤에서 i번째 컨트롤이다
        for (var i = 0; i < items.Count; i++)
        {
            if (_body.Controls[items.Count - 1 - i] is not Button button) continue;
            var item = items[i];
            button.Tag = item.Click;   // 같은 글자라도 누를 때 보낼 값은 바뀔 수 있다
            button.Enabled = item.Enabled;
            // BackColor를 넣으면 UseVisualStyleBackColor가 꺼진다. 그것으로 지금 강조 중인지 본다
            if (item.Current == !button.UseVisualStyleBackColor) continue;
            if (item.Current) button.BackColor = CurrentBack;
            else
            {
                button.BackColor = Color.Empty;
                button.UseVisualStyleBackColor = true;
            }
        }
    }

    Control Create(DeckItem item)
    {
        if (item.Dim)
            return new Label { Text = item.Text, ForeColor = SystemColors.GrayText, AutoSize = false, Height = Font.Height + 12, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
        if (item.Click == null)
            return new Label { Text = item.Text, AutoSize = false, Height = Font.Height + 8, Dock = DockStyle.Top, TextAlign = ContentAlignment.BottomLeft };
        // 이름이 길면 …로 줄인다. 줄인 버튼은 WinForms가 전체 글자를 툴팁으로 보인다(§1.6)
        var button = new Button { Text = item.Text, Height = Font.Height + 14, Dock = DockStyle.Top, AutoEllipsis = true, UseMnemonic = false };
        button.Click += (_, _) => (button.Tag as Action)?.Invoke();
        return button;
    }

    void Rebuild(IReadOnlyList<Control> controls)
    {
        _body.SuspendLayout();
        // Dispose가 컬렉션에서 빼므로 foreach로 돌면 하나씩 건너뛴다(#14)
        while (_body.Controls.Count > 0) _body.Controls[0].Dispose();
        // Dock.Top은 나중에 넣은 것이 위에 오므로 거꾸로 넣는다
        for (var i = controls.Count - 1; i >= 0; i--) _body.Controls.Add(controls[i]);
        _body.ResumeLayout();
    }
}
