using VishasController.Net;
using VishasController.UI;

namespace VishasController;

/// <summary>
/// 시냅스 연결로 상태를 받는 모듈(시냅스·치지직·비샤모스·바디)의 공통 틀. TrayContext가 네 모듈에 같은 때 부르고,
/// 기능 처리는 모듈별 클래스가 한다. 모든 멤버는 UI 스레드에서 쓴다.
/// </summary>
public interface IModuleControl
{
    /// <summary>새 SynapseClient를 만들었을 때 받을 이벤트를 단다</summary>
    void Attach(SynapseClient client);

    /// <summary>클라이언트를 버릴 때 이벤트를 모두 뗀다. 멈추기 전에 올려 둔 이벤트가 나중에 UI 스레드에서 돌아도 받지 않게 한다</summary>
    void Detach(SynapseClient client);

    /// <summary>시냅스 서버와 끊겼을 때(등록 상태를 벗어남·일부러 다시 접속) 받은 상태를 비운다</summary>
    void Clear();

    /// <summary>탭 점 색 등 화면 상태를 지금 값으로 맞추고, 트레이 툴팁에 넣을 한 줄을 돌려준다(없으면 null)</summary>
    string? UpdateView();

    /// <summary>열려 있는 ⚙ 창. 기기 설정 답이 오면 이 창의 칸을 채운다. 닫혀 있으면 null</summary>
    ModuleSettingsForm? SettingsDialog { get; set; }
}
