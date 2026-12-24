namespace VishasController;

/// <summary>
/// settings.json과 같은 폴더의 .env(KEY=값 줄). 비밀 값(OBS_PASSWORD 등)을 둔다(명세 06 §5).
/// 사용자가 직접 편집하고 앱은 읽기만 한다. 값은 로그·화면에 쓰지 않는다.
/// </summary>
public static class EnvFile
{
    public const string ObsPasswordKey = "OBS_PASSWORD";
    public const string McpTokenKey = "MCP_TOKEN";   // MCP 접속 토큰(명세 15 §1.6)

    static string FilePath => Path.Combine(AppSettings.DirPath, ".env");

    /// <summary>키의 값. 파일·키가 없거나 읽지 못하면 빈 문자열.</summary>
    public static string Get(string key)
    {
        try
        {
            if (!File.Exists(FilePath)) return "";
            foreach (var line in File.ReadAllLines(FilePath))
                if (TryParse(line, out var k, out var v) && k == key) return v;
        }
        catch { /* 못 읽으면 값 없음 */ }
        return "";
    }

    static bool TryParse(string line, out string key, out string value)
    {
        key = value = "";
        var i = line.IndexOf('=');
        if (i <= 0 || line.TrimStart().StartsWith('#')) return false;
        key = line[..i].Trim();
        value = line[(i + 1)..];
        return true;
    }
}
