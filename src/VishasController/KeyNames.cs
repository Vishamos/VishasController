using System.Globalization;

namespace VishasController;

/// <summary>Windows 가상 키 코드와 키 이름(명세 11 §2.7). 키 편집 창과 MCP 도구가 같은 이름을 쓴다</summary>
public static class KeyNames
{
    /// <summary>키 이름. 이름이 없는 값은 숫자</summary>
    public static string Of(int code) => Enum.IsDefined(typeof(Keys), code) ? ((Keys)code).ToString() : code.ToString();

    /// <summary>
    /// 키 이름을 코드로(대소문자 무시, Enter처럼 같은 코드의 다른 이름도 받음). 숫자는 이름이 없는 코드만 받는다.
    /// 한 자리 숫자는 숫자 키(D0∼D9)를 뜻한 실수일 수 있어 받지 않는다
    /// </summary>
    public static bool TryParse(string name, out int code)
    {
        if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out code))
            return code is >= 10 and <= 255 && Of(code) == name;
        if (!Enum.GetNames<Keys>().Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
        code = (int)Enum.Parse<Keys>(name, ignoreCase: true);
        return code is > 0 and <= 255;   // Shift·Control 같은 조합 값과 None은 뺀다
    }
}
