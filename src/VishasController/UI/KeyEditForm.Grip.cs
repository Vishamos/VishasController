namespace VishasController.UI;

/// <summary>키 편집 창의 줄 핸들(명세 11 §2.4a, §2.4b): 줄 선택, 끌어서 순서 바꾸기, Delete</summary>
public sealed partial class KeyEditForm
{
    KeyRow? _pressed;   // 핸들에서 왼쪽 버튼을 누르고 있는 줄
    Point _pressedAt;   // 누른 화면 좌표. 누르면서 표가 스크롤돼도 끌기로 보지 않으려고 화면 좌표를 쓴다
    bool _dragging;
    int _dropIndex;     // 놓일 자리: 이 번호의 줄 앞(줄 수와 같으면 끝)
    readonly Panel _dropLine = new() { Height = 2, BackColor = SystemColors.Highlight, Visible = false };
    readonly System.Windows.Forms.Timer _dragScroll = new() { Interval = 50 };   // 끄는 동안에만 돈다

    void InitDrag()
    {
        _host.Controls.Add(_dropLine);   // 표 안에 넣으면 줄로 배치되므로 표 위에 겹쳐 그린다
        _dragScroll.Tick += (_, _) => ScrollWhileDragging();
        Disposed += (_, _) => _dragScroll.Dispose();
    }

    void PressGrip(KeyRow row)
    {
        _pressed = row;
        _pressedAt = Cursor.Position;
    }

    void MoveGrip()
    {
        if (_pressed == null) return;
        if (!_dragging)
        {
            var slack = SystemInformation.DragSize;
            var now = Cursor.Position;
            if (Math.Abs(now.X - _pressedAt.X) <= slack.Width / 2 && Math.Abs(now.Y - _pressedAt.Y) <= slack.Height / 2) return;
            _dragging = true;
            _dragScroll.Start();
        }
        ShowDropLine();
    }

    /// <summary>커서에 가까운 줄 사이에 가로선을 보인다. 표 밖이면 보이는 범위의 끝으로 본다</summary>
    void ShowDropLine()
    {
        var y = Math.Clamp(_list.PointToClient(Cursor.Position).Y, 0, _list.ClientSize.Height);
        var rows = _list.Controls.OfType<KeyRow>().ToList();
        _dropIndex = rows.Count(r => r.Top + r.Height / 2 < y);
        var lineY = _dropIndex < rows.Count ? rows[_dropIndex].Top : rows[^1].Bottom;
        _dropLine.SetBounds(_list.Left, _list.Top + Math.Clamp(lineY - 1, 0, _list.ClientSize.Height - 2), _list.ClientSize.Width, 2);
        _dropLine.Visible = true;
        _dropLine.BringToFront();
    }

    void ScrollWhileDragging()
    {
        if (_pressed == null) return;
        var y = _list.PointToClient(Cursor.Position).Y;
        var edge = _pressed.Height;
        var step = y < edge ? -edge / 2 : y > _list.ClientSize.Height - edge ? edge / 2 : 0;
        if (step == 0) return;
        _list.AutoScrollPosition = new Point(0, -_list.AutoScrollPosition.Y + step);   // 읽을 때는 음수, 넣을 때는 양수
        ShowDropLine();
    }

    void DropGrip()
    {
        if (_dragging && _pressed is { } row)
        {
            var from = _list.Controls.GetChildIndex(row);
            var to = _dropIndex > from ? _dropIndex - 1 : _dropIndex;   // 자기 자리를 빼고 센다
            if (to != from) _list.Controls.SetChildIndex(row, to);   // 저장은 이 순서를 따른다
        }
        CancelDrag();
    }

    void CancelDrag()
    {
        _pressed = null;
        _dragging = false;
        _dragScroll.Stop();
        _dropLine.Visible = false;
    }

    /// <summary>[−]와 핸들의 Delete</summary>
    void RemoveSelected()
    {
        if (_selected == null) return;
        var row = _selected;
        _selected = null;
        // 포커스가 있는 줄을 그냥 빼면 WinForms가 다음 줄의 칸으로 포커스를 옮겨 그 줄이 선택된다
        if (row.ContainsFocus)
        {
            ActiveControl = null;
            Focus();
        }
        _list.Controls.Remove(row);
        row.Dispose();
    }

    /// <summary>줄 맨 왼쪽의 ≡ 핸들. 배율에서 잘리지 않게 글자 대신 크기에 맞춰 선을 그린다. Tab 이동은 걸리지 않는다</summary>
    sealed class RowGrip : Control
    {
        readonly KeyEditForm _form;
        readonly KeyRow _row;

        public RowGrip(KeyEditForm form, KeyRow row)
        {
            _form = form;
            _row = row;
            SetStyle(ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false;
            Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            _form.SelectRow(_row);
            if (e.Button == MouseButtons.Left) _form.PressGrip(_row);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _form.MoveGrip();
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _form.DropGrip();
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            // 놓을 때도 불리므로 OnMouseUp 뒤로 미룬다. 그때까지 끌기가 남아 있으면 놓지 못하고 잃은 것이라 취소한다
            if (!Capture && _form._pressed == _row && IsHandleCreated)
                BeginInvoke(() => { if (!Capture && _form._pressed == _row) _form.CancelDrag(); });
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var width = Width * 3 / 5;
            var gap = Math.Max(3, Height / 6);
            var thick = Math.Max(1, Height / 14);
            using var brush = new SolidBrush(SystemColors.GrayText);
            for (var i = -1; i <= 1; i++)
                e.Graphics.FillRectangle(brush, (Width - width) / 2, (Height - thick) / 2 + i * gap, width, thick);
        }
    }
}
