using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 송출컴 위젯(명세 14 §4): 플랫폼별 방송 여부와 시청자 수, 마이크 상태, 방송 제목, 카테고리를 보여 주는 작은 항상 위 창.
/// 보기만 한다(§4.4). 값이 바뀔 때만 다시 그리고 타이머·폴링은 없다(§4.8). UI 스레드에서만 쓴다.
/// </summary>
public sealed class WidgetForm : Form
{
    const uint WdaExcludeFromCapture = 0x11;   // WDA_EXCLUDEFROMCAPTURE(Windows 10 2004 이상)
    const int WmEnable = 0x000A;               // WM_ENABLE(wParam 0이면 비활성이 됨)
    const int WsExNoActivate = 0x08000000;
    const int WsExToolWindow = 0x00000080;     // 작업 표시줄·Alt+Tab에 나오지 않게

    const int Width96 = 260;     // 폭(논리 px, §4.7)
    const int Pad = 10;
    const int TileHeight = 54;
    const int TileGap = 6;
    const int MicHeight = 26;
    const int MicIconSize = 22;
    const int Gap = 8;

    static readonly Color Back = Color.FromArgb(32, 32, 32);
    static readonly Color Fore = Color.White;
    static readonly Color Dim = Color.FromArgb(170, 170, 170);
    static readonly Color Green = Color.FromArgb(40, 150, 70);
    static readonly Color Gray = Color.FromArgb(85, 88, 95);
    static readonly Color MicGreen = Color.FromArgb(79, 208, 125);   // 어두운 배경 위 글자라 칸의 초록보다 밝게
    static readonly Color MicRed = Color.FromArgb(255, 107, 107);

    readonly WidgetSettings _settings;
    readonly Action _save;
    readonly Action<string, LogLevel> _log;
    readonly Font _valueFont;
    readonly Font _micFont;
    readonly Font _textFont;

    // 마지막으로 그린 값. 같으면 다시 그리지 않는다(§4.8)
    MicState _mic;
    bool _chzzkLive;
    bool _youtubeLive;
    string _chzzkViewers = "";
    string _youtubeViewers = "";
    string _title = "";
    string _category = "";
    bool _hasState;

    bool _dragging;
    Point _dragStart;
    Point _dragOrigin;

    public WidgetForm(WidgetSettings settings, Action save, Action<string, LogLevel> log)
    {
        _settings = settings;
        _save = save;
        _log = log;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Back;
        DoubleBuffered = true;
        _valueFont = new Font(Font.FontFamily, 13f, FontStyle.Bold);
        _micFont = new Font(Font.FontFamily, 11f, FontStyle.Bold);
        _textFont = new Font(Font.FontFamily, 9.5f);
        MouseDown += OnDragDown;
        MouseMove += OnDragMove;
        MouseUp += OnDragUp;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExNoActivate | WsExToolWindow;
            return cp;
        }
    }

    /// <summary>시청자 수 글자(§4.3): 방송 중이면 숫자, 꺼짐이면 "꺼짐", 모르면 "—"</summary>
    static string ViewersText(BroadcastLive state, int? viewers) => state switch
    {
        BroadcastLive.Live => viewers is { } n ? n.ToString("N0") : "—",
        BroadcastLive.Off => "꺼짐",
        _ => "—",
    };

    /// <summary>마이크와 방송 값을 받는다. 보이는 글자·색이 같으면 아무것도 하지 않는다. status가 null이면 모름, status.Youtube가 null이면 유튜브는 연동 안 됨</summary>
    public void SetState(MicState mic, BroadcastStatus? status, bool registered)
    {
        var viewers = "—";
        var youtubeViewers = "—";
        var title = "—";
        var category = "—";
        if (registered && status != null)
        {
            var chzzk = status.Chzzk;
            viewers = ViewersText(chzzk.State, chzzk.Viewers);
            youtubeViewers = status.Youtube is { } y ? ViewersText(y.State, y.Viewers) : "연동 안 됨";
            title = chzzk.Title is { Length: > 0 } t ? t : "—";
            category = !chzzk.CategoryKnown ? "—" : chzzk.Category == null ? "없음" : chzzk.Category.Name ?? "";
        }
        bool chzzkLive = registered && status?.Chzzk.State == BroadcastLive.Live;
        bool youtubeLive = registered && status?.Youtube?.State == BroadcastLive.Live;
        if (_hasState && mic == _mic && chzzkLive == _chzzkLive && youtubeLive == _youtubeLive
            && viewers == _chzzkViewers && youtubeViewers == _youtubeViewers && title == _title && category == _category) return;
        _hasState = true;
        _mic = mic;
        _chzzkLive = chzzkLive;
        _youtubeLive = youtubeLive;
        _chzzkViewers = viewers;
        _youtubeViewers = youtubeViewers;
        _title = title;
        _category = category;
        Relayout();
        Invalidate();
    }

    /// <summary>보이기 전에 위치를 잡는다: 저장 위치가 어느 화면에도 없으면 주 화면 오른쪽 위(§4.7)</summary>
    public void ShowWidget()
    {
        Relayout();
        Location = SavedOrDefaultLocation();
        Show();
    }

    Point SavedOrDefaultLocation()
    {
        if (_settings.X is { } x && _settings.Y is { } y)
        {
            var center = new Point(x + Width / 2, y + Height / 2);
            if (Screen.AllScreens.Any(s => s.WorkingArea.Contains(center))) return new Point(x, y);
        }
        var area = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        int margin = LogicalToDeviceUnits(16);
        return new Point(area.Right - Width - margin, area.Top + margin);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_settings.ExcludeFromCapture) return;
        if (!SetWindowDisplayAffinity(Handle, WdaExcludeFromCapture))
            _log("위젯을 화면 캡처에서 빼지 못함 (이 Windows가 지원하지 않음)", LogLevel.Warn);
    }

    /// <summary>모달 창(ShowDialog)은 앱의 다른 창을 모두 비활성으로 만든다. 위젯은 보기만 하므로 다시 켜서 그동안에도 끌어서 옮길 수 있게 한다(§4.7)</summary>
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmEnable && m.WParam == IntPtr.Zero) EnableWindow(Handle, true);
    }

    // ── 그리기 ──────────────────────────────────────────────

    int TitleHeight(int textWidth)
    {
        int line = TextRenderer.MeasureText("가", _textFont).Height;
        int measured = TextRenderer.MeasureText(_title, _textFont, new Size(textWidth, 0), TextFormatFlags.WordBreak).Height;
        return Math.Min(measured, line * 2);   // 두 줄까지, 넘치면 …
    }

    void Relayout()
    {
        int w = LogicalToDeviceUnits(Width96);
        int pad = LogicalToDeviceUnits(Pad);
        int gap = LogicalToDeviceUnits(Gap);
        int line = TextRenderer.MeasureText("가", _textFont).Height;
        int h = LogicalToDeviceUnits(TileHeight) + gap + LogicalToDeviceUnits(MicHeight) + gap
            + TitleHeight(w - pad * 2) + line + pad * 2;
        ClientSize = new Size(w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int pad = LogicalToDeviceUnits(Pad);
        int gap = LogicalToDeviceUnits(Gap);
        int inner = ClientSize.Width - pad * 2;
        int y = pad;

        int split = LogicalToDeviceUnits(TileGap);
        int tileW = (inner - split) / 2;
        int tileH = LogicalToDeviceUnits(TileHeight);
        DrawTile(g, "치지직", _chzzkViewers, _chzzkLive, new Rectangle(pad, y, tileW, tileH));
        DrawTile(g, "유튜브", _youtubeViewers, _youtubeLive, new Rectangle(pad + inner - tileW, y, tileW, tileH));
        y += tileH + gap;

        DrawMic(g, new Rectangle(pad, y, inner, LogicalToDeviceUnits(MicHeight)));
        y += LogicalToDeviceUnits(MicHeight) + gap;

        int titleH = TitleHeight(inner);
        TextRenderer.DrawText(g, _title, _textFont, new Rectangle(pad, y, inner, titleH), Fore,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        y += titleH;
        TextRenderer.DrawText(g, _category, _textFont, new Rectangle(pad, y, inner, ClientSize.Height - y - pad), Dim,
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    /// <summary>플랫폼 칸(§4.2a): 방송 중이면 초록, 그 밖은 회색. 이름 아래 시청자 수</summary>
    void DrawTile(Graphics g, string name, string value, bool live, Rectangle r)
    {
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        using (var brush = new SolidBrush(live ? Green : Gray)) g.FillRectangle(brush, r);
        int inset = LogicalToDeviceUnits(4);
        int nameH = (r.Height - inset * 2) * 2 / 5;
        TextRenderer.DrawText(g, name, _textFont, new Rectangle(r.X, r.Y + inset, r.Width, nameH), Fore, flags);
        TextRenderer.DrawText(g, value, _valueFont, new Rectangle(r.X, r.Y + inset + nameH, r.Width, r.Height - inset * 2 - nameH), Fore, flags);
    }

    /// <summary>마이크 줄(§4.2b): 아이콘과 글자를 가운데에. 켜짐이 아니면 아이콘에 빗금</summary>
    void DrawMic(Graphics g, Rectangle r)
    {
        var (color, text) = _mic switch
        {
            MicState.On => (MicGreen, "켜짐"),
            MicState.Off => (MicRed, "꺼짐"),
            _ => (Dim, "모름"),
        };
        int icon = LogicalToDeviceUnits(MicIconSize);
        int space = LogicalToDeviceUnits(6);
        int textW = TextRenderer.MeasureText(g, text, _micFont, Size.Empty, TextFormatFlags.NoPadding).Width;
        int x = r.X + (r.Width - icon - space - textW) / 2;

        // 아이콘은 24×24 좌표로 그리고 크기만 맞춘다
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(x, r.Y + (r.Height - icon) / 2f);
        g.ScaleTransform(icon / 24f, icon / 24f);
        using (var brush = new SolidBrush(color))
        using (var head = new GraphicsPath())
        using (var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            head.AddArc(9, 2, 6, 6, 180, 180);
            head.AddArc(9, 8, 6, 6, 0, 180);
            head.CloseFigure();
            g.FillPath(brush, head);
            g.DrawArc(pen, 5, 4, 14, 14, 0, 180);
            g.DrawLine(pen, 12, 18, 12, 21);
            g.DrawLine(pen, 8, 21, 16, 21);
            if (_mic != MicState.On)
            {
                using var edge = new Pen(Back, 5f);   // 빗금이 아이콘과 붙어 보이지 않게 배경색으로 먼저 띄운다
                g.DrawLine(edge, 4, 3, 20, 21);
                g.DrawLine(pen, 4, 3, 20, 21);
            }
        }
        g.Restore(saved);

        TextRenderer.DrawText(g, text, _micFont, new Rectangle(x + icon + space, r.Y, textW, r.Height), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    // ── 끌어서 옮기기 (§4.7) ────────────────────────────────

    void OnDragDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _dragStart = Cursor.Position;
        _dragOrigin = Location;
    }

    void OnDragMove(object? sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var now = Cursor.Position;
        Location = new Point(_dragOrigin.X + now.X - _dragStart.X, _dragOrigin.Y + now.Y - _dragStart.Y);
    }

    void OnDragUp(object? sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (Location == _dragOrigin) return;
        _settings.X = Location.X;
        _settings.Y = Location.Y;
        _save();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _valueFont.Dispose();
            _micFont.Dispose();
            _textFont.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnableWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool enable);
}
