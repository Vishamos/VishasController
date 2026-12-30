using System.Diagnostics;
using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 비샤모스 탭 목록이 느린 곳을 찾기 위한 시간 기록(명세 03 §4.1k). 확인용 로그 파일에만 적는다. UI 스레드에서만 부른다.
/// </summary>
sealed class ListTimer(string name)
{
    long? _asked;   // 답을 기다리는 요청을 보낸 때

    /// <summary>WPF 목록을 띄운 뒤에 넣는다. WPF는 자기 Dispatcher에서 그리므로 "화면까지"를 그 뒤까지 잰다(명세 11 §1.9g)</summary>
    public static Action<Action>? AfterWpfRender { get; set; }

    public static string Ms(long start) => $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:0}ms";

    /// <summary>답을 기다리는 요청(다시 읽기, ▶)을 보내기 직전</summary>
    public void Asked() => _asked = Stopwatch.GetTimestamp();

    /// <summary>답이 왔을 때. 기다리던 것이 없으면(다른 곳이 보낸 요청의 답) 적지 않는다</summary>
    public void Answered()
    {
        if (_asked is { } asked) Record($"{name} 목록 답 {Ms(asked)}");
        _asked = null;
    }

    /// <summary>목록을 다시 만들었거나 강조만 바꾼 뒤. start는 시작한 때</summary>
    public void Drew(string what, int rows, long start)
    {
        var made = Ms(start);
        OnPainted(() => Record($"{name} 목록 {what} {rows}줄 {made}, 화면까지 {Ms(start)}"));
    }

    /// <summary>탭을 누른 때부터 그 탭이 화면에 나올 때까지를 적는다</summary>
    public static void Watch(TabControl tabs)
    {
        long start = 0;
        tabs.Selecting += (_, _) => start = Stopwatch.GetTimestamp();
        tabs.Selected += (_, e) =>
        {
            var (from, title) = (start, e.TabPage?.Text);
            OnPainted(() => Record($"{title} 탭 열기 {Ms(from)}, {Usage()}"));
        };
    }

    /// <summary>탭의 WPF 목록을 처음 띄우기 직전(탭마다 한 번). 메모리·CPU를 적는다(명세 11 §1.9g)</summary>
    public static void BeforeWpf() => Record($"WPF 띄우기 직전 {Usage()}");

    /// <summary>탭의 WPF 목록을 처음 띄우고 화면에 나온 뒤</summary>
    public static void AfterWpf() => OnPainted(() => Record($"WPF 띄운 직후 {Usage()}"));

    // 개인 메모리와 앱이 지금까지 쓴 CPU 시간
    static string Usage()
    {
        using var process = Process.GetCurrentProcess();
        return $"메모리 {process.PrivateMemorySize64 / 1048576.0:0}MB, CPU {process.TotalProcessorTime.TotalSeconds:0.00}초";
    }

    // Idle은 밀린 메시지(그리기 포함)를 모두 처리한 뒤에 온다. 한 번만 받고 뗀다
    static void OnPainted(Action done)
    {
        void Handler(object? sender, EventArgs e)
        {
            Application.Idle -= Handler;
            if (AfterWpfRender is { } after) after(done);
            else done();
        }
        Application.Idle += Handler;
    }

    static void Record(string text) => FileLog.Record(Module.Vishamos, $"[시간] {text}");
}
