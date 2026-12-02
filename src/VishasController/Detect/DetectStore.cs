using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenCvSharp;

namespace VishasController.Detect;

/// <summary>
/// detect.json과 기준 이미지(PNG) 읽고 쓰기(명세 08 §4.9).
/// %LOCALAPPDATA%\VishaSTD\controller\detect\&lt;감시 장면 sceneUuid&gt;\detect.json, &lt;묶음 이름&gt;\&lt;항목 이름&gt;.png
/// </summary>
public static class DetectStore
{
    static readonly string Root = Path.Combine(AppSettings.DirPath, "detect");
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    static readonly Regex UuidPattern = new("^[0-9A-Za-z-]{1,64}$");

    /// <summary>폴더 이름으로 쓰는 값이므로 sceneUuid 모양인지 확인한다(경로 탈출 방지)</summary>
    static string? SceneDir(string sceneUuid) =>
        UuidPattern.IsMatch(sceneUuid ?? "") ? Path.Combine(Root, sceneUuid!) : null;

    /// <summary>설정을 읽는다. 파일이 없으면 빈 설정, 깨졌거나 sceneUuid가 이상하면 null</summary>
    public static DetectConfig? Load(string sceneUuid)
    {
        var dir = SceneDir(sceneUuid);
        if (dir == null) return null;
        var file = Path.Combine(dir, "detect.json");
        if (!File.Exists(file)) return new DetectConfig();
        try
        {
            var cfg = JsonSerializer.Deserialize<DetectConfig>(File.ReadAllText(file), Json);
            if (cfg == null) return null;
            cfg.Sanitize();
            return cfg;
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// 설정을 쓴다. 이름이 겹치면 _1, _2…를 붙여(§4.4) 고친 설정을 그대로 돌려준다(config도 바뀐다).
    /// 쓰지 못하면 예외(IOException 등)
    /// </summary>
    public static DetectConfig Save(string sceneUuid, DetectConfig config)
    {
        var dir = SceneDir(sceneUuid) ?? throw new ArgumentException("sceneUuid 형식이 아님", nameof(sceneUuid));
        config.Sanitize();
        config.DedupeNames();
        Directory.CreateDirectory(dir);
        WriteAtomic(Path.Combine(dir, "detect.json"), System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config, Json)));
        return config;
    }

    /// <summary>같은 폴더의 임시 파일에 쓴 뒤 바꿔 넣는다(쓰는 중 종료돼도 이전 파일이 남음, §4.5a). 실패하면 임시 파일을 지운다</summary>
    static void WriteAtomic(string path, byte[] bytes)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { /* 정리 실패는 원래 예외를 우선 */ } catch (UnauthorizedAccessException) { /* 위와 같음 */ }
            throw;
        }
    }

    /// <summary>실제 경로가 장면 폴더 아래인지 확인한다(§4.5 이중 방어)</summary>
    static bool IsInsideScene(string sceneDir, string path)
    {
        var root = Path.GetFullPath(sceneDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return full.Length > root.Length && full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>기준 이미지 파일 경로. 이름이 규칙에 맞지 않거나 장면 폴더 밖이면 null</summary>
    static string? ImagePath(string sceneUuid, string group, string item)
    {
        var dir = SceneDir(sceneUuid);
        if (dir == null || !DetectConfig.IsValidName(group) || !DetectConfig.IsValidName(item)) return null;
        var path = Path.Combine(dir, group, item + ".png");
        return IsInsideScene(dir, path) ? path : null;
    }

    /// <summary>기준 이미지를 읽는다. 파일이 없거나 읽지 못하면 null</summary>
    public static Mat? ReadImage(string sceneUuid, string group, string item)
    {
        var path = ImagePath(sceneUuid, group, item);
        if (path == null || !File.Exists(path)) return null;
        try { return DetectEngine.Decode(File.ReadAllBytes(path)); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>묶음의 모든 항목 기준 이미지를 항목 순서대로 읽는다. 하나라도 없으면 null(§5.8). 쓴 뒤 Dispose는 호출한 쪽이 한다</summary>
    public static Mat[]? ReadGroupImages(string sceneUuid, DetectGroup group)
    {
        var list = new List<Mat>();
        foreach (var item in group.Items)
        {
            var m = ReadImage(sceneUuid, group.Name, item.Name);
            if (m == null) { foreach (var x in list) x.Dispose(); return null; }
            list.Add(m);
        }
        return list.ToArray();
    }

    /// <summary>기준 이미지를 PNG로 쓴다. 쓰지 못하면 예외</summary>
    public static void WriteImage(string sceneUuid, string group, string item, Mat image)
    {
        var path = ImagePath(sceneUuid, group, item) ?? throw new ArgumentException("이름이 규칙에 맞지 않음");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Cv2.ImEncode(".png", image, out var bytes);
        WriteAtomic(path, bytes);
    }

    /// <summary>묶음 이름을 바꿀 때 폴더 이름을 따라 바꾼다(§4.9). 옮길 폴더가 없으면 아무것도 하지 않는다</summary>
    public static void RenameGroup(string sceneUuid, string oldName, string newName)
    {
        var dir = SceneDir(sceneUuid);
        if (dir == null || !DetectConfig.IsValidName(oldName) || !DetectConfig.IsValidName(newName)) return;
        var from = Path.Combine(dir, oldName);
        var to = Path.Combine(dir, newName);
        if (!IsInsideScene(dir, from) || !IsInsideScene(dir, to)) return;
        if (!string.Equals(from, to, StringComparison.Ordinal) && Directory.Exists(from) && !Directory.Exists(to))
            Directory.Move(from, to);
    }

    /// <summary>항목 이름을 바꿀 때 기준 이미지 파일 이름을 따라 바꾼다(§4.9)</summary>
    public static void RenameItem(string sceneUuid, string group, string oldName, string newName)
    {
        var from = ImagePath(sceneUuid, group, oldName);
        var to = ImagePath(sceneUuid, group, newName);
        if (from == null || to == null) return;
        if (!string.Equals(from, to, StringComparison.Ordinal) && File.Exists(from) && !File.Exists(to))
            File.Move(from, to);
    }

    /// <summary>묶음을 지울 때 기준 이미지 폴더도 지운다</summary>
    public static void DeleteGroup(string sceneUuid, string group)
    {
        var dir = SceneDir(sceneUuid);
        if (dir == null || !DetectConfig.IsValidName(group)) return;
        var path = Path.Combine(dir, group);
        if (!IsInsideScene(dir, path)) return;
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    /// <summary>항목을 지울 때 기준 이미지도 지운다</summary>
    public static void DeleteItem(string sceneUuid, string group, string item)
    {
        var path = ImagePath(sceneUuid, group, item);
        if (path != null && File.Exists(path)) File.Delete(path);
    }
}
