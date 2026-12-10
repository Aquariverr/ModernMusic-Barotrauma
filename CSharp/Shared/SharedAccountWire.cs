using System;
using System.Security.Cryptography;
using System.Text;
using Barotrauma;

namespace ModernMusic;

[NetworkSerialize]
internal readonly record struct SharedAccountQuery(int Version) : INetSerializableStruct;

[NetworkSerialize]
internal readonly record struct SharedPlatformState(string Platform, int Revision, string Access) : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = 3)]
internal readonly record struct SharedAccountState(string ServerId, bool CanManage, SharedPlatformState[] Platforms) : INetSerializableStruct;

[NetworkSerialize]
internal readonly record struct SharedResolve(int Ticket, string Platform, int Revision, string Id, bool Refresh) : INetSerializableStruct;

[NetworkSerialize]
internal readonly record struct SharedResource(int Ticket, string Platform, int Revision, string Id, string Url, long ExpiresAt,
    string Error) : INetSerializableStruct
{
    public override string ToString() => $"SharedResource {{ Ticket = {Ticket}, Platform = {Platform}, Error = {Error} }}";
}

[NetworkSerialize]
internal readonly record struct SharedAdminCommand(string Platform, string Lease, string Action, string Data) : INetSerializableStruct
{
    public override string ToString() => $"SharedAdminCommand {{ Platform = {Platform}, Action = {Action} }}";
}

[NetworkSerialize]
internal readonly record struct SharedAdminView(string Platform, string Lease, string Key, bool Enabled, bool OperatorsOnly,
    bool Bound, bool Saved, bool Busy, string Status, string Qr, string VerificationUrl) : INetSerializableStruct
{
    public override string ToString() => $"SharedAdminView {{ Platform = {Platform}, Status = {Status} }}";
}

internal static class SharedAccountWire
{
    internal const int Version = 1, MaxUrl = 4096, MaxCookieBytes = 16384;
    internal const int KeyBytes = 256, NonceBytes = 12, TagBytes = 16;
    internal const int CookieOverhead = KeyBytes + NonceBytes + TagBytes;
    internal const int MaxCookiePacket = (MaxCookieBytes + CookieOverhead + 2) / 3 * 4;
    internal static readonly string[] Platforms = { "netease", "qq", "kugou" };

    internal static bool Platform(string value) => value is "netease" or "qq" or "kugou";
    internal static bool Song(string platform, string id) =>
        Platform(platform) && RoomWire.ValidSong(RoomSong.Empty with { Source = platform, Id = id });

    internal static bool ValidResource(string url, long expiresAt)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return url is { Length: > 0 and <= MaxUrl } && expiresAt > now && expiresAt <= now + 86_400_000L &&
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;
    }

    internal static string Message(string code) => code?.ToUpperInvariant() switch
    {
        "" or null or "READY" => "服务器共享账号可用",
        "DISABLED" => "服务器已关闭此平台的共享账号",
        "FORBIDDEN" => "你没有使用此共享账号的权限",
        "UNBOUND" or "SHARED_EXPIRED" or "AUTH_EXPIRED" => "共享账号尚未绑定或登录已过期",
        "AUTH_REQUIRED" or "LOGIN_REQUIRED" or "TRIAL_ONLY" => "共享账号没有这首歌的完整播放权限",
        "RESOURCE_UNAVAILABLE" or "UNAVAILABLE" => "平台暂未提供这首歌的可用资源",
        "LOCKED" => "另一位管理员正在配置共享账号",
        "LEASE_EXPIRED" => "管理会话已结束，请重新进入",
        "PENDING" => "正在验证服务器保存的账号",
        "RATE_LIMITED" => "共享账号请求频繁，请稍后重试",
        "INVALID_COOKIE" => "无法识别此平台的 Cookie 或浏览器导出",
        "SHARED_ALREADY_BOUND" => "请先移除当前服务器账号再重新绑定",
        "RESTORE_FAILED" => "服务器无法恢复已保存的账号",
        "STORAGE_ERROR" => "服务器无法保存或删除登录状态",
        _ => "服务器共享账号暂不可用"
    };

    private static byte[] Context(string platform, string lease) => Encoding.ASCII.GetBytes(platform + ":" + lease);

    internal static string SealCookie(string cookie, string platform, string lease, string publicKey)
    {
        if (!Guid.TryParseExact(lease, "N", out _) || !Platform(platform) || publicKey?.Length > 512)
            throw new CryptographicException();
        using var rsa = RSA.Create();
        byte[] encodedKey = Convert.FromBase64String(publicKey ?? "");
        rsa.ImportSubjectPublicKeyInfo(encodedKey, out int consumed);
        if (rsa.KeySize != KeyBytes * 8 || consumed != encodedKey.Length) throw new CryptographicException();
        byte[] clear = Encoding.UTF8.GetBytes(cookie);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            if (clear.Length is < 1 or > MaxCookieBytes) throw new CryptographicException();
            var packet = new byte[CookieOverhead + clear.Length];
            rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA256).CopyTo(packet, 0);
            var nonce = packet.AsSpan(KeyBytes, NonceBytes);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, clear, packet.AsSpan(CookieOverhead), packet.AsSpan(KeyBytes + NonceBytes, TagBytes),
                Context(platform, lease));
            return Convert.ToBase64String(packet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static string OpenCookie(string sealedCookie, string platform, string lease, RSA rsa)
    {
        if (sealedCookie?.Length is null or > MaxCookiePacket) throw new CryptographicException();
        byte[] packet = Convert.FromBase64String(sealedCookie);
        int length = packet.Length - CookieOverhead;
        if (length is < 1 or > MaxCookieBytes) throw new CryptographicException();
        byte[] key = rsa.Decrypt(packet.AsSpan(0, KeyBytes).ToArray(), RSAEncryptionPadding.OaepSHA256);
        byte[] clear = new byte[length];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(packet.AsSpan(KeyBytes, NonceBytes), packet.AsSpan(CookieOverhead),
                packet.AsSpan(KeyBytes + NonceBytes, TagBytes), clear, Context(platform, lease));
            return Encoding.UTF8.GetString(clear);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
