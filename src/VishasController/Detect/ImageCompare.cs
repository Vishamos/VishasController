using OpenCvSharp;

namespace VishasController.Detect;

/// <summary>이미지 비교(명세 08 §1.4, §5.3). OBS·화면 코드와 분리해 둔다.</summary>
public static class ImageCompare
{
    /// <summary>
    /// 영역(region)과 기준 이미지(template)의 유사도 0∼1: 정규화 상관 최대값과 그 자리의 색 유사도 중 작은 값.
    /// 기준 이미지가 단색이면 상관이 정의되지 않으므로 차이 제곱합 기준(색 유사도만)으로 본다.
    /// 시험 프로그램 ImageCompare.Similarity에서 옮김.
    /// </summary>
    public static double Similarity(Mat region, Mat template)
    {
        using var res = new Mat();
        Cv2.MeanStdDev(template, out _, out var sd);
        bool flat = sd.Val0 < 2 && sd.Val1 < 2 && sd.Val2 < 2;

        OpenCvSharp.Point loc;
        double corr;
        if (flat)
        {
            Cv2.MatchTemplate(region, template, res, TemplateMatchModes.SqDiff);
            Cv2.MinMaxLoc(res, out _, out _, out loc, out _);
            corr = 1;
        }
        else
        {
            Cv2.MatchTemplate(region, template, res, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(res, out _, out double max, out _, out loc);
            corr = double.IsFinite(max) ? Math.Max(0, max) : 0;
        }

        using var patch = new Mat(region, new Rect(loc.X, loc.Y, template.Width, template.Height));
        return Math.Min(corr, ColorSimilarity(patch, template));
    }

    /// <summary>1 - (픽셀 RMS 차이 / 255). 같은 크기 이미지 전용</summary>
    static double ColorSimilarity(Mat a, Mat b)
    {
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        using var f = new Mat();
        diff.ConvertTo(f, MatType.CV_32F);
        using var sq = f.Mul(f).ToMat();
        var mean = Cv2.Mean(sq);
        double rms = Math.Sqrt((mean.Val0 + mean.Val1 + mean.Val2) / 3);
        return 1 - rms / 255;
    }
}
