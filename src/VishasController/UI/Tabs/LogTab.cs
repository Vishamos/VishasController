using System.Diagnostics;
using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>
/// 로그 탭: 등급 필터 드롭다운, "로그 폴더 열기"와 목록(시각, 모듈, 내용). 화면에는 최근 MaxEntries줄만 두고, 들어온 줄은 모두 로그 파일에도 적는다(명세 03 §4.1).
/// 서버 주소·채팅 내용·닉네임은 넣지 않는다(부르는 쪽 책임).
/// </summary>
public sealed class LogTab : UserControl
{
    const int MaxEntries = 1000;
    const string All = "전체";

    readonly record struct Entry(DateTime Time, Module Module, string Text, LogLevel Level);

    readonly Queue<Entry> _entries = new();
    readonly ComboBox _levelFilter;   // 0 전체, 1 경고 이상, 2 에러
    readonly ListView _list;

    public LogTab()
    {
        _levelFilter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, Margin = new Padding(3, 6, 3, 3) };
        _levelFilter.Items.AddRange(new object[] { All, "경고 이상", "에러" });
        _levelFilter.SelectedIndex = 0;
        _levelFilter.SelectedIndexChanged += (_, _) => Rebuild();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        top.Controls.Add(FilterLabel("등급:"));
        top.Controls.Add(_levelFilter);
        var openFolder = new Button { Text = "로그 폴더 열기", AutoSize = true, Margin = new Padding(12, 5, 3, 3) };
        openFolder.Click += (_, _) => OpenFolder();
        top.Controls.Add(openFolder);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        _list.Columns.Add("시각", 80);
        _list.Columns.Add("모듈", 80);
        _list.Columns.Add("내용", 480);

        Controls.Add(_list);
        Controls.Add(top);
    }

    static Label FilterLabel(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(6, 9, 0, 3) };

    /// <summary>탐색기로 로그 폴더를 연다. 없으면 만든 뒤 연다(명세 03 §4.1j)</summary>
    void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(FileLog.Dir);
            using var process = Process.Start(new ProcessStartInfo(FileLog.Dir) { UseShellExecute = true });
        }
        catch (Exception e) { Add(Module.App, $"로그 폴더를 열지 못함 ({e.GetType().Name})", LogLevel.Warn); }   // 경로가 섞일 수 있어 예외 종류만
    }

    /// <summary>로그 한 줄을 더한다. UI 스레드에서 부른다. time이 없으면 지금 시각.</summary>
    public void Add(Module module, string text, LogLevel level = LogLevel.Info, DateTime? time = null)
    {
        FileLog.Write(module, text, level);   // 파일의 시각은 적는 때의 PC 시각(명세 03 §4.1f)
        var entry = new Entry(time ?? DateTime.Now, module, text, level);
        _entries.Enqueue(entry);

        _list.BeginUpdate();
        if (_entries.Count > MaxEntries)
        {
            // 목록은 걸러진 줄을 같은 순서로 보여 주므로, 지워진 가장 오래된 줄이 보이던 것이면 목록의 첫 줄이다
            var removed = _entries.Dequeue();
            if (Matches(removed) && _list.Items.Count > 0) _list.Items.RemoveAt(0);
        }
        if (Matches(entry))
            _list.Items.Add(ToItem(entry)).EnsureVisible();
        _list.EndUpdate();
    }

    bool Matches(Entry e) =>
        _levelFilter.SelectedIndex switch
        {
            1 => e.Level >= LogLevel.Warn,
            2 => e.Level == LogLevel.Error,
            _ => true,
        };

    static ListViewItem ToItem(Entry e) =>
        new(new[] { e.Time.ToString("HH:mm:ss"), e.Module.DisplayName(), e.Text });

    void Rebuild()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in _entries)
            if (Matches(e)) _list.Items.Add(ToItem(e));
        if (_list.Items.Count > 0) _list.EnsureVisible(_list.Items.Count - 1);
        _list.EndUpdate();
    }
}
