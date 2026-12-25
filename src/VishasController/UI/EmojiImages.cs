using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using VishasController.Net;

namespace VishasController.UI;

/// <summary>
/// 채팅 이모지 그림의 받기·저장·메모리 보관(명세 04 §1.6a∼§1.6d). 채팅에 실린 URL과 받은 그림은 믿지 않는 입력이다.
/// 상태는 UI 스레드에서만 만지고, 파일 읽기·쓰기·받기·그림 풀기만 백그라운드에서 한다.
/// </summary>
sealed class EmojiImages : IDisposable
{
    const int MaxBytes = 1024 * 1024;
    const int MaxSide = 1024;
    const int MaxMemory = 300;
    const int MaxRunning = 4;
    const int MaxWaiting = 100;
    const int MaxLoggedHosts = 20;
    const int MaxFailed = 1000;
    const long MaxDiskBytes = 100L * 1024 * 1024;
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    static readonly string Dir = Path.Combine(AppSettings.DirPath, "emoji");
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    // 앞이 가장 최근에 쓴 것
    readonly LinkedList<(string Url, Bitmap Image)> _recent = new();
    readonly Dictionary<string, LinkedListNode<(string Url, Bitmap Image)>> _memory = new();
    readonly Queue<(string Url, Uri Uri, int Height)> _waiting = new();
    readonly HashSet<string> _pending = new();
    readonly HashSet<string> _failed = new();   // 앱을 다시 켤 때까지 다시 받지 않는다
    readonly HashSet<string> _blockedHosts = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource _cts = new();
    int _running;
    bool _longUrlLogged;
    bool _disposed;

    /// <summary>그림이 준비됨(URL). UI 스레드</summary>
    public event Action<string>? Loaded;

    /// <summary>허용하지 않는 URL이라 받지 않음(호스트 이름, 호스트마다 한 번). UI 스레드</summary>
    public event Action<string>? HostBlocked;

    public EmojiImages() => _ = Task.Run(Trim);

    /// <summary>준비된 그림. 없으면 null이고 불러오기를 걸어 둔다. 돌려준 그림은 지금 그리는 동안만 쓴다</summary>
    public Image? Get(string url, int height)
    {
        if (_disposed) return null;
        // 너무 긴 URL은 보관하지 않는다. 그릴 때마다 해석하지 않도록 로그도 처음 한 번만 본다
        if (url.Length > MessageParser.UrlMaxLength)
        {
            if (!_longUrlLogged)
            {
                _longUrlLogged = true;
                ReportBlocked(url);
            }
            return null;
        }
        if (_memory.TryGetValue(url, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Image;
        }
        if (_pending.Contains(url) || _failed.Contains(url)) return null;
        // 실패 목록이 차면 비우지 않고(다시 요청하게 됨) 새로 불러오기를 멈춘다. 앱을 다시 켜면 풀린다
        if (_failed.Count >= MaxFailed) return null;
        if (!MessageParser.TryParseEmojiUrl(url, out var uri))
        {
            _failed.Add(url);
            ReportBlocked(url);
            return null;
        }
        if (_running >= MaxRunning && _waiting.Count >= MaxWaiting) return null;   // 다음에 그릴 때 다시 건다
        _pending.Add(url);
        _waiting.Enqueue((url, uri, height));
        StartNext();
        return null;
    }

    void ReportBlocked(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0
            && _blockedHosts.Count < MaxLoggedHosts && _blockedHosts.Add(u.Host))
            HostBlocked?.Invoke(u.Host);
    }

    void StartNext()
    {
        while (_running < MaxRunning && _waiting.Count > 0)
        {
            _running++;
            var (url, uri, height) = _waiting.Dequeue();
            Run(url, uri, height);
        }
    }

    async void Run(string url, Uri uri, int height)
    {
        var token = _cts.Token;
        Bitmap? image = null;
        try { image = await Task.Run(() => LoadAsync(uri, height, token)); }
        catch (Exception) { /* 받기·그림 풀기 실패는 글자로 둔다 */ }

        if (_disposed)
        {
            image?.Dispose();
            return;
        }
        _running--;
        _pending.Remove(url);
        if (image == null) _failed.Add(url);
        else
        {
            _memory[url] = _recent.AddFirst((url, image));
            while (_recent.Count > MaxMemory)
            {
                var (oldUrl, oldImage) = _recent.Last!.Value;
                _recent.RemoveLast();
                _memory.Remove(oldUrl);
                oldImage.Dispose();
            }
            Loaded?.Invoke(url);
        }
        StartNext();
    }

    static async Task<Bitmap?> LoadAsync(Uri uri, int height, CancellationToken token)
    {
        // 코드나 URL 글자는 경로에 쓰지 않는다
        var path = Path.Combine(Dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri))));
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length <= MaxBytes)
            {
                var saved = Decode(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false), height);
                if (saved != null)
                {
                    try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }   // 오래 안 쓴 것을 가리는 기준
                    catch (Exception) { /* 시각을 못 바꿔도 그림은 보인다 */ }
                    return saved;
                }
            }
        }
        catch (Exception) when (!token.IsCancellationRequested) { /* 저장한 것이 깨졌거나 못 읽으면 다시 받는다 */ }

        var bytes = await DownloadAsync(uri, token).ConfigureAwait(false);
        if (bytes == null) return null;
        var image = Decode(bytes, height);
        if (image == null) return null;
        try
        {
            Directory.CreateDirectory(Dir);
            var temp = path + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception) { /* 저장에 실패해도 그림은 보인다 */ }
        return image;
    }

    static async Task<byte[]?> DownloadAsync(Uri uri, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(Timeout);
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        // 리다이렉트(3xx)도 실패로 본다
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes) return null;
        using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        var data = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cts.Token).ConfigureAwait(false)) > 0)
        {
            if (data.Length + read > MaxBytes) return null;
            data.Write(chunk, 0, read);
        }
        return data.ToArray();
    }

    /// <summary>머리 부분의 형식·크기를 먼저 확인하고 줄 높이로 줄인 그림을 만든다. 움직이는 그림은 첫 장면만</summary>
    static Bitmap? Decode(byte[] bytes, int height)
    {
        if (!HasAllowedSize(bytes)) return null;
        using var stream = new MemoryStream(bytes);
        // 내용 검증을 끄면 다 풀기 전에 돌아와, 아래 크기 확인이 두 번째 방어가 된다. 푸는 오류는 그릴 때 난다
        using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
        if (source.Width > MaxSide || source.Height > MaxSide) return null;
        // 가로로 아주 긴 그림은 높이의 4배 폭 안에 맞춘다
        var scale = Math.Min((double)height / source.Height, height * 4.0 / source.Width);
        var image = new Bitmap(Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)), PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(image);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, image.Width, image.Height));
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>PNG·JPEG·GIF이고 머리 부분의 가로·세로가 1∼MaxSide인지</summary>
    static bool HasAllowedSize(ReadOnlySpan<byte> b)
    {
        static bool Ok(int w, int h) => w is > 0 and <= MaxSide && h is > 0 and <= MaxSide;

        if (b.Length >= 24 && b[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return b.Slice(12, 4).SequenceEqual("IHDR"u8)
                && Ok(BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));

        if (b.Length >= 13 && (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)))
        {
            if (!Ok(BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), BinaryPrimitives.ReadUInt16LittleEndian(b[8..]))) return false;
            // 첫 장면이 화면 크기보다 클 수 있어 그 크기도 본다
            int i = 13 + ((b[10] & 0x80) != 0 ? 3 << ((b[10] & 7) + 1) : 0);
            while (i + 1 < b.Length && b[i] == 0x21)   // 확장 블록은 건너뛴다
            {
                i += 2;
                while (i < b.Length && b[i] != 0) i += b[i] + 1;
                i++;
            }
            return i + 9 <= b.Length && b[i] == 0x2C
                && Ok(BinaryPrimitives.ReadUInt16LittleEndian(b[(i + 5)..]), BinaryPrimitives.ReadUInt16LittleEndian(b[(i + 7)..]));
        }

        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 <= b.Length && b[i] == 0xFF)
            {
                byte marker = b[i + 1];
                if (marker == 0xFF) { i++; continue; }   // 채움 바이트
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)   // SOF
                    return Ok(BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]));
                // 길이가 없는 표식(과 스캔 시작)을 길이 있는 조각으로 읽으면 가짜 SOF를 볼 수 있다
                if (marker is 0x00 or 0x01 or (>= 0xD0 and <= 0xDA)) return false;
                i += 2 + BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..]);
            }
        }
        return false;
    }

    // 저장 합계가 넘으면 오래 안 쓴 것부터 지운다. 이 클래스가 만든 이름(SHA-256, .tmp)만 지운다
    static void Trim()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            long total = 0;
            var files = new DirectoryInfo(Dir).GetFiles()
                .Where(f => Path.GetFileNameWithoutExtension(f.Name) is { Length: 64 } n && n.All(char.IsAsciiHexDigit)
                    && f.Extension is "" or ".tmp")
                .OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var file in files)
            {
                total += file.Length;
                if (total <= MaxDiskBytes) continue;
                try { file.Delete(); }
                catch (Exception) { /* 지우지 못하는 파일은 두고 나머지를 계속 정리한다 */ }
            }
        }
        catch (Exception) { /* 정리를 못 해도 동작에는 지장 없다. 다음에 켤 때 다시 */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();   // 진행 중인 작업이 토큰을 쓰므로 Dispose는 하지 않는다
        foreach (var (_, image) in _recent) image.Dispose();
        _recent.Clear();
        _memory.Clear();
        _waiting.Clear();
    }
}
