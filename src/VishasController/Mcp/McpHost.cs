using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;
using VishasController.Net;

namespace VishasController.Mcp;

/// <summary>
/// 트레이 앱 안의 MCP 서버(명세 15 §1): 포트 4141, 경로 /mcp, IPv4만. .env의 MCP_TOKEN이 있을 때만 연다.
/// 토큰·IP 주소·요청 본문은 로그와 답에 넣지 않는다. log는 아무 스레드에서나 불린다.
/// </summary>
public sealed class McpHost(PresetTools tools, SpaceTools spaces, ScreenshotTools screenshots, Action<string, LogLevel> log)
{
    const int Port = 4141;
    const string Route = "/mcp";
    const int MinTokenLength = 32;
    const int MaxBodyBytes = 256 * 1024;
    const int MaxConnections = 16;   // 토큰 검사 전에 연결만 많이 여는 것을 막는다
    static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    readonly Dictionary<string, long> _rejected = new();   // 거부 사유 → 마지막으로 로그에 남긴 시각(Environment.TickCount64)
    Task<WebApplication?>? _start;

    /// <summary>토큰이 쓸 수 있으면 백그라운드에서 연다. 열지 못해도 앱은 그대로 쓴다(§1.6, §1.7)</summary>
    public void Start(string token)
    {
        token = token.Trim();
        if (token.Length < MinTokenLength)
        {
            if (token.Length == 0) log("MCP 꺼짐 (토큰 없음)", LogLevel.Info);
            else log($"MCP를 열지 않음: 토큰이 {MinTokenLength}자보다 짧음", LogLevel.Warn);
            return;
        }
        _start = Task.Run(() => OpenAsync(token));
    }

    async Task<WebApplication?> OpenAsync(string token)
    {
        WebApplication? app = null;
        try
        {
            app = Build(token);
            await app.StartAsync().ConfigureAwait(false);
            log($"MCP 열림 (포트 {Port})", LogLevel.Info);
            return app;
        }
        catch (Exception ex)
        {
            // 예외 글자에는 주소가 섞일 수 있어 종류만 남긴다
            var reason = ex.InnerException is AddressInUseException ? $"포트 {Port}를 다른 프로그램이 쓰는 중" : ex.GetType().Name;
            log($"MCP를 열지 못함: {reason}", LogLevel.Warn);
            if (app != null) await app.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    WebApplication Build(string token)
    {
        // 빈 빌더: 환경 변수·appsettings.json을 읽지 않고 기본 로그 출력도 없다
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = MaxBodyBytes;
            o.Limits.MaxConcurrentConnections = MaxConnections;
            o.Listen(IPAddress.Any, Port);
        });
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = StopTimeout);
        builder.Services.AddRouting();
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "vishas-controller", Version = PresetTools.ControllerVersion };
                o.ServerInstructions = PresetTools.Instructions;
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools(tools)
            .WithTools(spaces)
            .WithTools(screenshots);

        var app = builder.Build();
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            if (Check(context, expected) is not { } reject)
            {
                await next(context).ConfigureAwait(false);
                return;
            }
            LogRejected(reject.Reason);
            context.Response.StatusCode = reject.Status;
            if (reject.Status == StatusCodes.Status401Unauthorized) context.Response.Headers.WWWAuthenticate = "Bearer";
        });
        app.MapMcp(Route);
        return app;
    }

    /// <summary>접속 검사(§1.3a, §1.3b, §1.6): 주소 → Origin → 토큰. 통과면 null</summary>
    static (int Status, string Reason)? Check(HttpContext context, byte[] expected)
    {
        if (!IsLocalNetwork(context.Connection.RemoteIpAddress)) return (StatusCodes.Status403Forbidden, "같은 대역이 아닌 주소");
        if (context.Request.Headers.ContainsKey("Origin")) return (StatusCodes.Status403Forbidden, "브라우저에서 온 요청");
        if (!IsTokenValid(context.Request.Headers.Authorization, expected)) return (StatusCodes.Status401Unauthorized, "토큰이 없거나 틀림");
        return null;
    }

    /// <summary>이 PC 자신이거나, 켜져 있는 네트워크 어댑터의 IPv4 주소와 같은 대역인지</summary>
    static bool IsLocalNetwork(IPAddress? remote)
    {
        if (remote == null) return false;
        if (IPAddress.IsLoopback(remote)) return true;
        if (remote.AddressFamily != AddressFamily.InterNetwork) return false;
        var address = ToBits(remote);
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
            .Any(u => ToBits(u.IPv4Mask) is var mask and not 0 && (address & mask) == (ToBits(u.Address) & mask));   // 마스크 0은 모든 주소와 같아지므로 뺀다
    }

    static uint ToBits(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());

    /// <summary>"Authorization: Bearer 토큰" 하나만 받는다. 길이도 드러나지 않게 해시끼리 고정 시간으로 비교한다</summary>
    static bool IsTokenValid(StringValues header, byte[] expected)
    {
        const string scheme = "Bearer ";
        if (header.Count != 1 || header[0] is not { } value || !value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(value[scheme.Length..].Trim())), expected);
    }

    /// <summary>거부한 접속은 사유만, 같은 사유는 1분에 한 번 남긴다(§1.8)</summary>
    void LogRejected(string reason)
    {
        lock (_rejected)
        {
            var now = Environment.TickCount64;
            if (_rejected.TryGetValue(reason, out var last) && now - last < 60_000) return;
            _rejected[reason] = now;
        }
        log($"MCP 접속 거부: {reason}", LogLevel.Warn);
    }

    /// <summary>앱을 끌 때: 여는 중이면 끝나기를 기다린 뒤 멈춘다</summary>
    public async Task StopAsync()
    {
        if (_start == null || await _start.ConfigureAwait(false) is not { } app) return;
        try
        {
            using var cts = new CancellationTokenSource(StopTimeout);
            await app.StopAsync(cts.Token).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception) { /* 앱이 끝나는 중이라 멈추지 못한 연결은 프로세스와 함께 닫힌다 */ }
    }
}
