using System.Diagnostics;
using VishasController.Net;
using VishasController.UI;

namespace VishasController;

/// <summary>
/// 치지직 모듈: 치지직 상태·인증 URL, 채팅 받기와 채팅 알림 풍선(명세 03 §5·§6). 풍선 띄우기(트레이)는 TrayContext가 맡는다.
/// 모든 메서드는 UI 스레드에서 부른다.
/// </summary>
public sealed class ChzzkControl : IModuleControl, IDisposable
{
    static readonly TimeSpan BalloonGap = TimeSpan.FromSeconds(4);   // 채팅 알림 최소 간격 (몰아서 표시)

    readonly MainForm _mainForm;
    readonly Func<bool> _registered;   // 시냅스에 등록돼 있는지
    readonly Action<string, string, ToolTipIcon, bool, bool> _showBalloon;   // (제목, 내용, 아이콘, 상태 알림인지, 누르면 인증 URL을 여는지)
    readonly Action _refresh;          // 화면 전체를 다시 맞춘다
    readonly System.Windows.Forms.Timer _balloonTimer;

    ChzzkState _state = ChzzkState.Unknown;
    string? _authUrl;           // 치지직 인증 URL(명세 03 §6.1). 화면·로그·알림에 쓰지 않는다
    int _pendingChats;          // 알림 간격 동안 쌓인 채팅 수
    ChzzkChat? _pendingLast;

    public ChzzkControl(MainForm mainForm, Func<bool> registered, Action<string, string, ToolTipIcon, bool, bool> showBalloon, Action refresh)
    {
        _mainForm = mainForm;
        _registered = registered;
        _showBalloon = showBalloon;
        _refresh = refresh;
        _balloonTimer = new System.Windows.Forms.Timer { Interval = (int)BalloonGap.TotalMilliseconds };
        _balloonTimer.Tick += (_, _) => FlushPendingBalloon();
    }

    /// <summary>치지직에는 ⚙ 창이 없어 쓰지 않는다</summary>
    public ModuleSettingsForm? SettingsDialog { get; set; }

    /// <summary>기억한 인증 URL이 있는지(연동 풍선을 누를 때 열지 가린다)</summary>
    public bool HasAuthUrl => _authUrl != null;

    public void Attach(SynapseClient client)
    {
        client.ChatReceived += OnChat;
        client.ChzzkStateChanged += OnState;
    }

    public void Detach(SynapseClient client)
    {
        client.ChatReceived -= OnChat;
        client.ChzzkStateChanged -= OnState;
    }

    /// <summary>서버와 끊기면 치지직 상태도 알 수 없고, 인증 URL도 버린다(명세 03 §6.1)</summary>
    public void Clear()
    {
        _state = ChzzkState.Unknown;
        _authUrl = null;
    }

    public string? UpdateView()
    {
        _mainForm.SetChzzkAuth(_authUrl != null);
        _mainForm.SetChzzk(!_registered() ? Health.Error
            : _state == ChzzkState.Unknown ? Health.Warning   // 상태 대기
            : StateHealth(_state), _registered() && _state == ChzzkState.AuthRequired);   // 글자는 "연동 필요"(명세 14 §1.1)
        return $"치지직: {StateText()}";
    }

    static Health StateHealth(ChzzkState s) => s switch
    {
        ChzzkState.Connected => Health.Ok,
        ChzzkState.Disconnected or ChzzkState.AuthRequired or ChzzkState.Disabled => Health.Error,
        _ => Health.Warning,
    };

    string StateText() => _state switch
    {
        ChzzkState.Connected => "채팅 받는 중",
        ChzzkState.Disconnected => "재연결 중(채팅 못 받음)",
        ChzzkState.AuthRequired => "재로그인 필요",
        ChzzkState.Disabled => "연동 꺼짐",
        _ => _registered() ? "상태 대기" : "-",
    };

    void OnState(ChzzkState state, string authUrl)
    {
        var prev = _state;
        _state = state;

        // 인증 URL: 새로 오면 바꾸고, auth_required를 벗어나면 버린다(명세 03 §6.1). URL 없는 auth_required는 기억한 것을 둔다
        bool newAuthUrl = false;
        if (state != ChzzkState.AuthRequired) _authUrl = null;
        else if (authUrl.Length > 0 && authUrl != _authUrl)
        {
            _authUrl = authUrl;
            newAuthUrl = true;
            _mainForm.AddLog(Module.Chzzk, "인증 URL 받음");   // URL은 쓰지 않는다(명세 03 §6.4)
        }
        if (prev != state)
        {
            _mainForm.AddLog(Module.Chzzk, "상태: " + MessageParser.StateValue(state));
            switch (state)
            {
                case ChzzkState.Disconnected:
                    _showBalloon("치지직 연결 끊김", "서버가 다시 연결하는 중입니다. 이 동안의 채팅은 받지 못합니다.", ToolTipIcon.Warning, true, false);
                    break;
                case ChzzkState.AuthRequired when !newAuthUrl:   // URL이 같이 왔으면 아래 연동 풍선 하나만
                    _showBalloon("치지직 재로그인 필요", "서버 PC에서 콘솔에 나온 인증 URL로 로그인해 주세요.", ToolTipIcon.Error, true, false);
                    break;
                case ChzzkState.Disabled:
                    _showBalloon("치지직 연동 꺼짐", "서버가 치지직 연동을 하지 않고 있습니다. 서버 설정을 확인한 뒤 서버를 다시 켜 주세요.", ToolTipIcon.Error, true, false);
                    break;
                case ChzzkState.Connected when prev is ChzzkState.Disconnected or ChzzkState.AuthRequired:
                    _showBalloon("치지직 다시 연결됨", "채팅을 다시 받습니다.", ToolTipIcon.Info, true, false);
                    break;
            }
        }
        // 자동으로 브라우저를 열지 않는다. 풍선이나 "치지직 연동" 버튼을 누르면 연다(명세 03 §6.2)
        if (newAuthUrl)
            _showBalloon("치지직 연동 필요", "이 알림이나 방송 탭의 \"치지직 연동\" 버튼을 누르면 로그인 페이지가 열립니다.",
                ToolTipIcon.Error, true, true);
        _refresh();
    }

    /// <summary>기억한 인증 URL을 검사해 기본 브라우저로 연다(명세 03 §6.3). URL은 로그에 쓰지 않는다.</summary>
    public void OpenAuthUrl()
    {
        if (_authUrl == null) return;
        if (!MessageParser.TryParseAuthUrl(_authUrl, out var uri))
        {
            _mainForm.AddLog(Module.Chzzk, "인증 URL 형식이 올바르지 않음");
            return;
        }
        try
        {
            // https인 것을 확인한 해석 결과만 셸로 넘긴다(기본 브라우저가 연다)
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            _mainForm.AddLog(Module.Chzzk, $"브라우저를 열지 못함 ({ex.GetType().Name})");
        }
    }

    // ── 채팅 알림 ───────────────────────────────────────────

    void OnChat(ChzzkChat chat)
    {
        _mainForm.AddChat(chat);
        if (_mainForm.IsBeingWatched) return;   // 보고 있으면 알릴 필요 없음

        if (!_balloonTimer.Enabled)
        {
            // 첫 채팅은 바로 알리고, 이후 BalloonGap 동안 온 것은 모아서 한 번에
            ShowChatBalloon(chat, 1);
            _balloonTimer.Start();
        }
        else
        {
            _pendingChats++;
            _pendingLast = chat;
        }
    }

    void FlushPendingBalloon()
    {
        if (_pendingChats == 0 || _pendingLast == null || _mainForm.IsBeingWatched)   // 그 사이 보기 시작했으면 알리지 않는다
        {
            _pendingChats = 0;
            _pendingLast = null;
            _balloonTimer.Stop();
            return;
        }
        ShowChatBalloon(_pendingLast, _pendingChats);
        _pendingChats = 0;
        _pendingLast = null;
    }

    void ShowChatBalloon(ChzzkChat last, int count)
    {
        var title = count == 1 ? $"{last.Nickname}" : $"새 채팅 {count}개";
        var role = last.RoleLabel.Length > 0 ? $"[{last.RoleLabel}] " : "";
        var body = count == 1 ? role + last.DisplayContent : $"{role}{last.Nickname}: {last.DisplayContent}";
        _showBalloon(title, body, ToolTipIcon.None, false, false);
    }

    /// <summary>앱 종료: 채팅 알림 타이머를 멈춘다</summary>
    public void Dispose() => _balloonTimer.Dispose();
}
