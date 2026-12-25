using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VishasController.Detect;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>
/// AI가 부르는 방송 화면 스크린샷 도구(명세 15 §5.1∼§5.2c, §2.10). 웹 서버 스레드에서 불리고, 프리셋의 장면을 읽을 때만 UI 스레드를 쓴다.
/// 저장 폴더 경로는 답·로그·예외 글자에 넣지 않는다(네트워크 경로에 PC 이름·주소가 들어감).
/// </summary>
/// <param name="ui">UI 스레드</param>
/// <param name="obs">OBS 직접 연결</param>
/// <param name="presets">설정의 프리셋 목록 그대로. UI 스레드에서만 읽는다</param>
/// <param name="folder">설정의 스크린샷 폴더. ""은 정하지 않음</param>
/// <param name="log">로그 탭에 한 줄. 아무 스레드에서나 부를 수 있어야 한다</param>
[McpServerToolType]
public sealed class ScreenshotTools(SynchronizationContext ui, ObsConnection obs, List<PresetSetting> presets, Func<string> folder, Action<string, LogLevel> log)
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    const int MaxSameSecond = 100;

    readonly SemaphoreSlim _one = new(1, 1);   // 한 번에 하나씩 찍는다(§5.1b)
    Task<string>? _write;   // 마지막 파일 쓰기. 응답 없는 네트워크 폴더에 쓰기가 쌓이지 않게 끝나기 전에는 다시 쓰지 않는다

    [McpServerTool(Name = "take_screenshot", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("OBS의 지금 방송 장면을 찍는다. preset을 넣으면 그 프리셋에 정해 둔 OBS 장면을 찍는다(배경이 안 나오는 장면이 방송 중일 때). 방송 화면은 바뀌지 않고 송출 중에도 된다. save를 생략하거나 false면 그림을 답으로 바로 보여 주고 파일은 만들지 않는다. "
        + "true면 사용자가 정한 스크린샷 폴더에 원래 크기로 저장하고 파일 이름만 답한다(폴더 경로는 알려 주지 않음). 사용자가 남기거나 저장하라고 할 때만 true를 쓴다.")]
    public async Task<ContentBlock> TakeScreenshot([Description("true면 폴더에 저장")] bool save = false,
        [Description("장면을 찍을 프리셋 이름(list_presets의 name). 생략하면 지금 방송 장면")] string? preset = null, CancellationToken ct = default)
    {
        var scene = preset == null ? null : await SceneOfAsync(preset, ct).ConfigureAwait(false);
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!save) return ImageContentBlock.FromBytes(await CaptureAsync(scene, 80, 1280, ct).ConfigureAwait(false), "image/jpeg");
            try
            {
                var name = await SaveAsync(scene, ct).ConfigureAwait(false);
                log($"스크린샷 저장: {name}", LogLevel.Info);
                return new TextContentBlock { Text = JsonSerializer.Serialize(new { saved = name }) };
            }
            catch (McpException e)
            {
                log($"스크린샷 저장 실패: {e.Message}", LogLevel.Warn);
                throw;
            }
        }
        finally { _one.Release(); }
    }

    /// <summary>프리셋에 정해 둔 장면의 sceneUuid(§2.10). 실패는 McpException</summary>
    Task<string> SceneOfAsync(string name, CancellationToken ct) => UiThread.RunAsync(ui, () =>
    {
        var found = presets.Where(p => p.Name == name).ToList();
        if (found.Count == 0) throw new McpException("그 이름의 프리셋이 없습니다");
        if (found.Count > 1) throw new McpException("이름이 같은 프리셋이 둘 이상이라 고를 수 없습니다. 사용자가 이름을 바꿔야 합니다");
        if (found[0].SceneUuid == "") throw new McpException("그 프리셋에는 OBS 장면이 없습니다");
        return Task.FromResult(found[0].SceneUuid);
    }, ct);

    /// <summary>scene(null은 지금 방송 장면)의 JPG. 실패는 McpException</summary>
    async Task<byte[]> CaptureAsync(string? scene, int quality, int? width, CancellationToken ct)
    {
        try
        {
            // 요청 취소가 OBS 연결을 끊지 않게 OBS 쪽에는 취소를 넘기지 않고 기다리기만 그만둔다
            return await RequestAsync().WaitAsync(Timeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (McpException) { throw; }
        catch (TimeoutException) { throw new McpException("OBS가 10초 안에 답하지 않았습니다"); }
        catch (ObsRequestException e) { throw new McpException($"OBS가 그림을 주지 않았습니다 ({e.Message})"); }
        catch (InvalidOperationException) when (!obs.IsConnected) { throw new McpException("OBS에 연결돼 있지 않습니다"); }
        catch (Exception e) { throw new McpException($"그림을 받지 못했습니다 ({e.GetType().Name})"); }

        async Task<byte[]> RequestAsync()
        {
            var uuid = scene;
            if (uuid == null)
            {
                var program = await obs.RequestAsync("GetCurrentProgramScene", null, CancellationToken.None, Timeout).ConfigureAwait(false);
                uuid = MessageParser.GetString(program, "sceneUuid");
                if (uuid == "") uuid = MessageParser.GetString(program, "currentProgramSceneUuid");   // 옛 obs-websocket
                if (uuid == "") throw new InvalidDataException("sceneUuid 없음");
            }
            else
            {
                var (scenes, _) = await obs.GetSceneListAsync(CancellationToken.None).ConfigureAwait(false);
                if (!scenes.Any(s => s.Uuid == uuid)) throw new McpException("그 프리셋의 장면이 OBS에 없습니다");
            }
            return await DetectEngine.CaptureAsync(obs, uuid, CancellationToken.None, quality, width, Timeout).ConfigureAwait(false);
        }
    }

    /// <summary>원래 크기로 찍어 폴더에 저장하고 파일 이름을 돌려준다(§5.2b, §5.2c). 실패는 McpException</summary>
    async Task<string> SaveAsync(string? scene, CancellationToken ct)
    {
        var dir = folder();
        if (dir == "") throw new McpException("스크린샷 폴더를 정하지 않았습니다. 사용자가 컨트롤러 OBS 탭의 ⚙ 연결 설정에서 정해야 합니다");
        if (_write is { IsCompleted: false }) throw new McpException("앞의 저장이 아직 끝나지 않았습니다");
        var bytes = await CaptureAsync(scene, 90, null, ct).ConfigureAwait(false);
        var at = DateTime.Now;
        var giveUp = new CancellationTokenSource();
        var token = giveUp.Token;
        _write = Task.Run(() => Write(dir, at, bytes, token));
        try { return await _write.WaitAsync(Timeout, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { giveUp.Cancel(); throw; }
        catch (TimeoutException)
        {
            giveUp.Cancel();   // 아직 파일을 만들기 전이면 만들지 않는다
            throw new McpException("10초 안에 저장이 끝나지 않았습니다(이미 쓰기 시작했으면 나중에 파일이 생길 수 있음)");
        }
        catch (McpException) { throw; }
        catch (Exception e) { throw new McpException($"스크린샷 폴더에 쓸 수 없습니다 ({e.GetType().Name})"); }   // 예외 글자에는 경로가 들어간다
    }

    /// <summary>UI 스레드가 아닌 곳에서 부른다. 있는 파일은 덮어쓰지 않고 _2, _3…을 붙인다. 폴더는 만들지 않는다</summary>
    static string Write(string dir, DateTime at, byte[] bytes, CancellationToken giveUp)
    {
        if (!Directory.Exists(dir)) throw new McpException("스크린샷 폴더가 없거나 열 수 없습니다");
        var stamp = at.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        for (var n = 1; n <= MaxSameSecond; n++)
        {
            var name = n == 1 ? $"{stamp}.jpg" : $"{stamp}_{n}.jpg";
            var path = Path.Combine(dir, name);
            giveUp.ThrowIfCancellationRequested();
            FileStream file;
            try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(path)) { continue; }
            try
            {
                using (file) file.Write(bytes);
            }
            catch
            {
                try { File.Delete(path); } catch (Exception) { /* 방금 만든 덜 쓴 파일을 지우지 못하면 남는다 */ }
                throw;
            }
            return name;
        }
        throw new McpException("같은 시각의 파일이 너무 많습니다");
    }
}
