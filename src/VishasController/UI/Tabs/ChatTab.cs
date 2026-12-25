using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 방송 탭 › 방송 하위 탭의 왼쪽 채팅 목록(명세 04 §1). "치지직 연동" 버튼은 방송 탭 맨 위 줄에 있다(명세 04 §2.2).
/// </summary>
public sealed class ChatTab : UserControl
{
    const int MaxRows = 1000;
    const int ContentColumn = 2;
    const int TextLeft = 6;   // 목록이 직접 그리는 칸의 왼쪽 여백(96 DPI)
    const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter
        | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    /// <summary>내용의 조각. Url이 있으면 이모지이고 Text는 그림이 없을 때 보일 :코드:</summary>
    sealed record Part(string Text, string? Url);

    readonly ListView _list;
    readonly EmojiImages _emojis = new();
    ListViewItem? _hovered;

    public ChatTab()
    {
        _list = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ShowItemToolTips = true,
            HideSelection = false,
            OwnerDraw = true,   // 내용 칸에 이모지 그림을 그린다(명세 04 §1.6)
        };
        _list.Columns.Add("시각", 70);
        _list.Columns.Add("닉네임", 130);
        _list.Columns.Add("내용", 400);
        _list.Resize += (_, _) => FitLastColumn();
        _list.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += DrawCell;
        // OwnerDraw 목록은 마우스가 줄에 올라가면 칸 그리기 없이 줄만 다시 칠하는 일이 있어, 그 줄을 다시 그린다
        _list.MouseMove += (_, e) =>
        {
            var item = _list.GetItemAt(e.X, e.Y);
            if (item == _hovered) return;
            _hovered = item;
            if (item != null) _list.Invalidate(item.Bounds);
        };
        _list.MouseLeave += (_, _) => _hovered = null;
        _emojis.Loaded += RedrawRows;
        // 그리는 중에 불리므로 로그는 그린 뒤에 남긴다
        _emojis.HostBlocked += host => BeginInvoke(() => (FindForm() as MainForm)?.AddLog(Module.Chzzk,
            $"이모지 이미지를 받지 않음(허용하지 않는 주소): {MessageParser.Sanitize(host, 100)}"));

        Controls.Add(_list);
    }

    public void AddChat(ChzzkChat chat)
    {
        bool atBottom = IsScrolledToBottom();

        var item = new ListViewItem(chat.Time.ToString("HH:mm:ss"));
        item.SubItems.Add(chat.Nickname);
        item.SubItems.Add(chat.DisplayContent);
        item.ToolTipText = $"{chat.Nickname}: {chat.DisplayContent}";
        item.ForeColor = chat.Role switch
        {
            "streamer" => Color.FromArgb(140, 60, 200),
            "streaming_channel_manager" or "streaming_chat_manager" => Color.FromArgb(20, 130, 60),
            _ => SystemColors.WindowText,
        };
        item.Tag = SplitEmojis(chat);

        _list.BeginUpdate();
        _list.Items.Add(item);
        while (_list.Items.Count > MaxRows) _list.Items.RemoveAt(0);
        _list.EndUpdate();

        // 사용자가 위로 스크롤해 옛 채팅을 보고 있으면 끌어내리지 않는다
        if (atBottom) item.EnsureVisible();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        // 창이 처음 보이거나 이 탭으로 돌아왔을 때 (예전 채팅 창의 OnShown과 같은 처리)
        if (!Visible) return;
        FitLastColumn();
        if (_list.Items.Count > 0) _list.Items[^1].EnsureVisible();
    }

    /// <summary>URL이 있는 이모지가 하나라도 있으면 조각 목록, 없으면 null(목록이 글자를 그대로 그린다)</summary>
    static Part[]? SplitEmojis(ChzzkChat chat)
    {
        var content = chat.Content;
        var parts = new List<Part>();
        int done = 0, from = 0;
        while (chat.Emojis.Count > 0)
        {
            int start = content.IndexOf("{:", from, StringComparison.Ordinal);
            if (start < 0) break;
            int end = content.IndexOf(":}", start + 2, StringComparison.Ordinal);
            if (end < 0) break;
            var code = content[(start + 2)..end];
            if (!chat.Emojis.TryGetValue(code, out var url) || url.Length == 0)
            {
                from = start + 1;
                continue;
            }
            if (start > done) parts.Add(new Part(Plain(content[done..start]), null));
            parts.Add(new Part($":{code}:", url));
            done = from = end + 2;
        }
        if (parts.Count == 0) return null;
        if (done < content.Length) parts.Add(new Part(Plain(content[done..]), null));
        return parts.ToArray();

        static string Plain(string s) => s.Replace("{:", ":").Replace(":}", ":");
    }

    void DrawCell(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ColumnIndex != ContentColumn || e.Item?.Tag is not Part[] parts)
        {
            e.DrawDefault = true;
            return;
        }

        int height = Math.Max(1, e.Bounds.Height - 2);
        var images = new Image?[parts.Length];
        bool any = false;
        for (int i = 0; i < parts.Length; i++)
            if (parts[i].Url is { } url)
                any |= (images[i] = _emojis.Get(url, height)) != null;
        if (!any)
        {
            e.DrawDefault = true;
            return;
        }

        bool selected = e.Item.Selected;
        var back = !selected ? _list.BackColor : _list.Focused ? SystemColors.Highlight : SystemColors.Control;
        var fore = selected && _list.Focused ? SystemColors.HighlightText : e.Item.ForeColor;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);

        int x = e.Bounds.Left + LogicalToDeviceUnits(TextLeft), right = e.Bounds.Right;
        for (int i = 0; i < parts.Length && x < right; i++)
        {
            var rest = new Rectangle(x, e.Bounds.Top, right - x, e.Bounds.Height);
            if (images[i] is { } image)
            {
                int width = Math.Max(1, image.Width * height / image.Height);
                if (width > rest.Width)
                {
                    TextRenderer.DrawText(e.Graphics, "...", _list.Font, rest, fore, TextFlags | TextFormatFlags.EndEllipsis);
                    break;
                }
                e.Graphics.DrawImage(image, x, e.Bounds.Top + 1, width, height);
                x += width;
            }
            else
            {
                int width = TextRenderer.MeasureText(e.Graphics, parts[i].Text, _list.Font,
                    new Size(int.MaxValue, e.Bounds.Height), TextFlags).Width;
                TextRenderer.DrawText(e.Graphics, parts[i].Text, _list.Font, rest, fore, TextFlags | TextFormatFlags.EndEllipsis);
                x += width;
            }
        }
    }

    /// <summary>그 이모지가 있는 보이는 줄만 다시 그린다</summary>
    void RedrawRows(string url)
    {
        if (!_list.IsHandleCreated || !_list.Visible) return;
        for (int i = _list.TopItem?.Index ?? 0; i < _list.Items.Count; i++)
        {
            var item = _list.Items[i];
            var bounds = item.Bounds;
            if (bounds.Top >= _list.ClientRectangle.Bottom) break;
            if (item.Tag is Part[] parts && parts.Any(p => p.Url == url)) _list.Invalidate(bounds);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _emojis.Dispose();
        base.Dispose(disposing);
    }

    bool IsScrolledToBottom()
    {
        if (_list.Items.Count == 0 || !_list.IsHandleCreated || !_list.Visible) return true;
        var last = _list.Items[^1];
        return _list.ClientRectangle.IntersectsWith(last.Bounds);
    }

    void FitLastColumn()
    {
        if (_list.Columns.Count == 0) return;
        int used = 0;
        for (int i = 0; i < _list.Columns.Count - 1; i++) used += _list.Columns[i].Width;
        _list.Columns[^1].Width = Math.Max(120, _list.ClientSize.Width - used);
    }

    /// <summary>깜빡임 줄인 ListView</summary>
    sealed class BufferedListView : ListView
    {
        public BufferedListView() => DoubleBuffered = true;
    }
}
