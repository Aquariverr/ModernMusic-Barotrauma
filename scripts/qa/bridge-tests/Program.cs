using System.Diagnostics;
using SkiaSharp;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using ModernMusic.Bridge;
using NAudio.Wave;

internal static class BridgeTests
{
    private const string Cookie = "MUSIC_U=synthetic-session-only";
    private const string AvatarUrl = "https://p1.music.126.net/profile.png";
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
    private static void Reject(Action call, string code)
    {
        try { call(); } catch (Fault e) when (e.Message == code) { return; }
        throw new InvalidOperationException("Expected " + code);
    }
    private static byte[] Image(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Green);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
    private sealed class Platform : HttpMessageHandler
    {
        internal int Validations;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            HttpResponseMessage Json(string data) => new(HttpStatusCode.OK) { Content = new StringContent(data) };
            if (uri.Host == "music.163.com") {
                switch (uri.AbsolutePath) {
                    case "/weapi/w/nuser/account/get":
                        Check(request.Headers.GetValues("Cookie").Single() == Cookie, "Wrong validation identity");
                        Validations++;
                        return Task.FromResult(Json("""{"code":200,"account":{"id":42},"profile":{"userId":42,"nickname":"fixture","avatarUrl":"https://p1.music.126.net/profile.png"}}"""));
                    case "/weapi/sms/captcha/sent": return Task.FromResult(Json("""{"code":200,"data":true}"""));
                    case "/weapi/login/cellphone":
                        var login = Json("""{"code":200}""");
                        login.Headers.Add("Set-Cookie", Cookie + "; Path=/; Secure; HttpOnly");
                        return Task.FromResult(login);
                    case "/api/login/qrcode/unikey": return Task.FromResult(Json("""{"code":200,"unikey":"fixture-12345"}"""));
                    case "/api/login/qrcode/client/login":
                        var response = Json("""{"code":803}""");
                        response.Headers.Add("Set-Cookie", Cookie + "; Path=/; Secure; HttpOnly");
                        return Task.FromResult(response);
                }
            }
            if (uri.Host == "c.y.qq.com" && uri.AbsolutePath.EndsWith("/fcg_get_profile_homepage.fcg")) {
                Check(request.Headers.GetValues("Cookie").Single().Contains("uin=42"), "Wrong QQ identity");
                return Task.FromResult(Json("""{"code":0,"data":{"creator":{"uin":0,"nick":"fixture"}}}"""));
            }
            if (uri.Host == "u.y.qq.com" && uri.AbsolutePath == "/cgi-bin/musicu.fcg") {
                using var payload = JsonDocument.Parse(request.Content!.ReadAsStream(token));
                var rpc = payload.RootElement.GetProperty("req_0");
                var param = rpc.GetProperty("param");
                Check(payload.RootElement.GetProperty("comm").GetProperty("ct").GetInt32() == 11 &&
                    rpc.GetProperty("method").GetString() == "DoSearchForQQMusicMobile" &&
                    param.GetProperty("query").GetString() == "测试" && param.GetProperty("num_per_page").GetInt32() == 1,
                    "QQ search request format");
                return Task.FromResult(Json("""{"code":0,"req_0":{"code":0,"data":{"body":{"item_song":[{"id":42,"name":"测试","interval":2}]},"meta":{"sum":2}}}}"""));
            }
            if (uri.Host == "login-user.kugou.com" && uri.AbsolutePath == "/v1/cross/") {
                var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("var error_code=0;") };
                reply.Headers.Add("Set-Cookie", "KuGoo=KugooID=42&t=demo&NickName=fixture; Path=/; Secure");
                return Task.FromResult(reply);
            }
            Check(!request.Headers.Contains("Cookie"), "CDN received an account cookie");
            if (uri.AbsoluteUri == AvatarUrl) {
                Check(request.Headers.Range == null, "An avatar was requested as an audio range");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image(320, 640)) });
            }
            if (uri.AbsoluteUri == "https://m1.music.126.net/test.mp3") {
                Check(request.Headers.Range?.ToString() == "bytes=0-", "Missing full audio range");
                var content = new ByteArrayContent([1, 2, 3]);
                content.Headers.ContentRange = new ContentRangeHeaderValue(0, 2, 3);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
            }
            throw new InvalidOperationException("Unexpected fixture endpoint");
        }
    }
    private static JsonElement Call(Accounts account, string action, string body = "", params (string, string)[] query)
    {
        var args = new Arguments(new QueryCollection(query.ToDictionary(x => x.Item1, x => new StringValues(x.Item2))));
        return JsonSerializer.SerializeToElement(account.Handle("/account" + action, args, Encoding.UTF8.GetBytes(body), default), BridgeJson.Http.Object);
    }
    private static void Private(JsonElement result) =>
        Check(!result.TryGetProperty("avatar", out _) && !result.TryGetProperty("nickname", out _) &&
            !result.ToString().Contains(Cookie), "Shared account response exposed profile data");
    private static void AccountsTest(string root)
    {
        var fixture = new Platform();
        using var http = new Transport(fixture);
        var page = new Catalog(http, "qq", new ProviderSession(), default).Search("测试", 0, 1);
        var json = JsonSerializer.SerializeToElement(page, BridgeJson.Http.Object);
        var track = json.GetProperty("tracks")[0];
        Check(json.GetProperty("hasMore").GetBoolean() && track.GetProperty("title").GetString() == "测试" &&
            track.GetProperty("durationMs").GetInt64() == 2000, "Game-facing search response format");
        var personal = new Accounts(http, "netease", Path.Combine(root, "personal"), false);
        var status = Call(personal, "/cookie", Cookie);
        Check(status.GetProperty("avatar").GetString() == AvatarUrl && personal.Avatar(AvatarUrl).AbsoluteUri == AvatarUrl, "Missing personal avatar");
        Reject(() => personal.Avatar("https://p2.music.126.net/other.png"), "avatar_unavailable");
        byte[] thumbnail = Pictures.Avatar(http.Image(personal.Avatar(AvatarUrl), "netease", 2 * Data.MiB, default));
        using (var img = SKBitmap.Decode(thumbnail))
            Check(img.Width == 128 && img.Height == 128, "Avatar crop");
        Reject(() => Pictures.Avatar(Image(4097, 2)), "invalid_response");
        Check(http.Audio(new Uri("https://m1.music.126.net/test.mp3"), "netease", default).SequenceEqual(new byte[] { 1, 2, 3 }), "Full audio range");
        Call(personal, "/logout");
        Reject(() => personal.Avatar(AvatarUrl), "avatar_unavailable");
        string Qr(Accounts account) => Call(account, "/qr").GetProperty("challenge").GetString()!;
        var qr = Call(personal, "/poll", "", ("challenge", Qr(personal)), ("remember", "0"));
        Check(qr.GetProperty("avatar").GetString() == AvatarUrl, "Personal QR login");

        string phone = """{"countryCode":"86","number":"13800000000","code":"123456"}""";
        Check(Call(personal, "/sms/send", phone).GetProperty("sent").GetBoolean(), "Fixture SMS send");
        Check(Call(personal, "/sms/login", phone, ("remember", "0")).GetProperty("loggedIn").GetBoolean(), "Fixture SMS login");
        Reject(() => Call(personal, "/sms/send", """{"countryCode":"86","number":"bad"}"""), "invalid_phone");
        foreach (var (platform, cookie) in new[] { ("qq", "uin=o0042; qm_keyst=demo"), ("kugou", "KugooID=42; t=demo") }) {
            var personalAccount = new Accounts(http, platform, root, false);
            Check(Call(personalAccount, "/cookie", cookie, ("remember","0")).GetProperty("nickname").GetString() == "fixture",
                platform + " validated profile");
        }

        var sharedDir = Path.Combine(root, "shared");
        var shared = new Accounts(http, "netease", sharedDir, true);
        string ticket = Call(shared, "/cookie", Cookie).GetProperty("candidate").GetString()!;
        Check(shared.Current.Cookie == "", "Uncommitted enrollment active");
        Call(shared, "/cancel");
        Reject(() => Call(shared, "/commit", "", ("candidate", ticket)), "shared_expired");
        var poll = Call(shared, "/poll", "", ("challenge", Qr(shared)));
        Private(poll);
        var commit = Call(shared, "/commit", "", ("candidate", poll.GetProperty("candidate").GetString()!));
        Private(commit);
        Check(commit.GetProperty("saved").GetBoolean() && shared.Current.Cookie == Cookie, "Staged commit failed");
        string path = Path.Combine(sharedDir, "netease", "remembered-session.bin");
        var saved = File.ReadAllBytes(path);
        // Build an independent fixture in the previously shipped byte and JSON format.
        var legacy = Encoding.UTF8.GetBytes("""{"platform":"NETEASE","userId":"42","nickname":"","cookie":"MUSIC_U=synthetic-session-only","validatedAt":"2026-01-01T00:00:00.123456789Z"}""");
#if WINDOWS
        Check(saved.AsSpan(0, 4).SequenceEqual("MMR1"u8) && !Encoding.UTF8.GetString(saved).Contains(Cookie), "DPAPI file format");
        File.WriteAllBytes(path, "MMR1"u8.ToArray().Concat(ProtectedData.Protect(legacy, null, DataProtectionScope.CurrentUser)).ToArray());
#else
        var privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Check(saved.AsSpan(0, 4).SequenceEqual("MMR2"u8) && File.GetUnixFileMode(path) == privateMode, "Private POSIX session");
        Check(File.GetUnixFileMode(Path.GetDirectoryName(path)!) == (privateMode | UnixFileMode.UserExecute), "Private session directory");
        File.SetUnixFileMode(path, privateMode | UnixFileMode.GroupRead);
        Reject(() => new AccountStore(sharedDir, "netease").Load(), "restore_failed");
        File.SetUnixFileMode(path, privateMode);
        File.WriteAllBytes(path, "MMR2"u8.ToArray().Concat(legacy).ToArray());
#endif
        var restarted = new Accounts(http, "netease", sharedDir, true);
        int count = fixture.Validations;
        Check(restarted.Current.Cookie == "", "Shared session restored before validation");
        Private(Call(restarted, "/restore"));
        Check(fixture.Validations == count + 1 && restarted.Current.Cookie == Cookie, "Saved login was not revalidated");
        Call(restarted, "/logout");
        Check(!File.Exists(path) && restarted.Current.Cookie == "", "Logout left saved credentials");

        Check(Cookies.Normalize("netease", """[{"name":"MUSIC_U","value":"discard","domain":"example.org"},{"name":"MUSIC_U","value":"keep","domain":".music.163.com","path":"/"}]""") == "MUSIC_U=keep", "Scoped browser export");
        Reject(() => Cookies.Normalize("netease", """{"MUSIC_U":"one","MUSIC_U":"two"}"""), "invalid_cookie");
        Console.WriteLine("PASS three provider profiles, fixture SMS login, personal and shared QR, staged binding, private session compatibility, revalidation, crop and CDN headers.");
    }
    private static byte[] Encode(byte[] tone, WaveFormat format, string kind)
    {
#if WINDOWS
        using var input = new RawSourceWaveStream(new MemoryStream(tone), format);
        using var encoded = new MemoryStream();
        if (kind == "mp3") MediaFoundationEncoder.EncodeToMp3(input, encoded);
        else MediaFoundationEncoder.EncodeToAac(input, encoded);
        return encoded.ToArray();
#else
        string file = Path.Combine(Path.GetTempPath(), $"modernmusic-test-{Guid.NewGuid():N}.{kind}");
        try {
            var info = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardInput = true };
            foreach (string arg in new[] { "-loglevel", "error", "-f", "s16le", "-ar", format.SampleRate.ToString(),
                "-ac", format.Channels.ToString(), "-i", "pipe:0", file }) info.ArgumentList.Add(arg);
            using var encoder = Process.Start(info)!;
            encoder.StandardInput.BaseStream.Write(tone);
            encoder.StandardInput.Close();
            encoder.WaitForExit();
            Check(encoder.ExitCode == 0, "Fixture encode failed");
            return File.ReadAllBytes(file);
        } finally { File.Delete(file); }
#endif
    }
    private static void PlaybackTest(string? fixtureDirectory)
    {
        foreach (int channels in new[] { 1, 2 }) {
            var format = new WaveFormat(48000, 16, channels);
            var pcm = new Pcm(format);
            var expected = new byte[2 * Pcm.Block + 100];
            new Random(channels).NextBytes(expected);
            pcm.Append(expected.AsSpan(0, Pcm.Block - 8));
            pcm.Append(expected.AsSpan(Pcm.Block - 8));
            var reader = new Pcm.Reader(pcm, Pcm.Block - 4);
            byte[] actual = new byte[Pcm.Block + 104];
            Check(reader.Read(actual, 0, actual.Length) == actual.Length && expected.AsSpan(Pcm.Block - 4).SequenceEqual(actual), "PCM block boundary");
            Check(pcm.Waveform(pcm.Duration - 1).All(level => level is > 0 and <= 1), "PCM waveform");
        }
        var large = new Pcm(new WaveFormat(44100, 16, 1));
        var chunk = new byte[Pcm.Block];
        for (int used = 0; used < Pcm.MaxBytes; used += chunk.Length) large.Append(chunk);
        Reject(() => large.Append(new byte[2]), "resource_too_large");
        var format48 = new WaveFormat(48000, 16, 2);
        var tone = new byte[format48.AverageBytesPerSecond * 2];
        for (int i = 0; i < tone.Length / 2; i++)
            BitConverter.TryWriteBytes(tone.AsSpan(i * 2), (short)(14000 * Math.Sin(2 * Math.PI * 220 * (i / 2) / 48000)));
        foreach (string kind in new[] { "mp3", "mp4" }) {
            byte[] encoded = Encode(tone, format48, kind);
            if (kind == "mp3" && !string.IsNullOrEmpty(fixtureDirectory))
                File.WriteAllBytes(Path.Combine(fixtureDirectory, "tone.mp3"), encoded);
            var pcm = Pcm.Decode(encoded, kind, kind == "mp4" ? 1500 : 0, default);
            Check(kind == "mp4" ? pcm.Duration == 1500 : pcm.Duration is > 1900 and < 2200, kind + " duration");
            Check(pcm.Waveform(600).Any(v => v > .25), kind + " samples");
        }
        Console.WriteLine("PASS mono/stereo PCM, 200 MiB limit, MP3 and AAC/MP4 decoding, waveform and duration clipping.");
    }
    internal static void Main(string[] args)
    {
        if (args[0] == "accounts") AccountsTest(args[1]); else PlaybackTest(args.ElementAtOrDefault(1));
    }
}
