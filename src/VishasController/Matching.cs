namespace VishasController;

/// <summary>저장값이 Vishamos에서 받은 목록에 없는지 보는 판단과 화면 글자(명세 12 §7.2·§7.3)</summary>
public static class Matching
{
    /// <summary>"연결 끊김"·"연결 안 됨"은 Vishamos 접속 상태에 쓰므로 다른 말을 쓴다(명세 12 §7.2)</summary>
    public const string Mark = "(매칭 안 됨)";

    /// <summary>목록을 받았고(빈 목록 포함) 저장값이 그 안에 없으면 참. 목록이 없으면(null) 판단하지 않고, 빈 저장값은 고르지 않은 것이라 거짓</summary>
    public static bool Unmatched(IEnumerable<string>? received, string? id) =>
        received != null && !string.IsNullOrEmpty(id) && !received.Contains(id);

    /// <summary>화면에만 쓰는 글자. 저장값에는 넣지 않는다</summary>
    public static string Label(string text, bool unmatched) => unmatched ? $"{text} {Mark}" : text;
}
