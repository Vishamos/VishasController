using System.Diagnostics;
using VishasController.Net;
using VishasController.UI;

namespace VishasController;

/// <summary>
/// 유튜브 연동(로그인) 상태와 인증 URL(명세 14 §6). 방송 상태·제목은 BroadcastControl이 맡는다.
/// 모든 멤버는 UI 스레드에서 쓴다.
/// </summary>
public sealed class YoutubeControl : IModuleControl
{
    readonly MainForm _mainForm;
    readonly Action<string, string> _showAuthBalloon;   // (제목, 내용). 누르면 인증 URL을 여는 중요 경고 풍선
    readonly Action _refresh;                           // 화면 전체를 다시 맞춘다

    YoutubeState _state = YoutubeState.Unknown;
    string? _authUrl;   // 구글 인증 URL. 화면·로그·알림에 쓰지 않는다(§6.7)

    public YoutubeControl(MainForm mainForm, Action<string, string> showAuthBalloon, Action refresh)
    {
        _mainForm = mainForm;
        _showAuthBalloon = showAuthBalloon;
        _refresh = refresh;
    }

    /// <summary>유튜브에는 ⚙ 창이 없어 쓰지 않는다</summary>
    public ModuleSettingsForm? SettingsDialog { get; set; }

    /// <summary>기억한 인증 URL이 있는지(연동 풍선을 누를 때 열지 가린다)</summary>
    public bool HasAuthUrl => _authUrl != null;

    public void Attach(SynapseClient client) => client.YoutubeStateChanged += OnState;

    public void Detach(SynapseClient client) => client.YoutubeStateChanged -= OnState;

    /// <summary>서버와 끊기면 상태를 알 수 없고, 인증 URL도 버린다(§6.5)</summary>
    public void Clear()
    {
        _state = YoutubeState.Unknown;
        _authUrl = null;
    }

    /// <summary>유튜브 줄의 "연동 필요" 글자와 버튼을 맞춘다. 트레이 툴팁에는 넣지 않는다</summary>
    public string? UpdateView()
    {
        _mainForm.SetYoutubeAuth(_state == YoutubeState.AuthRequired, _authUrl != null);
        return null;
    }

    void OnState(YoutubeState state, string authUrl)
    {
        if (_state != state)
        {
            _state = state;
            Log("유튜브 연동 상태: " + MessageParser.StateValue(state));
        }

        // URL은 로그인할 때까지 10분마다 새로 온다. 늘 마지막 것을 두되 알림은 처음 왔을 때만 띄운다(§6.2, §6.5)
        bool first = false;
        if (state != YoutubeState.AuthRequired) _authUrl = null;
        else if (authUrl.Length > 0)
        {
            first = _authUrl == null;
            _authUrl = authUrl;
        }
        if (first)
        {
            Log("유튜브 인증 URL 받음");
            _showAuthBalloon("유튜브 연동 필요", "이 알림이나 방송 탭의 \"유튜브 연동\" 버튼을 누르면 로그인 페이지가 열립니다.");
        }
        _refresh();
    }

    /// <summary>기억한 인증 URL을 검사해 기본 브라우저로 연다(§6.6). URL은 로그에 쓰지 않는다</summary>
    public void OpenAuthUrl()
    {
        if (_authUrl == null) return;
        if (!MessageParser.TryParseYoutubeAuthUrl(_authUrl, out var uri))
        {
            Log("유튜브 인증 URL 형식이 올바르지 않음", LogLevel.Warn);
            return;
        }
        try
        {
            // https인 것을 확인한 해석 결과만 셸로 넘긴다(기본 브라우저가 연다)
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log($"브라우저를 열지 못함 ({ex.GetType().Name})", LogLevel.Warn);
        }
    }

    // 방송 정보와 같은 로그 모듈을 쓴다(명세 14 §2.8)
    void Log(string text, LogLevel level = LogLevel.Info) => _mainForm.AddLog(Module.Obs, text, level);
}
