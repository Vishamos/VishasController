using System.Diagnostics;
using System.Globalization;
using VishasController.Net;

namespace VishasController;

/// <summary>
/// 확인용 로그 파일(명세 03 §4.1): 로그 탭 줄 전부와 조작 기록을 하루 한 파일에 적는다. 어느 스레드에서 불러도 된다.
/// 서버 주소·토큰·채팅 내용·닉네임·인증 URL·예외 메시지·파일 경로는 넣지 않는다(부르는 쪽 책임).
/// </summary>
static class FileLog
{
    const int KeepDays = 14;
    const int MaxRecord = 500;     // 조작 기록 한 줄의 길이 상한
    const int MaxFrames = 10;      // 예외의 호출 위치를 몇 단계까지 적는지
    const string Prefix = "controller_";
    const string DateFormat = "yyyy-MM-dd";

    static readonly string SettingsLogs = Path.Combine(AppSettings.DirPath, "logs");   // exe 옆에 쓸 수 없을 때, 그리고 예전 위치

    /// <summary>실행한 exe 옆의 logs. 거기에 쓸 수 없으면 설정 폴더의 logs(명세 03 §4.1e). 앱을 켤 때 한 번 정한다</summary>
    public static readonly string Dir = ChooseDir();

    /// <summary>exe 옆에 쓸 수 없어 설정 폴더에 적고 있는지</summary>
    public static bool UsesSettingsDir => Dir == SettingsLogs;

    static readonly object Gate = new();
    static DateTime _day;               // 마지막으로 적은 날. 바뀌면 오래된 파일을 지운다
    static string? _failure;            // 처음 쓰지 못했을 때의 예외 종류
    static Action<string>? _onFailure;

    static string ChooseDir()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "logs");
        try
        {
            Directory.CreateDirectory(beside);
            // 폴더가 있어도 쓰기 권한이 없을 수 있어 실제로 써 본다
            using var probe = new FileStream(Path.Combine(beside, $"probe_{Environment.ProcessId}.tmp"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return beside;
        }
        catch (Exception) { return SettingsLogs; }   // 이유와 관계없이 원래 위치에 적는다. 알리는 것은 부르는 쪽(UsesSettingsDir)
    }

    /// <summary>한 줄을 바로 파일에 쓴다. 쓰지 못해도 예외를 던지지 않는다</summary>
    public static void Write(Module module, string text, LogLevel level = LogLevel.Info)
    {
        Action<string>? notify = null;
        lock (Gate)
        {
            var now = DateTime.Now;
            try
            {
                Directory.CreateDirectory(Dir);
                if (now.Date != _day)
                {
                    _day = now.Date;
                    DeleteOld(now.Date);
                }
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"{now:HH:mm:ss.fff} [{MessageParser.LevelLabel(level)}] {module.DisplayName()}: {text.Replace('\r', ' ').Replace('\n', ' ')}{Environment.NewLine}");
                File.AppendAllText(Path.Combine(Dir, Prefix + now.ToString(DateFormat, CultureInfo.InvariantCulture) + ".log"), line);
            }
            catch (Exception e)
            {
                if (_failure == null)
                {
                    _failure = e.GetType().Name;
                    notify = _onFailure;
                }
            }
        }
        notify?.Invoke(_failure!);
    }

    /// <summary>조작 기록(명세 03 §4.1c). 로그 탭에는 넣지 않는다. 서버가 보낸 글자가 섞일 수 있어 §4대로 가리고 자른다</summary>
    public static void Record(Module module, string text, LogLevel level = LogLevel.Info) =>
        Write(module, MessageParser.Sanitize(text, MaxRecord), level);

    /// <summary>처리되지 않은 예외: 종류와 호출 위치(메서드 이름)만 적는다. 메시지와 파일 경로는 적지 않는다(명세 03 §4.1h)</summary>
    public static void Crash(Exception? exception, string where)
    {
        var parts = new List<string>();
        for (var e = exception; e != null; e = e.InnerException)
        {
            var calls = new StackTrace(e, fNeedFileInfo: false).GetFrames()
                .Select(f => f.GetMethod())
                .Where(m => m != null)
                .Take(MaxFrames)
                .Select(m => $"{m!.DeclaringType?.FullName}.{m.Name}");
            parts.Add($"{e.GetType().Name} ({string.Join(" <- ", calls)})");
        }
        Write(Module.App, $"처리되지 않은 예외({where}): {string.Join(" / 안쪽: ", parts)}", LogLevel.Error);
    }

    /// <summary>쓰지 못했을 때 앱을 켠 동안 한 번만 부른다(예외 종류). 이미 실패했으면 바로 부른다</summary>
    public static void OnFailure(Action<string> handler)
    {
        string? failed;
        lock (Gate)
        {
            _onFailure = handler;
            failed = _failure;
        }
        if (failed != null) handler(failed);
    }

    // 이름의 날짜가 KeepDays일보다 오래된 controller_yyyy-MM-dd.log만 지운다(같은 폴더의 다른 파일은 두기)
    // 예전 위치(설정 폴더)에 남은 것도 같은 규칙으로 지운다
    static void DeleteOld(DateTime today)
    {
        var dirs = new[] { Dir, SettingsLogs }.Distinct().Where(Directory.Exists);
        foreach (var path in dirs.SelectMany(d => Directory.GetFiles(d, Prefix + "*.log")))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!DateTime.TryParseExact(name[Prefix.Length..], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || (today - date).Days <= KeepDays) continue;
            try { File.Delete(path); }
            catch (Exception) { /* 열려 있는 등. 다음에 켜거나 날짜가 바뀔 때 다시 지운다 */ }
        }
    }
}
