using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed class AccountStore(string directory, string platform)
{
#if WINDOWS
    private static ReadOnlySpan<byte> Magic => "MMR1"u8;
#else
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static ReadOnlySpan<byte> Magic => "MMR2"u8;
#endif
    private string FileName => Path.Combine(directory, platform, "remembered-session.bin");
    private string Legacy => Path.Combine(directory, platform, "client-session.bin");
    internal bool Exists => File.Exists(FileName);

    private void CheckPaths()
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(FileName)!); dir != null; dir = dir.Parent)
            if (dir.LinkTarget != null || dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Fault.Auth("storage_error");
        foreach (var path in new[] { FileName, Legacy }) {
            var file = new FileInfo(path);
            if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Fault.Auth("storage_error");
        }
    }
    internal Profile Load()
    {
        try {
            CheckPaths();
            using var stream = File.OpenRead(FileName);
#if !WINDOWS
            if ((File.GetUnixFileMode(stream.SafeFileHandle) & ~PrivateFile) != 0) throw Fault.Auth("restore_failed");
#endif
            if (stream.Length is <= 4 or > 65536) throw Fault.Auth("restore_failed");
            Span<byte> magic = stackalloc byte[4];
            stream.ReadExactly(magic);
            if (!magic.SequenceEqual(Magic)) throw Fault.Auth("restore_failed");
            byte[] payload = new byte[stream.Length - 4];
            stream.ReadExactly(payload);
#if WINDOWS
            byte[] plain = ProtectedData.Unprotect(payload, null, DataProtectionScope.CurrentUser);
#else
            byte[] plain = payload;
#endif
            try {
                var root = Parse(plain);
                string savedPlatform = root.Text("platform") is { Length: > 0 } saved ? saved.ToLowerInvariant() : "netease";
                if (savedPlatform != platform || !root.Text("userId").Matches("[1-9][0-9]{0,18}") ||
                    root.Text("nickname").Length > 64 || !DateTimeOffset.TryParse(root.Text("validatedAt"), out _)) throw Fault.Auth("restore_failed");
                return new(root.Text("userId"), Clean(root.Text("nickname"), 64), Cookies.Normalize(platform, root.Text("cookie")),
                    MediaUrls.Check(root.Text("avatar"), platform, true)?.AbsoluteUri ?? "");
            } finally { CryptographicOperations.ZeroMemory(plain); }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or Fault or JsonException or InvalidOperationException)
        { throw Fault.Auth("restore_failed"); }
    }

    internal void Save(Profile profile)
    {
        string? temp = null;
        try {
            CheckPaths();
            string dir = Path.GetDirectoryName(FileName)!;
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
#if WINDOWS
            Directory.CreateDirectory(dir);
#else
            Directory.CreateDirectory(dir, PrivateFile | UnixFileMode.UserExecute);
            if ((File.GetUnixFileMode(dir) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0) throw Fault.Auth("storage_error");
            options.UnixCreateMode = PrivateFile;
#endif
            temp = Path.Combine(dir, $"remember-{Guid.NewGuid():N}.tmp");
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new JsonObject {
                ["userId"] = profile.UserId, ["nickname"] = profile.Nickname, ["cookie"] = profile.Cookie,
                ["platform"] = platform.ToUpperInvariant(), ["validatedAt"] = DateTimeOffset.UtcNow.ToString("O"), ["avatar"] = profile.Avatar
            }, BridgeJson.Default.JsonObject);
            try {
#if WINDOWS
                byte[] payload = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
#else
                byte[] payload = plain;
#endif
                if (payload.Length + 4 > 65536) throw Fault.Auth("storage_error");
                using var stream = new FileStream(temp, options);
                stream.Write(Magic);
                stream.Write(payload);
                stream.Flush(true);
            } finally { CryptographicOperations.ZeroMemory(plain); }
            CheckPaths();
            File.Delete(Legacy);
            File.Move(temp, FileName, true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { throw Fault.Auth("storage_error"); }
        finally { if (temp != null && File.Exists(temp)) File.Delete(temp); }
    }
    internal void Clear()
    {
        try {
            CheckPaths();
            if (File.Exists(Legacy)) File.Delete(Legacy);
            if (File.Exists(FileName)) File.Delete(FileName);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Fault.Auth("storage_error"); }
    }
}
