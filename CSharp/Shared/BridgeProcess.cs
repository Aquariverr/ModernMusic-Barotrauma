using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModernMusic;

internal sealed class BridgeFailure(string code, string message) : IOException(message)
{
    internal string Code { get; } = code;
}

internal sealed class BridgeProcess(string modDirectory, string dataDirectory, bool shared = false) : IDisposable
{
    private sealed class Session : IDisposable
    {
        public readonly Process Child;
        public readonly HttpClient Client;

        public Session(Process child, HttpClient client) { Child = child; Client = client; }
        public void Dispose()
        {
            Client.Dispose();
            CloseChild(Child);
        }
    }

    private readonly object Gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private Task<Session> session;
    private bool disposed;
    internal bool Started { get { lock (Gate) return session != null; } }

    private static IEnumerable<string> JavaCandidates(string bridge)
    {
        bool windows = OperatingSystem.IsWindows();
        string exe = windows ? "java.exe" : "java";
        yield return Path.Combine(bridge, "runtime", "bin", exe);
        string home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(home)) yield return Path.Combine(home, "bin", exe);
        if (windows)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft" })
            {
                string root = Path.Combine(programs, vendor);
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.GetDirectories(root, "jdk*").OrderByDescending(Path.GetFileName))
                    yield return Path.Combine(dir, "bin", exe);
            }
        }
        yield return exe;
    }

    private static void CloseChild(Process child)
    {
        try
        {
            if (!child.HasExited)
            {
                child.StandardInput.Close();
                if (!child.WaitForExit(1500)) child.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) { }
        finally { child.Dispose(); }
    }

    private async Task<Session> Start(CancellationToken token)
    {
        string bridge = Path.Combine(modDirectory, "Bridge");
        if (!File.Exists(Path.Combine(bridge, "bridge.jar"))) throw new IOException("模组目录中缺少 Bridge/bridge.jar");
        foreach (string java in JavaCandidates(bridge).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (Path.IsPathRooted(java) && !File.Exists(java)) continue;
            var info = new ProcessStartInfo(java) {
                WorkingDirectory = bridge, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            foreach (string arg in new[] { shared ? "-Xmx256m" : "-Xmx640m", "-Dfile.encoding=UTF-8", "-jar", "bridge.jar", "--port", "0",
                "--data", dataDirectory }) info.ArgumentList.Add(arg);
            if (shared) info.ArgumentList.Add("--shared");
            Process child;
            try { child = Process.Start(info); }
            catch (System.ComponentModel.Win32Exception) { continue; }
            bool ready = false;
            try
            {
                // Drain stderr, which may include machine-specific details, without writing it to game logs.
                child.BeginErrorReadLine();
                string line = await child.StandardOutput.ReadLineAsync(token).AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
                string[] fields = (line ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 3 || fields[0] != "READY" || !int.TryParse(fields[1], out int port)
                    || port < 1 || port > 65535 || fields[2].Length < 16) continue;
                var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) {
                    BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(100)
                };
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", fields[2]);
                ready = true;
                return new Session(child, client);
            }
            finally { if (!ready) CloseChild(child); }
        }
        throw new IOException("音乐服务启动失败。请检查 Bridge 文件，并安装 Java 21 或更高版本。");
    }

    private Task<Session> GetSession()
    {
        lock (Gate)
        {
            if (disposed) throw new ObjectDisposedException("Modern Music");
            if (session?.IsCompletedSuccessfully == true && session.Result.Child.HasExited)
            {
                session.Result.Dispose();
                session = null;
            }
            if (session == null || session.IsFaulted || session.IsCanceled)
            {
                CancellationToken token = lifetime.Token;
                session = Task.Run(() => Start(token), token);
            }
            return session;
        }
    }

    public void Dispose()
    {
        Task<Session> old;
        lock (Gate)
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            lifetime.Dispose();
            old = session;
            session = null;
        }
        if (old != null) _ = old.ContinueWith(t => {
            if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose();
            else _ = t.Exception;
        }, TaskScheduler.Default);
    }

    internal static string Esc(string value) => Uri.EscapeDataString(value ?? "");
    internal async Task<byte[]> Request(string path, HttpMethod method = null, HttpContent content = null,
        CancellationToken token = default)
    {
        using var message = new HttpRequestMessage(method ?? HttpMethod.Get, path) { Content = content };
        var server = await GetSession().WaitAsync(token).ConfigureAwait(false);
        using var response = await server.Client.SendAsync(message, token).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return bytes;
        string code = response.StatusCode.ToString();
        try { using var json = JsonDocument.Parse(bytes); code = Text(json.RootElement, "error"); } catch (JsonException) { }
        code = code.ToUpperInvariant();
        throw new BridgeFailure(code, code switch {
            "AUTH_REQUIRED" or "LOGIN_REQUIRED" => "请先登录此音乐平台",
            "AUTH_EXPIRED" => "平台登录已过期，请重新登录",
            "TRIAL_ONLY" => "平台只返回了试听片段",
            "UNAVAILABLE" => "此歌曲或平台接口暂时不可用",
            "RESOURCE_UNAVAILABLE" => "歌曲资源不可用，请检查账号权限",
            "UNSUPPORTED_FORMAT" => "音频格式不受支持，视频需要包含 AAC 音轨",
            "RESOURCE_TOO_LARGE" => "音频超限（在线下载 64 MiB，解码 200 MiB，本机和服务器文件 32 MiB）",
            "INVALID_RESPONSE" => "平台返回的音频或歌曲信息无效",
            "RATE_LIMITED" => "平台请求频繁，请稍后重试",
            "INVALID_COOKIE" => "无法识别此平台的 Cookie 或浏览器导出",
            "NETWORK_ERROR" => "网络连接失败 (NETWORK_ERROR)",
            "INVALID_INPUT" => "无法识别输入，请检查平台、链接或 ID",
            _ => $"音乐服务返回 {code}"
        });
    }

    internal async Task<JsonElement> Json(string path, HttpMethod method = null, HttpContent content = null,
        CancellationToken token = default)
    {
        using var doc = JsonDocument.Parse(await Request(path, method, content, token).ConfigureAwait(false));
        return doc.RootElement.Clone();
    }
    internal static string Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? "" : "";
    internal Task<JsonElement> Account(string source, string action, string value = "", string method = "", bool remember = true, CancellationToken token = default)
    {
        string platform = "?platform=" + Esc(source) + (remember ? "" : "&remember=0");
        return action switch {
            "status" => Json("account" + platform, token: token),
            "cookie" => Json("account/cookie" + platform, HttpMethod.Post, new StringContent(value, Encoding.UTF8), token),
            "logout" => Json("account/logout" + platform, HttpMethod.Post, token: token),
            "qr" => Json("account/qr" + platform + (string.IsNullOrEmpty(method) ? "" : "&method=" + Esc(method)),
                HttpMethod.Post, token: token),
            "poll" => Json("account/poll" + platform + "&challenge=" + Esc(value), HttpMethod.Post, token: token),
            "sms/send" or "sms/login" => Json("account/" + action + platform, HttpMethod.Post,
                new StringContent(value, Encoding.UTF8, "application/json"), token),
            "normalize" => Json("account/normalize" + platform, HttpMethod.Post, new StringContent(value, Encoding.UTF8), token),
            "commit" => Json("account/commit" + platform + "&candidate=" + Esc(value), HttpMethod.Post, token: token),
            "restore" or "save" or "cancel" => Json("account/" + action + platform, HttpMethod.Post, token: token),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }
}
