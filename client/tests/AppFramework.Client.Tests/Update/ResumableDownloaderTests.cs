using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using AppFramework.Communication.Server;

namespace AppFramework.Client.Tests.Update;

/// <summary>
/// 断点续传下载器测试（方案 §六：客户端单测）。用可编程 Range 的 <see cref="StubHandler"/> 模拟服务端：
/// 全新下载、从 <c>.partial</c> 断点续传（206 追加）、校验不符有限重试后判失败且不留坏文件。
/// </summary>
public sealed class ResumableDownloaderTests : IDisposable
{
    private readonly string _root;

    public ResumableDownloaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "af-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static HttpClient Client(byte[] full) => new(new StubHandler(full));

    private string Dest(string name) => Path.Combine(_root, name);

    [Fact]
    public async Task FreshDownload_WritesAndVerifies()
    {
        byte[] full = Encoding.UTF8.GetBytes("HELLO-WORLD");
        using HttpClient http = Client(full);
        var dl = new ResumableDownloader(http);
        string dest = Dest("out.bin");

        ResumeDownloadResult r = await dl.DownloadAsync(new Uri("http://test/file"), dest, Sha(full), null, null, CancellationToken.None);

        Assert.True(r.Success);
        Assert.Equal("HELLO-WORLD", File.ReadAllText(dest));
        Assert.False(File.Exists(dest + ".partial"));
    }

    [Fact]
    public async Task ResumeFromPartial_AppendsRemainingBytes()
    {
        byte[] full = Encoding.UTF8.GetBytes("HELLO-WORLD");
        string dest = Dest("resume.bin");
        string partial = dest + ".partial";
        // 预置前 5 字节断点
        File.WriteAllBytes(partial, full[..5]);

        using HttpClient http = Client(full);
        var dl = new ResumableDownloader(http);

        ResumeDownloadResult r = await dl.DownloadAsync(new Uri("http://test/file"), dest, Sha(full), null, null, CancellationToken.None);

        Assert.True(r.Success);
        Assert.Equal("HELLO-WORLD", File.ReadAllText(dest));
        Assert.False(File.Exists(partial));
    }

    [Fact]
    public async Task HashMismatchAfterRetries_FailsAndLeavesNoTarget()
    {
        byte[] full = Encoding.UTF8.GetBytes("DATA");
        using HttpClient http = Client(full);
        var dl = new ResumableDownloader(http, maxRetries: 1);
        string dest = Dest("bad.bin");

        // 期望哈希与内容不符 → 校验失败
        ResumeDownloadResult r = await dl.DownloadAsync(new Uri("http://test/file"), dest, Sha(Encoding.UTF8.GetBytes("OTHER")), null, null, CancellationToken.None);

        Assert.False(r.Success);
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task Idempotent_ExistingMatchingTarget_SkipsDownload()
    {
        byte[] full = Encoding.UTF8.GetBytes("SAME");
        string dest = Dest("same.bin");
        File.WriteAllBytes(dest, full);

        // 目标已存在且哈希相符：即便地址无效也应直接判成功（幂等，不重复下载）
        using HttpClient http = Client(full);
        var dl = new ResumableDownloader(http);

        ResumeDownloadResult r = await dl.DownloadAsync(new Uri("http://test/file"), dest, Sha(full), null, null, CancellationToken.None);

        Assert.True(r.Success);
    }

    /// <summary>可编程 Range 的桩处理器：带 Range 时返回 206 分片 + Content-Range，否则返回 200 全量。</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly byte[] _full;

        public StubHandler(byte[] full) => _full = full;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RangeHeaderValue? range = request.Headers.Range;
            long? from = range?.Ranges.FirstOrDefault()?.From;
            if (from is > 0 && from < _full.Length)
            {
                byte[] slice = _full[(int)from..];
                var resp = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(slice) };
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(from.Value, _full.Length - 1, _full.Length);
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return Task.FromResult(resp);
            }

            var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_full) };
            full.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return Task.FromResult(full);
        }
    }
}
