using OpenCvSharp;

namespace VishasController.Detect;

/// <summary>점수 계산(명세 08 §5.3). 묶음 하나의 항목별 점수를 구한다.</summary>
public static class DetectEngine
{
    /// <summary>장면을 JPG로 받는다(명세 08 §5.2). 실패는 예외. 설정 창·감지 실행·MCP 스크린샷(명세 15 §5.1a)이 함께 쓴다.
    /// width를 넣으면 비율을 지켜 그 가로로 받고, 없으면 원래 크기</summary>
    public static async Task<byte[]> CaptureAsync(Net.ObsConnection obs, string sceneUuid, CancellationToken ct,
        int quality = 90, int? width = null, TimeSpan? timeout = null)
    {
        var req = new System.Text.Json.Nodes.JsonObject { ["sourceUuid"] = sceneUuid, ["imageFormat"] = "jpg", ["imageCompressionQuality"] = quality };
        if (width is { } w) req["imageWidth"] = w;
        var d = await obs.RequestAsync("GetSourceScreenshot", req, ct, timeout);
        var data = d.ValueKind == System.Text.Json.JsonValueKind.Object && d.TryGetProperty("imageData", out var v)
            && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        var comma = data?.IndexOf(',') ?? -1;
        if (data == null || comma < 0) throw new InvalidDataException("imageData 없음");
        return Convert.FromBase64String(data[(comma + 1)..]);
    }

    /// <summary>JPG/PNG 바이트를 BGR 이미지로 읽는다. 읽지 못하면 null</summary>
    public static Mat? Decode(byte[] bytes)
    {
        try
        {
            var m = Cv2.ImDecode(bytes, ImreadModes.Color);
            if (m.Empty()) { m.Dispose(); return null; }
            return m;
        }
        catch (OpenCVException) { return null; }
    }

    /// <summary>
    /// frame(감시 장면 캡처)에서 항목마다 영역을 잘라 기준 이미지와 비교한 점수. 항목 순서와 같다.
    /// 영역이 없거나 캔버스 밖이거나 기준 이미지 크기가 영역과 다르면 null(그 묶음을 뺀다, §5.8).
    /// </summary>
    public static double[]? Score(Mat frame, DetectGroup group, IReadOnlyList<Mat> templates)
    {
        if (group.Items.Count == 0 || templates.Count != group.Items.Count) return null;
        var scores = new double[group.Items.Count];
        for (int i = 0; i < scores.Length; i++)
        {
            var r = group.RegionOf(i);
            if (r == null) return null;
            if (r[0] < 0 || r[1] < 0 || (long)r[0] + r[2] > frame.Width || (long)r[1] + r[3] > frame.Height) return null;
            var t = templates[i];
            if (t.Width != r[2] || t.Height != r[3] || t.Type() != frame.Type()) return null;
            using var region = new Mat(frame, new Rect(r[0], r[1], r[2], r[3]));
            scores[i] = ImageCompare.Similarity(region, t);
        }
        return scores;
    }
}

/// <summary>
/// 묶음 하나의 프레임별 판정 상태(명세 08 §5.4). 프레임마다 Feed로 점수를 넣는다.
/// ① 1등이 최소 점수 미만이면 후보는 "없음" ② 1등과 2등 차이가 최소 차이 미만이면 그 프레임은 판정하지 않음(연속 횟수 유지)
/// ③ 같은 후보("없음" 포함)가 연속 프레임 수만큼 이어지면 확정.
/// </summary>
public sealed class GroupJudge
{
    readonly DetectGroup _group;
    int _candidate = int.MinValue;   // -1 = 없음, 0 이상 = 항목 번호, MinValue = 아직 없음
    int _count;

    public GroupJudge(DetectGroup group) => _group = group;

    /// <summary>확정된 적이 있는가</summary>
    public bool HasConfirmed { get; private set; }
    /// <summary>확정된 항목 번호. 선택 없음이면 null</summary>
    public int? Confirmed { get; private set; }
    /// <summary>가장 최근 프레임의 1등 항목 번호(강조용). 점수가 모두 낮거나 판정 못 했으면 null</summary>
    public int? Leader { get; private set; }

    /// <summary>점수를 넣는다. 확정 값이 처음 정해지거나 바뀌면 true</summary>
    public bool Feed(double[] scores)
    {
        Leader = null;
        if (scores.Length == 0) return false;

        int best = 0, second = -1;
        for (int i = 1; i < scores.Length; i++)
        {
            if (scores[i] > scores[best]) { second = best; best = i; }
            else if (second < 0 || scores[i] > scores[second]) second = i;
        }

        int candidate;
        if (scores[best] < _group.MinScore) candidate = -1;
        else
        {
            // 항목이 하나뿐이면 비교할 2등이 없으므로 차이를 보지 않는다
            if (second >= 0 && scores[best] - scores[second] < _group.MinMargin) return false;
            candidate = best;
            Leader = best;
        }

        _count = candidate == _candidate ? _count + 1 : 1;
        _candidate = candidate;
        if (_count < _group.ConfirmFrames) return false;

        int? value = candidate < 0 ? null : candidate;
        if (HasConfirmed && Confirmed == value) return false;
        HasConfirmed = true;
        Confirmed = value;
        return true;
    }

    /// <summary>감지를 멈추거나 설정이 바뀔 때 상태를 비운다</summary>
    public void Reset()
    {
        _candidate = int.MinValue;
        _count = 0;
        HasConfirmed = false;
        Confirmed = null;
        Leader = null;
    }
}
