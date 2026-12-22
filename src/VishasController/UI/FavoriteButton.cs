namespace VishasController.UI;

/// <summary>목록 줄의 ☆ 버튼(덱에 보이기, 명세 16 §3.2). ▶와 같은 크기이고 연결과 관계없이 누를 수 있다.</summary>
static class FavoriteButton
{
    const int Side = 28;

    /// <param name="toggle">즐겨찾기를 뒤집고 바뀐 뒤의 상태를 돌려준다. 버튼 글자만 바꿔 목록은 다시 만들지 않는다</param>
    public static Button Create(bool on, Func<bool> toggle)
    {
        var button = new Button { Text = Glyph(on), Size = new Size(Side, Side) };
        new ToolTip().SetToolTip(button, "덱에 보이기");
        button.Click += (_, _) => button.Text = Glyph(toggle());
        return button;
    }

    public static string Glyph(bool on) => on ? "★" : "☆";
}
