using System.ComponentModel;
using System.Diagnostics;

namespace VishasController;

/// <summary>
/// 컨트롤러가 띄우는 VishaSynapse 서버 프로세스(명세 03 §2·§3)와 서버 폴더 관련 외부 실행(§4.5·§4.6).
/// 명령은 모두 고정이고, 사용자 입력(서버 폴더)은 작업 폴더·탐색기 인자로만 쓴다. 명령 문자열에 붙이지 않는다.
/// </summary>
public sealed class ServerProcess
{
    public const string ScriptName = "VishaCore.js";
    const string NodeExe = "node.exe";                                         // PATH에서 찾는다(명세 05 §2.3)
    const string SetSecretArguments = "tools/set-secret.js chzzk_client_secret";
    const int ErrorFileNotFound = 2;                                           // Win32 ERROR_FILE_NOT_FOUND

    readonly SynchronizationContext _ui;
    Process? _process;

    /// <summary>띄운 서버가 끝났을 때 (종료 코드). UI 스레드에서 부른다.</summary>
    public event Action<int>? Exited;

    public ServerProcess(SynchronizationContext ui) => _ui = ui;

    /// <summary>컨트롤러가 띄운 서버가 살아 있는지. 남이 띄운 서버는 모른다(명세 03 §2.8).</summary>
    public bool IsRunning => _process != null;

    /// <summary>서버 폴더에서 node VishaCore.js를 창 없이 실행한다. 시작하면 null, 못 하면 시냅스 줄에 보일 사유.</summary>
    public string? Start(string folder)
    {
        if (_process != null) return null;
        if (!IsDrivePath(folder) || !File.Exists(Path.Combine(folder, ScriptName)))
            return "서버 폴더에 VishaCore.js 없음";
        var node = FindNode();
        if (node == null) return "node를 찾을 수 없음";

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = node,
                Arguments = ScriptName,
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                // 출력은 넘겨받지 않는다. 넘겨받으면 계속 읽어야 서버가 멈추지 않는다(명세 03 §2.4)
            },
            EnableRaisingEvents = true,
        };
        process.Exited += OnExited;
        try
        {
            process.Start();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorFileNotFound)
        {
            process.Dispose();
            return "node를 찾을 수 없음";
        }
        catch (Exception ex)
        {
            process.Dispose();
            return $"서버 시작 실패: 실행 오류({ex.GetType().Name})";
        }
        _process = process;
        return null;
    }

    void OnExited(object? sender, EventArgs e)
    {
        // 스레드 풀에서 불린다. 상태는 UI 스레드에서만 바꾼다
        var process = (Process)sender!;
        int code;
        try { code = process.ExitCode; }
        catch { code = -1; /* 종료 코드를 읽지 못함: 예기치 못한 종료로 본다 */ }
        process.Dispose();
        _ui.Post(_ =>
        {
            if (!ReferenceEquals(_process, process)) return;   // Detach 뒤
            _process = null;
            Exited?.Invoke(code);
        }, null);
    }

    /// <summary>컨트롤러를 끌 때. 서버는 끄지 않고 그대로 둔다(명세 03 §4.3).</summary>
    public void Detach()
    {
        if (_process == null) return;
        _process.Exited -= OnExited;
        _process.Dispose();
        _process = null;
    }

    // ── 서버 폴더 버튼 (명세 03 §4.5·§4.6) ─────────────────

    /// <summary>서버 폴더 버튼을 쓸 수 있는지: 전체 경로이고 폴더가 있을 때.</summary>
    public static bool IsUsableFolder(string folder) =>
        folder.Length > 0 && IsDrivePath(folder) && Directory.Exists(folder);

    /// <summary>드라이브 문자 경로(X:\...)만 허용한다. \\host\share, \\?\ 같은 경로는 원격 실행·인증 전송 위험이 있어 거부한다.</summary>
    public static bool IsDrivePath(string path) =>
        Path.IsPathFullyQualified(path) && path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':'
        && (path[2] == '\\' || path[2] == '/');

    /// <summary>
    /// PATH에서 node.exe의 전체 경로를 찾는다. 이름만 주면 CreateProcess가 앱 폴더·현재 폴더를 먼저 뒤지므로
    /// 직접 찾고, 상대 경로·앱 폴더·현재 폴더는 후보에서 뺀다. 못 찾으면 null.
    /// </summary>
    static string? FindNode()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        var excluded = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
        foreach (var raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = raw.Trim().Trim('"');
            if (!IsDrivePath(dir)) continue;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            if (excluded.Any(e => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(e)), full, StringComparison.OrdinalIgnoreCase)))
                continue;
            var candidate = Path.Combine(full, NodeExe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>탐색기로 서버 폴더를 연다. 열면 null, 못 열면 사유.</summary>
    public static string? OpenFolder(string folder)
    {
        if (!IsUsableFolder(folder)) return "서버 폴더가 없음";
        // 셸 실행(UseShellExecute)은 경로가 파일이면 그 파일을 실행하므로 쓰지 않는다. 탐색기를 전체 경로로 띄운다
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var info = new ProcessStartInfo { FileName = explorer, UseShellExecute = false };
        info.ArgumentList.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        return Run(info);
    }

    /// <summary>
    /// 서버 폴더에서 node tools/set-secret.js chzzk_client_secret을 콘솔 창을 보이게 실행한다.
    /// 비밀 값은 사용자가 그 창에 직접 입력한다. 컨트롤러는 받거나 보내지 않는다.
    /// </summary>
    public static string? RunSetSecret(string folder)
    {
        if (!IsUsableFolder(folder)) return "서버 폴더가 없음";
        if (!File.Exists(Path.Combine(folder, "tools", "set-secret.js"))) return "서버 폴더에 tools/set-secret.js 없음";
        var node = FindNode();
        if (node == null) return "node를 찾을 수 없음";
        // 창 없는 앱(WinForms)이 콘솔 프로그램을 띄우면 새 콘솔 창이 생긴다. 입력을 넘겨받지 않는다
        return Run(new ProcessStartInfo
        {
            FileName = node,
            Arguments = SetSecretArguments,
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = false,
        });
    }

    static string? Run(ProcessStartInfo info)
    {
        try
        {
            Process.Start(info)?.Dispose();
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorFileNotFound)
        {
            return "node를 찾을 수 없음";
        }
        catch (Exception ex)
        {
            return $"실행하지 못함 ({ex.GetType().Name})";
        }
    }
}
