using System.Globalization;

namespace VishasController;

/// <summary>
/// 컨트롤러가 마지막으로 켜져 있던 시각(명세 10 §2.2b). 튕기면 종료 시각을 남길 수 없어 실행 중에도 1분마다 쓴다.
/// settings.json을 자주 다시 쓰면 깨질 위험이 있어 파일을 나눴다.
/// </summary>
static class LastAlive
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);
    static string FilePath => Path.Combine(AppSettings.DirPath, "last_alive.txt");

    /// <summary>꺼진 지 10분 이내인지. 파일이 없거나 읽지 못하거나 미래 시각이면 false</summary>
    public static bool IsRecent()
    {
        try
        {
            var text = File.ReadAllText(FilePath).Trim();
            if (!DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last)) return false;
            var elapsed = DateTimeOffset.UtcNow - last;
            return elapsed >= TimeSpan.Zero && elapsed <= Limit;
        }
        catch { return false; /* 파일 없음·읽기 실패면 시작 프리셋으로 켠다 */ }
    }

    /// <summary>지금 시각을 덮어쓴다</summary>
    public static void Write()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DirPath);
            File.WriteAllText(FilePath, DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch { /* 실패해도 알리지 않는다(명세 10 §2.2b). 다음 1분 뒤에 다시 쓴다 */ }
    }
}
