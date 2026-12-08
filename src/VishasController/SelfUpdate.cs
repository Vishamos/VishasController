using System.ComponentModel;
using System.Diagnostics;

namespace VishasController;

/// <summary>
/// 시작할 때 옆에 놓인 새 실행 파일로 교체한다(명세 02 §3).
/// 단일 파일 앱은 실행 중에도 자기 exe 경로에서 어셈블리를 읽으므로, 실행 중인 exe의 이름을 바꾸거나 덮지 않는다.
/// 그래서 옛 앱은 새 파일을 켜고 끝나고, 새 파일이 자신을 본래 이름으로 복사한 뒤 그것을 켠다.
/// </summary>
static class SelfUpdate
{
    /// <summary>교체 과정에서 켜진 앱이라는 표시. 앞 앱이 끝나기를 기다리고, 새 파일을 다시 켜지 않는다.</summary>
    public const string UpdatedArg = "--updated";

    // publish_controller.bat이 같은 이름을 쓴다
    const string MainName = "VishasController.exe";
    const string NewName = "VishasController_new.exe";

    const int ReplaceAttempts = 20;
    const int ReplaceRetryMs = 250;

    /// <summary>다른 실행 파일을 켰으면 true(이 앱은 바로 끝낸다). 실패하면 false(지금 파일로 계속 실행한다).</summary>
    public static bool HandOver(bool updated)
    {
        var self = Environment.ProcessPath;
        var folder = Path.GetDirectoryName(self);
        if (self is null || folder is null) return false;
        var mainPath = Path.Combine(folder, MainName);
        var newPath = Path.Combine(folder, NewName);

        try
        {
            var name = Path.GetFileName(self);
            if (name.Equals(NewName, StringComparison.OrdinalIgnoreCase))
            {
                if (IsNewer(self, mainPath)) Replace(self, mainPath);
                return Start(mainPath);
            }

            if (!name.Equals(MainName, StringComparison.OrdinalIgnoreCase) || !File.Exists(newPath)) return false;
            if (IsNewer(newPath, self)) return !updated && Start(newPath);
            File.Delete(newPath);   // 교체를 마쳤거나 지금 파일보다 오래된 것
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            /* 교체는 다음 시작 때 다시 한다. 앱이 켜지는 것이 먼저 */
        }
        return false;
    }

    // 파일이 없으면 GetLastWriteTimeUtc가 1601년을 돌려주므로 없는 쪽이 오래된 것이 된다
    static bool IsNewer(string path, string other) => File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(other);

    static void Replace(string source, string target)
    {
        // 복사 도중 꺼져도 본래 파일이 깨지지 않게 다 복사한 뒤 바꾼다
        var temp = target + ".tmp";
        File.Copy(source, temp, overwrite: true);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, target, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < ReplaceAttempts && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(ReplaceRetryMs);   // 앞 앱이 완전히 끝나기 전에는 파일이 잠겨 있다
            }
        }
    }

    static bool Start(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path, UpdatedArg) { UseShellExecute = false });
        return process is not null;
    }
}
