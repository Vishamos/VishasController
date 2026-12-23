namespace VishasController.UI;

/// <summary>매칭 안 된 공간의 설정을 옮길 공간 고르기(명세 12 §7.6)</summary>
public sealed class SpaceRelinkForm : Form
{
    // 잘못 짝지으면 되돌리기 어려워 처음에는 아무것도 고르지 않는다
    readonly ComboBox _spaces = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Margin = new Padding(3, 3, 3, 9) };

    /// <summary>고른 공간 id</summary>
    public string? Chosen => _spaces.SelectedItem as string;

    public SpaceRelinkForm(string from, IReadOnlyList<string> spaceIds)
    {
        Text = "다시 연결";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(9);

        foreach (var id in spaceIds) _spaces.Items.Add(id);

        var ok = new Button { Text = "확인", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        _spaces.SelectedIndexChanged += (_, _) => ok.Enabled = Chosen != null;
        AcceptButton = ok;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        root.Controls.Add(new Label { Text = $"'{from}'의 설정을 옮길 공간", AutoSize = true, UseMnemonic = false });
        root.Controls.Add(_spaces);
        root.Controls.Add(buttons);
        Controls.Add(root);
    }
}
