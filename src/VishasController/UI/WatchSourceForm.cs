using VishasController.Net;

namespace VishasController.UI;

/// <summary>감시 장면에 넣을 소스 고르기(명세 08 §3.5a). 캠·오버레이는 빼고 게임 소스만 고른다.</summary>
public sealed class WatchSourceForm : Form
{
    readonly CheckedListBox _list = new() { Dock = DockStyle.Fill, CheckOnClick = true };
    readonly Button _ok = new() { Text = "만들기", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };

    public IReadOnlyList<ObsSourceItem> Chosen => _list.CheckedItems.Cast<ObsSourceItem>().ToList();

    public WatchSourceForm(string gameSceneName, IReadOnlyList<ObsSourceItem> sources)
    {
        Text = "감시 장면 만들기";
        Size = new Size(380, 340);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var label = new Label
        {
            Text = $"'{gameSceneName}'에서 감시할 소스를 고르세요.\n캠·오버레이는 빼고 게임 화면만 고릅니다.",
            Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0),
            UseMnemonic = false,   // 이름의 &를 단축키 밑줄로 바꾸지 않는다
            AutoEllipsis = true,   // 긴 이름은 말줄임
        };
        foreach (var s in sources) _list.Items.Add(s);
        _list.DisplayMember = nameof(ObsSourceItem.Name);
        _list.ItemCheck += (_, e) =>
            BeginInvoke(() => _ok.Enabled = _list.CheckedItems.Count > 0);   // 체크 상태가 반영된 뒤 센다

        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_ok);
        AcceptButton = _ok;
        CancelButton = cancel;

        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(label);
    }
}
