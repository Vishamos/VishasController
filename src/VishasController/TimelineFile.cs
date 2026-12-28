using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VishasController.Net;

namespace VishasController;

/// <summary>
/// 방송 타임라인 CSV 하나(명세 17 §1). 줄마다 바로 덧붙이고, 쓰지 못한 줄은 들고 있다가 다음에 함께 다시 쓴다(§1.7).
/// 엑셀에서 한글이 깨지지 않게 UTF-8 BOM, 줄 끝은 CRLF(§1.5).
/// </summary>
sealed class TimelineFile
{
    const string Header = "방송 경과,녹화 경과,종류,이름";
    const string NameFormat = "yyyy-MM-dd_HHmmss";
    const int MaxName = 500;
    static readonly TimeSpan SameBroadcast = TimeSpan.FromSeconds(60);

    public static readonly string Dir = Path.Combine(AppSettings.DirPath, "timeline");

    readonly string _path;
    readonly StringBuilder _pending = new();   // 아직 파일에 쓰지 못한 줄

    TimelineFile(string path) => _path = path;

    /// <summary>방송 시작 시각(PC 시각)을 이름으로 하는 파일. 파일은 첫 줄을 쓸 때 만든다</summary>
    public static TimelineFile Create(DateTime startedAt) =>
        new(Path.Combine(Dir, startedAt.ToString(NameFormat, CultureInfo.InvariantCulture) + ".csv"));

    /// <summary>이름의 시각이 방송 시작 시각과 60초 이내인 파일 중 가장 가까운 것. 없거나 폴더를 읽지 못하면 null(§3.6)</summary>
    public static TimelineFile? FindNear(DateTime startedAt)
    {
        try
        {
            if (!Directory.Exists(Dir)) return null;
            string? best = null;
            var bestGap = SameBroadcast;
            foreach (var path in Directory.GetFiles(Dir, "*.csv"))
            {
                if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) continue;
                var gap = (time - startedAt).Duration();
                if (gap > bestGap) continue;
                best = path;
                bestGap = gap;
            }
            return best == null ? null : new TimelineFile(best);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>파일에 적힌 마지막 마커 번호. 마커가 없거나 읽지 못하면 0</summary>
    public int LastMarker()
    {
        try
        {
            // 엑셀로 열어 둔 파일도 읽을 수 있게 쓰기를 허용하고 연다
            using var reader = new StreamReader(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var last = 0;
            while (reader.ReadLine() is { } line)
                if (Regex.Match(line, @"^[^,]*,[^,]*,마커,마커 (\d{1,9})$") is { Success: true } m)
                    last = Math.Max(last, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            return last;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>한 줄을 덧붙인다. 쓰지 못하면 예외 종류(줄은 남겨 둔다), 썼으면 null</summary>
    public string? Append(string streamElapsed, string recordElapsed, string kind, string name)
    {
        _pending.Append($"{streamElapsed},{recordElapsed},{kind},{Cell(name)}\r\n");
        return Flush();
    }

    /// <summary>남은 줄을 다시 쓴다</summary>
    public string? Flush()
    {
        if (_pending.Length == 0) return null;
        try
        {
            Directory.CreateDirectory(Dir);
            if (File.Exists(_path)) File.AppendAllText(_path, _pending.ToString(), new UTF8Encoding(false));
            else File.WriteAllText(_path, Header + "\r\n" + _pending, new UTF8Encoding(true));
            _pending.Clear();
            return null;
        }
        catch (Exception e) { return e.GetType().Name; }
    }

    // 주소 모양은 가리고, 수식으로 실행되지 않게 하고, 쉼표·큰따옴표가 든 칸은 감싼다(§1.5)
    static string Cell(string text)
    {
        text = MessageParser.Sanitize(text, MaxName);
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@') text = "'" + text;
        return text.Contains(',') || text.Contains('"') ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }
}
