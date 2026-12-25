using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace VishasController.UI;

/// <summary>
/// 감시 장면 스냅샷 보기(명세 08 §7.2). 휠로 확대·축소(화면 맞춤∼800%), 가운데 버튼 드래그로 이동,
/// <see cref="Picking"/>이 켜졌을 때만 왼쪽 버튼 드래그로 영역 선택. 좌표는 모두 캔버스 픽셀 기준이다.
/// </summary>
public sealed class SnapshotView : Control
{
    public const float MaxZoom = 8f;
    const float WheelStep = 1.25f;

    Bitmap? _image;
    float _zoom = 1f;
    PointF _offset;                 // 이미지 왼쪽 위가 컨트롤 안 어디에 있는지(화면 픽셀)
    Point? _dragStart;              // 영역 드래그 시작(캔버스)
    Rectangle? _selection;          // 드래그 중인 영역(캔버스)
    bool _picking;
    bool _panning;
    Point _panLast;

    /// <summary>이미 잡은 영역들(캔버스 좌표). 보이기만 한다.</summary>
    public List<Rectangle> Overlays { get; } = new();

    /// <summary>마우스가 가리키는 캔버스 좌표. 이미지 밖이거나 나가면 null</summary>
    public event Action<Point?>? CanvasPointChanged;

    /// <summary>왼쪽 드래그로 영역을 골랐을 때(캔버스 좌표)</summary>
    public event Action<Rectangle>? RegionSelected;

    /// <summary>확대 비율이 바뀔 때</summary>
    public event Action? ZoomChanged;

    public float Zoom => _zoom;
    public bool HasImage => _image != null;
    public Size ImageSize => _image?.Size ?? Size.Empty;
    public Rectangle? Selection => _selection;

    /// <summary>영역 잡는 중(§7.4a). 끄면 드래그 중이던 영역도 버린다</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Picking
    {
        get => _picking;
        set
        {
            _picking = value;
            if (!value) { _dragStart = null; _selection = null; Invalidate(); }
            if (!_panning) Cursor = IdleCursor;
        }
    }

    Cursor IdleCursor => _picking ? Cursors.Cross : Cursors.Default;

    public SnapshotView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(40, 40, 40);
        TabStop = true;
    }

    public void SetImage(Bitmap? image)
    {
        var refit = _image == null || image == null || _image.Size != image.Size;
        _image?.Dispose();
        _image = image;
        if (refit) Fit();
        Invalidate();
    }

    /// <summary>창에 전체가 들어오는 배율(100%보다 작을 수 있음). 이미지가 없거나 창이 아직 0이면 1</summary>
    float FitZoom()
    {
        if (_image == null || Width <= 0 || Height <= 0) return 1f;
        return Math.Min(Math.Min((float)Width / _image.Width, (float)Height / _image.Height), MaxZoom);
    }

    /// <summary>전체가 보이도록 맞추고 가운데에 놓는다(§7.2)</summary>
    public void Fit()
    {
        if (_image == null) return;
        _zoom = FitZoom();
        _offset = new PointF((Width - _image.Width * _zoom) / 2f, (Height - _image.Height * _zoom) / 2f);
        Invalidate();
        ZoomChanged?.Invoke();
    }

    public void SetSelection(Rectangle? selection)
    {
        _selection = selection;
        Invalidate();
    }

    /// <summary>컨트롤 중앙을 기준으로 확대 비율을 곱한다(± 버튼용)</summary>
    public void ZoomBy(float factor) => ZoomAt(factor, new PointF(Width / 2f, Height / 2f));

    void ZoomAt(float factor, PointF anchor)
    {
        var next = Math.Clamp(_zoom * factor, Math.Min(FitZoom(), 1f), MaxZoom);
        if (Math.Abs(next - _zoom) < 0.0001f) return;
        // 가리키는 캔버스 점이 그대로 같은 화면 위치에 남게 한다
        var cx = (anchor.X - _offset.X) / _zoom;
        var cy = (anchor.Y - _offset.Y) / _zoom;
        _zoom = next;
        _offset = new PointF(anchor.X - cx * _zoom, anchor.Y - cy * _zoom);
        Invalidate();
        ZoomChanged?.Invoke();
    }

    Point ToCanvas(Point screen)
    {
        var x = (int)Math.Floor((screen.X - _offset.X) / _zoom);
        var y = (int)Math.Floor((screen.Y - _offset.Y) / _zoom);
        return new Point(Math.Clamp(x, 0, Math.Max(0, ImageSize.Width - 1)), Math.Clamp(y, 0, Math.Max(0, ImageSize.Height - 1)));
    }

    bool InsideImage(Point screen)
    {
        var x = (screen.X - _offset.X) / _zoom;
        var y = (screen.Y - _offset.Y) / _zoom;
        return x >= 0 && y >= 0 && x < ImageSize.Width && y < ImageSize.Height;
    }

    RectangleF ToScreen(Rectangle r) =>
        new(_offset.X + r.X * _zoom, _offset.Y + r.Y * _zoom, r.Width * _zoom, r.Height * _zoom);

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        Focus();   // 휠 이벤트가 이 컨트롤로 오게 한다
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_image == null) return;
        ZoomAt(e.Delta > 0 ? WheelStep : 1f / WheelStep, e.Location);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_image == null) return;
        if (e.Button == MouseButtons.Middle) { _panning = true; _panLast = e.Location; Cursor = Cursors.SizeAll; }
        else if (e.Button == MouseButtons.Left && _picking)
        {
            _dragStart = ToCanvas(e.Location);
            _selection = new Rectangle(_dragStart.Value, new Size(1, 1));
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_image == null) return;
        if (_panning)
        {
            _offset = new PointF(_offset.X + e.X - _panLast.X, _offset.Y + e.Y - _panLast.Y);
            _panLast = e.Location;
            Invalidate();
        }
        else if (_dragStart is { } start)
        {
            _selection = Between(start, ToCanvas(e.Location));
            Invalidate();
        }
        CanvasPointChanged?.Invoke(InsideImage(e.Location) ? ToCanvas(e.Location) : null);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Middle && _panning) { _panning = false; Cursor = IdleCursor; }
        else if (e.Button == MouseButtons.Left && _dragStart is { } start)
        {
            _dragStart = null;
            var r = Between(start, ToCanvas(e.Location));
            _selection = null;   // 끝난 뒤에는 저장된 영역의 테두리만 남는다
            Invalidate();
            RegionSelected?.Invoke(r);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        CanvasPointChanged?.Invoke(null);
    }

    // 두 점을 모두 포함하는 영역(끝 픽셀 포함)
    static Rectangle Between(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X) + 1, Math.Abs(a.Y - b.Y) + 1);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        if (_image == null)
        {
            TextRenderer.DrawText(g, "스냅샷 새로 고침을 누르세요", Font, ClientRectangle, Color.Gainsboro,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        g.InterpolationMode = _zoom >= 2f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_image, new RectangleF(_offset.X, _offset.Y, _image.Width * _zoom, _image.Height * _zoom));

        using var saved = new Pen(Color.Gold, 1);
        foreach (var r in Overlays) g.DrawRectangle(saved, Rectangle.Round(ToScreen(r)));
        if (_selection is { } sel)
        {
            using var pen = new Pen(Color.Red, 1) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, Rectangle.Round(ToScreen(sel)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _image?.Dispose();
        base.Dispose(disposing);
    }
}
