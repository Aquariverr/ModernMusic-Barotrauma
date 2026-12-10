using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using QRCoder;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed record Profile(string UserId, string Nickname, string Cookie, string Avatar)
{
    public override string ToString() => "Profile[redacted]";
}
internal sealed class Challenge(string key, string method, byte[] image)
{
    internal string Handle { get; } = Guid.NewGuid().ToString();
    internal long Expires { get; } = Now + 120000;
    internal string Key { get; } = key;
    internal string Method { get; } = method;
    internal byte[] Image { get; } = image;
    internal CookieContainer Temporary { get; } = new();
    internal string Version = "";
}
internal sealed record Poll(string State, string Cookie = "", string VerificationUrl = "")
{
    public override string ToString() => State;
}

internal sealed partial class Catalog
{
    internal Profile Validate()
    {
        if (platform == "netease") {
            var root = Netease("/weapi/w/nuser/account/get", new JsonObject());
            var profile = root["profile"];
            if (profile == null || root["account"] == null) throw new Fault("auth_expired");
            string id = profile.Text("userId");
            if (!id.Matches("[1-9][0-9]{0,18}") || id != root["account"].Text("id")) throw Fault.Invalid();
            return new(id, Clean(profile.Text("nickname"), 64), NeteaseSessionCookie(), Art(profile.Text("avatarUrl")));
        }
        if (platform == "qq") {
            var data = QqGet($"/rsc/fcgi-bin/fcg_get_profile_homepage.fcg?format=json&cid=205360838&reqfrom=1&userid={QqUin}&loginUin={QqUin}&g_tk={QqHash(QqKey)}")["data"]?["creator"];
            string id = data.Text("uin"), name = Clean(data.Text("nick"), 64);
            if (name == "" || id is not ("" or "0") && id != QqUin) throw Fault.Invalid();
            return new(QqUin, name, Cookie, Art(data.Text("headpic")));
        }
        return KugouProfile();
    }
    private Profile KugouProfile()
    {
        string id = Field("userid");
        if (KgApp is "1010" or "1014") {
            var url = "https://login-user.kugou.com/v1/cross/?" + Query(new Dictionary<string, string> {
                ["a_id"] = KgApp, ["userid"] = id, ["t"] = Field("token"), ["ct"] = session.Fields.GetValueOrDefault("ct", (Now / 1000).ToString()),
                ["callback"] = "", ["domain"] = "kugou.com", ["midname"] = "kg_mid", ["days"] = "365", ["mid"] = KgMid
            });
            var response = http.Fetch(url, token, 65536, KugouHome);
            if (response.Text.Trim() != "") {
                var message = Regex.Match(response.Text.Trim(), @"^(?:var\s+)?error_code\s*=\s*([0-9]{1,9})\s*;$");
                if (!message.Success) throw Fault.Invalid();
                if (message.Groups[1].Value is "20017" or "20018") throw new Fault("auth_expired");
                if (message.Groups[1].Value != "0") throw new Fault("unavailable");
            }
            var packed = response.Cookies.Select(s => s.Split(';')[0].Trim()).Where(s => s.StartsWith("KuGoo=") && s.Length > 6).Distinct().SingleOrDefault() ?? throw Fault.Invalid();
            var confirmed = Cookies.Pairs(Cookies.Normalize(platform, packed));
            if (confirmed["userid"] != id || confirmed.GetValueOrDefault("appid") is not ("1010" or "1014")) throw Fault.Invalid();
            var values = Cookies.Unpack(packed[6..]);
            foreach (var field in new[] { "ct", "mid", "dfid" })
                if (Field(field) != "") confirmed.TryAdd(field, Field(field));
            string name = Clean(Html(Regex.Replace(values.GetValueOrDefault("NickName", ""), "%u([0-9A-Fa-f]{4})",
                m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString())), 64);
            string pic = values.GetValueOrDefault("Pic", "");
            if (pic.Matches(@"[0-9]{8}[A-Za-z0-9_.-]{0,240}\.(?:jpg|png)"))
                pic = "https://imge.kugou.com/kugouicon/165/" + pic[..8] + "/" + pic;
            if (name == "") throw Fault.Invalid();
            return new(id, name, Cookies.Normalize(platform, string.Join("; ", confirmed.Select(p => p.Key + "=" + p.Value))), Art(pic));
        }
        const string publicKey = "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDIAG7QOELSYoIJvTFJhMpe1s/gbjDJX51HBNnEl5HXqTW6lQ7LC8jr9fWZTwusknp+sVGzwd40MwP6U5yDE27M/X1+UR4tvOGOqp94TJtQ1EPnWGWXngpeIW5GxoQGao1rmYWAu6oi1z9XkChrsUdC6DJE5E221wf/4WLFxwAtRQIDAQAB";
        long seconds = Now / 1000;
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["token"] = Field("token"), ["clienttime"] = seconds },
            BridgeJson.Default.JsonObject);
        if (bytes.Length > 128) throw Fault.Auth("invalid_cookie");
        Array.Resize(ref bytes, 128);
        string body = new JsonObject {
            ["visit_time"] = seconds, ["usertype"] = 1, ["p"] = RsaBlock(publicKey, bytes), ["userid"] = long.Parse(id)
        }.ToJsonString();
        var data = KgSigned("/v3/get_my_info", new() { ["plat"] = "1" }, body)["data"];
        string returned = data.Text("userid", "user_id"), nickname = Clean(Html(data.Text("nickname", "nick_name")), 64);
        if (returned != "" && returned != id || nickname == "") throw Fault.Invalid();
        return new(id, nickname, Cookie, Art(data.Text("pic", "user_pic", "avatar")));
    }

    private static byte[] QrPng(string content)
    {
        using var code = QRCodeGenerator.GenerateQrCode(content, QRCodeGenerator.ECCLevel.L);
        using var png = new PngByteQRCode(code);
        return png.GetGraphic(Math.Max(1, 256 / code.ModuleMatrix.Count));
    }
    internal Challenge Begin(string method)
    {
        if (platform == "qq") return BeginQq(method);
        if (method != "app") throw Fault.Auth("qr_unavailable");
        string key = platform == "netease" ? Netease("/api/login/qrcode/unikey?type=3", qr: true).Text("unikey") :
            KgSigned("/v2/qrcode", new() { ["appid"] = "1001", ["type"] = "1",
                ["qrcode_txt"] = "https://h5.kugou.com/apps/loginQRCode/html/index.html?appid=1005&" }, qr: true)["data"].Text("qrcode");
        if (!key.Matches("[A-Za-z0-9_-]{8,256}")) throw Fault.Invalid();
        return new(key, method, QrPng((platform == "netease" ? "https://music.163.com/login?codekey=" :
            "https://h5.kugou.com/apps/loginQRCode/html/index.html?qrcode=") + key));
    }
    internal Poll PollQr(Challenge challenge)
    {
        if (platform == "qq") return PollQq(challenge);
        if (platform == "kugou") {
            var data = KgSigned("/v2/get_userinfo_qrcode", new() { ["qrcode"] = challenge.Key }, qr: true)["data"];
            return data.Integer("status", -1) switch {
                0 => new("expired"), 1 => new("waiting"), 2 => new("confirm"),
                4 => new("authorized", Cookies.Normalize(platform, $"userid={data.Text("userid")}; token={data.Text("token")}; mid={KgMid}")),
                _ => throw Fault.Invalid()
            };
        }
        var root = Netease("/api/login/qrcode/client/login?key=" + challenge.Key + "&type=3", check: false, qr: true);
        switch (root.Integer("code")) {
            case 800: return new("expired");
            case 801: return new("waiting");
            case 802: return new("confirm");
            case 803:
                try { return new("authorized", NeteaseSessionCookie()); }
                catch (Fault) { throw Fault.Auth("qr_missing_cookie"); }
            case 8821:
                string link = root.Text("verifyUrl", "redirectUrl");
                bool safe = link.Length <= 4096 && Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
                    uri.Scheme == "https" && uri.IdnHost == "music.163.com" && uri.IsDefaultPort && uri.UserInfo == "" &&
                    uri.Fragment == "" && (uri.AbsolutePath.StartsWith("/st/") || uri.AbsolutePath == "/login");
                return new("verify_required", VerificationUrl: safe ? link : "");
            default: NeteaseCheck(root.Integer("code")); throw Fault.Invalid();
        }
    }
    internal string? Sms(JsonNode form, bool login)
    {
        string country = form.Text("countryCode").Trim().TrimStart('+'), number = form.Text("number").Trim().Replace(" ", "").Replace("-", "");
        if (!country.Matches("[1-9][0-9]{0,3}") || !number.Matches("[0-9]{5,14}") || number.Length + country.Length > 15 ||
            country == "86" && !number.Matches("1[3-9][0-9]{9}")) throw Fault.Auth("invalid_phone");
        string code = form.Text("code").Trim();
        if (login && !code.Matches("[0-9]{4,8}")) throw Fault.Auth("invalid_sms_code");
        var payload = login ? new JsonObject { ["phone"] = number, ["countrycode"] = country, ["captcha"] = code, ["rememberLogin"] = true }
            : new JsonObject { ["ctcode"] = country, ["cellphone"] = number };
        var root = Netease(login ? "/weapi/login/cellphone" : "/weapi/sms/captcha/sent", payload, check: false);
        long status = root.Integer("code", -1);
        if (status is 405 or 429 or -460) throw new Fault("rate_limited");
        if (status == 10004) throw Fault.Auth("login_rejected_10004");
        if (status == 415 || root["verifyUrl"] != null || root["verifyId"] != null || root["redirectUrl"] != null) throw Fault.Auth("verification_required");
        if (status != 200 || root["data"]?.GetValueKind() == JsonValueKind.False) throw Fault.Auth(login ? "sms_login_failed" : "sms_send_failed");
        if (!login) return null;
        try { return NeteaseSessionCookie(); } catch (Fault) { throw Fault.Auth("sms_missing_cookie"); }
    }
}
