using ModelContextProtocol;

namespace VishasController.Mcp;

/// <summary>웹 서버 스레드에서 불린 MCP 도구의 일을 UI 스레드에서 실행한다. await 뒤에도 UI 스레드에서 이어진다</summary>
static class UiThread
{
    /// <summary>요청이 취소되면 기다리기를 그만둔다. McpException이 아닌 예외는 경로가 섞일 수 있어 종류만 알린다</summary>
    public static Task<T> RunAsync<T>(SynchronizationContext ui, Func<Task<T>> work, CancellationToken ct)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(async _ =>
        {
            if (ct.IsCancellationRequested) return;   // 기다리는 쪽은 WaitAsync가 끝낸다
            try { done.TrySetResult(await work()); }
            catch (McpException e) { done.TrySetException(e); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { done.TrySetCanceled(ct); }
            catch (Exception e) { done.TrySetException(new McpException($"컨트롤러 안에서 오류가 났습니다 ({e.GetType().Name})")); }
        }, null);
        return done.Task.WaitAsync(ct);
    }
}
