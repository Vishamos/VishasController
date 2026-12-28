using System.ComponentModel;
using Wpf = System.Windows;

namespace VishasController.UI.Tabs;

/// <summary>캐릭터 하위 탭의 WPF 목록(명세 11 §1.9, 시험). 줄 내용과 누를 때 할 일은 VishamosCharacterTab이 정한다.</summary>
public partial class CharacterListView
{
    /// <param name="fontSize">WPF 단위(1/96인치)</param>
    public CharacterListView(string font, string rowFont, double fontSize)
    {
        RowFont = new Wpf.Media.FontFamily(rowFont);
        InitializeComponent();
        FontFamily = new Wpf.Media.FontFamily(font);
        FontSize = fontSize;
    }

    /// <summary>줄 글자의 고정폭 글꼴</summary>
    public Wpf.Media.FontFamily RowFont { get; }

    internal void SetRows(IReadOnlyList<CharacterListRow> rows) => List.ItemsSource = rows;

    /// <summary>WPF가 배치와 그리기를 마친 뒤에 부른다</summary>
    internal void AfterRender(Action done) => Dispatcher.BeginInvoke(done, Wpf.Threading.DispatcherPriority.ContextIdle);

    void Go_Click(object sender, Wpf.RoutedEventArgs e) => Row(sender).Go?.Invoke();

    void Star_Click(object sender, Wpf.RoutedEventArgs e) => Row(sender).ToggleStar();

    static CharacterListRow Row(object sender) => (CharacterListRow)((Wpf.FrameworkElement)sender).DataContext;
}

/// <summary>목록 한 줄. 화면 요소는 보이는 줄만 만들어지고 돌려 쓰이므로(가상화) 상태는 모두 여기에 둔다.</summary>
sealed class CharacterListRow : INotifyPropertyChanged
{
    bool _current, _canGo, _starOn;
    Func<bool>? _toggle;

    public required string Text { get; init; }

    /// <summary>"주무기" 같은 머리글 줄(버튼 없음)</summary>
    public bool IsHeader { get; init; }

    /// <summary>▶를 눌렀을 때</summary>
    public Action? Go { get; init; }

    public bool HasStar => _toggle != null;
    public string Star => FavoriteButton.Glyph(_starOn);
    public bool IsCurrent { get => _current; set => Set(ref _current, value, nameof(IsCurrent)); }
    public bool CanGo { get => _canGo; set => Set(ref _canGo, value, nameof(CanGo)); }

    /// <summary>☆를 둔다. toggle은 즐겨찾기를 뒤집고 바뀐 뒤의 상태를 돌려준다</summary>
    public void UseStar(bool on, Func<bool> toggle) => (_starOn, _toggle) = (on, toggle);

    public void ToggleStar()
    {
        if (_toggle != null) Set(ref _starOn, _toggle(), nameof(Star));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    void Set(ref bool field, bool value, string name)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
