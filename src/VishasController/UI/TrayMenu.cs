using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VishasController.UI;

/// <summary>트레이 오른쪽 클릭 메뉴. 작업 표시줄과 겹치지 않게 열고 Windows 11 메뉴처럼 그린다(명세 02 §1.5·§1.6).</summary>
public sealed class TrayMenu : ContextMenuStrip
{
    const int ScreenGap = 8;      // 작업 표시줄·화면 끝과의 간격
    const int ItemPadding = 5;    // 항목 글자 위아래 여백

    readonly MenuRenderer _renderer = new();

    public TrayMenu()
    {
        Renderer = _renderer;
    }

    protected override void OnItemAdded(ToolStripItemEventArgs e)
    {
        if (e.Item is ToolStripMenuItem item)
        {
            int pad = LogicalToDeviceUnits(ItemPadding);
            item.Padding = new Padding(0, pad, 0, pad);
        }
        base.OnItemAdded(e);
    }

    protected override void OnOpening(CancelEventArgs e)
    {
        _renderer.Dark = IsTaskbarDark();   // 실행 중에 테마를 바꿔도 다음에 열 때 따른다
        BackColor = _renderer.Back;
        base.OnOpening(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = DwmCornerRound;
        _ = DwmSetWindowAttribute(Handle, DwmWindowCornerPreference, ref round, sizeof(int));   // Windows 10은 실패하고 각진 모서리로 남는다
    }

    // NotifyIcon은 메뉴를 작업 표시줄과 겹치는 위치에 연다. 작업 표시줄이 앞으로 오면 "종료"가 가려지므로 작업 영역 안으로 옮긴다.
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        var area = Screen.FromRectangle(new Rectangle(x, y, width, height)).WorkingArea;
        int gap = LogicalToDeviceUnits(ScreenGap);
        area.Inflate(-gap, -gap);
        x = Math.Max(area.Left, Math.Min(x, area.Right - width));
        y = Math.Max(area.Top, Math.Min(y, area.Bottom - height));
        base.SetBoundsCore(x, y, width, height, specified);
    }

    /// <summary>작업 표시줄이 어두운 테마인지. 값이 없으면 밝은 테마로 본다.</summary>
    static bool IsTaskbarDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 1) is 0;

    const int DwmWindowCornerPreference = 33;   // DWMWA_WINDOW_CORNER_PREFERENCE
    const int DwmCornerRound = 2;               // DWMWCP_ROUND

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public bool Dark { get; set; }
        public Color Back => Dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
        Color Hover => Dark ? Color.FromArgb(61, 61, 61) : Color.FromArgb(234, 234, 234);
        Color Line => Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(218, 218, 218);
        Color Fore => Dark ? Color.White : Color.FromArgb(27, 27, 27);

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Back);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { /* 테두리는 Windows가 둥근 모서리와 함께 그린다 */ }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { /* 체크 칸을 다른 색으로 칠하지 않는다 */ }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            int margin = e.Item.Owner!.LogicalToDeviceUnits(4);
            var bounds = new Rectangle(margin, 1, e.Item.Width - margin * 2, e.Item.Height - 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(Hover);
            e.Graphics.FillRoundedRectangle(brush, bounds, new Size(margin * 2, margin * 2));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Fore;
            e.TextRectangle = new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width, e.Item.Height);
            e.TextFormat |= TextFormatFlags.VerticalCenter;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            float unit = e.Item.Owner!.LogicalToDeviceUnits(100) / 100f;
            float cx = e.ImageRectangle.X + e.ImageRectangle.Width / 2f;
            float cy = e.Item.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Fore, 1.5f * unit);
            e.Graphics.DrawLines(pen,
            [
                new PointF(cx - 5 * unit, cy),
                new PointF(cx - 1.5f * unit, cy + 3.5f * unit),
                new PointF(cx + 5 * unit, cy - 3.5f * unit),
            ]);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, 0, y, e.Item.Width, y);
        }
    }
}
