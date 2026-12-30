using System.Runtime.CompilerServices;
using System.Windows.Forms.Integration;

namespace VishasController.UI.Tabs;

/// <summary>
/// 비샤모스 하위 탭의 표에 WPF 목록을 넣는다(명세 11 §1.9f, 명세 13 §3.1b). WPF 형식은 Host 안에서만 써서
/// 부르기 전에는 WPF 어셈블리를 읽지 않게 한다.
/// </summary>
static class VishamosListHost
{
    /// <summary>목록을 root의 다음 칸에 넣고, 줄을 보이는 일을 돌려준다</summary>
    public static Action<IReadOnlyList<VishamosListRow>> Add(TableLayoutPanel root)
    {
        ListTimer.BeforeWpf();   // WPF 어셈블리를 읽기 전에 잰다
        var show = Host(root);
        ListTimer.AfterWpf();
        return show;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Action<IReadOnlyList<VishamosListRow>> Host(TableLayoutPanel root)
    {
        var font = Control.DefaultFont;
        var view = new VishamosListView(font.FontFamily.Name, FontFamily.GenericMonospace.Name, ModuleRow.IconFontName.Value, font.SizeInPoints * 96 / 72);
        root.Controls.Add(new ElementHost { Dock = DockStyle.Fill, Margin = new Padding(9, 3, 9, 3), Child = view });
        ListTimer.AfterWpfRender = view.AfterRender;
        return view.SetRows;
    }
}
