using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed partial class Catalog
{
    private const string QqUi = "https://xui.ptlogin2.qq.com";
    private const string Jump = "https://graph.qq.com/oauth2.0/login_jump";
    private const string AuthUrl = "https://graph.qq.com/oauth2.0/authorize";
    private const string WxApp = "wx48db31d50e334801";
    private static string Redirect(string type) => QqHost + "/portal/wx_redirect.html?login_type=" + type + "&surl=https://y.qq.com/";
    private static readonly string[] ConnectNames = ["p_skey", "p_uin", "pt4_token", "ptcz", "uin", "skey", "pt_oauth_token", "pt_login_type", "RK"];
    private static void Accept(CookieContainer jar, string url, Reply reply, params string[] allowed)
    {
        foreach (var header in reply.Cookies) {
            string name = header.Split('=', 2)[0].Trim();
            if (allowed.Contains(name)) jar.SetCookies(new Uri(url), header);
        }
    }
    private static string Header(CookieContainer jar, string url, params string[] allowed)
    {
        var pairs = jar.GetCookies(new Uri(url)).Cast<Cookie>().Where(c => allowed.Contains(c.Name) && Cookies.Valid(c.Value, 2048))
            .DistinctBy(c => c.Name).Select(c => c.Name + "=" + c.Value);
        return string.Join("; ", pairs);
    }
    private Reply QqLoginGet(string url, Dictionary<string, string> query, string cookie = "") =>
        http.Fetch(url + (query.Count == 0 ? "" : "?" + Query(query)), token, MiB,
            url.Contains("weixin.qq.com/") ? "https://open.weixin.qq.com/" : QqUi + "/", cookie, redirects: true);

    private Challenge BeginQq(string method)
    {
        if (method == "wechat") {
            var page = QqLoginGet("https://open.weixin.qq.com/connect/qrconnect", new() {
                ["appid"] = WxApp, ["redirect_uri"] = Redirect("2"), ["response_type"] = "code", ["scope"] = "snsapi_login",
                ["state"] = "STATE", ["href"] = "https://y.qq.com/mediastyle/music_v17/src/css/popup_wechat.css#wechat_redirect"
            });
            string key = Regex.Match(page.Text, @"(?:uuid=|/connect/qrcode/)([A-Za-z0-9_-]{8,128})").Groups[1].Value;
            if (key == "") throw Fault.Invalid();
            return new(key, method, Pictures.Qr(QqLoginGet("https://open.weixin.qq.com/connect/qrcode/" + key, new()).Body));
        }
        if (method != "qq") throw Fault.Auth("qr_unavailable");
        const string bootstrap = QqUi + "/cgi-bin/xlogin", show = QqUi + "/ssl/ptqrshow", poll = QqUi + "/ssl/ptqrlogin";
        var boot = QqLoginGet(bootstrap, new() { ["appid"]="716027609", ["daid"]="383", ["style"]="40",
            ["target"]="self", ["s_url"]=Jump, ["pt_3rd_aid"]="100497308" });
        var jar = new CookieContainer();
        Accept(jar, bootstrap, boot, "pt_login_sig");
        string sig = jar.GetCookies(new Uri(poll))["pt_login_sig"]?.Value ?? "";
        string version = Regex.Match(boot.Text, """ptui_version\s*:\s*encodeURIComponent\("([0-9]{1,16})"\)""").Groups[1].Value;
        if (!Cookies.Valid(sig, 2048) || version == "") throw Fault.Invalid();
        var image = QqLoginGet(show, new() { ["appid"]="716027609", ["e"]="2", ["l"]="M", ["s"]="3",
            ["d"]="72", ["v"]="4", ["t"]="0." + Now, ["daid"]="383", ["pt_3rd_aid"]="100497308", ["u1"]=Jump }, "pt_login_sig=" + sig);
        Accept(jar, show, image, "qrsig");
        string qr = jar.GetCookies(new Uri(poll))["qrsig"]?.Value ?? "";
        if (qr.Length < 8 || !Cookies.Valid(qr, 2048)) throw Fault.Invalid();
        var challenge = new Challenge(qr, method, Pictures.Qr(image.Body)) { Version = version };
        Accept(challenge.Temporary, bootstrap, boot, "pt_login_sig");
        Accept(challenge.Temporary, show, image, "qrsig");
        return challenge;
    }
    private Poll PollQq(Challenge flow)
    {
        if (flow.Method == "wechat") {
            string page = QqLoginGet("https://lp.open.weixin.qq.com/connect/l/qrconnect", new() { ["uuid"]=flow.Key, ["_"]=Now.ToString() }).Text;
            return Regex.Match(page, @"window\.wx_errcode\s*=\s*([0-9]+)").Groups[1].Value switch {
                "408" => new("waiting"), "404" => new("confirm"), "402" => new("expired"), "403" => new("cancelled"),
                "405" => MusicSession(Regex.Match(page, @"window\.wx_code\s*=\s*'([A-Za-z0-9_-]{1,512})'").Groups[1].Value, true),
                _ => throw Fault.Invalid()
            };
        }
        const string url = QqUi + "/ssl/ptqrlogin";
        var jar = flow.Temporary;
        var reply = QqLoginGet(url, new() { ["u1"]=Jump, ["ptqrtoken"]=QqHash(flow.Key, 0).ToString(), ["ptredirect"]="0",
            ["h"]="1", ["t"]="1", ["g"]="1", ["from_ui"]="1", ["ptlang"]="2052", ["action"]="0-0-" + Now, ["js_ver"]=flow.Version,
            ["js_type"]="1", ["pt_uistyle"]="40", ["login_sig"]=jar.GetCookies(new Uri(url))["pt_login_sig"]!.Value,
            ["aid"]="716027609", ["daid"]="383", ["pt_3rd_aid"]="100497308" }, Header(jar, url, "qrsig", "pt_login_sig"));
        var callback = Regex.Match(reply.Text.Trim(), @"^ptuiCB\((.*)\);?$", RegexOptions.Singleline);
        var args = Regex.Matches(callback.Groups[1].Value, @"'((?:\\.|[^'\\])*)'").Select(m => m.Groups[1].Value).ToArray();
        switch (args.FirstOrDefault()) {
            case "66": return new("waiting");
            case "67": return new("confirm");
            case "65": return new("expired");
            case "68": return new("cancelled");
            case "0" when args.Length >= 3:
                Accept(jar, url, reply, ConnectNames);
                return AuthorizeQq(args[2], jar);
            default: throw Fault.Invalid();
        }
    }
    private static string LoginParam(Uri url, string name)
    {
        var args = QueryHelpers.ParseQuery(url.Query);
        return args.TryGetValue(name, out var values) && values.Count == 1 ? values[0]! : throw Fault.Invalid();
    }
    private static Uri LoginUrl(string value, string host, string path)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.IdnHost != host ||
            !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "" || uri.AbsolutePath != path) throw Fault.Invalid();
        return uri;
    }
    private Poll AuthorizeQq(string callback, CookieContainer jar)
    {
        var url = LoginUrl(callback, "ssl.ptlogin2.graph.qq.com", "/check_sig");
        if (!LoginParam(url, "uin").Matches("[1-9][0-9]{0,18}") || !LoginParam(url, "ptsigx").Matches("[A-Za-z0-9_-]{1,512}"))
            throw Fault.Invalid();
        Accept(jar, callback, QqLoginGet(callback, new()), ConnectNames);
        Accept(jar, Jump, QqLoginGet(Jump, new(), Header(jar, Jump, ConnectNames)), ConnectNames);
        string key = jar.GetCookies(new Uri(AuthUrl))["p_skey"]?.Value ?? "";
        if (!Cookies.Valid(key, 2048)) throw Fault.Auth("qr_missing_cookie");
        var form = Query(new Dictionary<string, string> { ["response_type"]="code", ["client_id"]="100497308", ["redirect_uri"]=Redirect("1"),
            ["scope"]="get_user_info,get_app_friends", ["state"]="state", ["switch"]="", ["from_ptlogin"]="1", ["src"]="1",
            ["update_auth"]="1", ["openapi"]="1010_1030", ["g_tk"]=QqHash(key).ToString(), ["auth_time"]=Now.ToString(), ["ui"]=Guid.NewGuid().ToString() });
        var auth = http.Fetch(AuthUrl, token, 65536, cookie: Header(jar, AuthUrl, ConnectNames), body: form,
            type: "application/x-www-form-urlencoded", redirects: true);
        var redirect = LoginUrl((auth.Location?.OriginalString ?? "").TrimEnd('#'), "y.qq.com", "/portal/wx_redirect.html");
        return MusicSession(LoginParam(redirect, "code"), false);
    }
    private Poll MusicSession(string code, bool wechat)
    {
        if (!code.Matches("[A-Za-z0-9_-]{1,512}")) throw Fault.Invalid();
        var param = new JsonObject { ["code"] = code };
        if (wechat) param["strAppid"] = WxApp;
        var result = QqRpc(wechat ? "music.login.LoginServer" : "QQConnectLogin.LoginServer", wechat ? "Login" : "QQLogin",
            param, new() { ["ct"] = 24, ["cv"] = 0, ["format"] = "json", ["tmeLoginType"] = wechat ? 1 : 2 });
        string id = result.Text("str_musicid", "musicid"), key = result.Text("musickey");
        if (!id.Matches("[1-9][0-9]{0,18}") || !Cookies.Valid(key, 4096)) throw Fault.Auth("qr_missing_cookie");
        return new("authorized", Cookies.Normalize("qq", (wechat ? "wxuin=" : "uin=") + id + "; qqmusic_key=" + key +
            "; qm_keyst=" + key + "; login_type=" + (wechat ? "2" : "1")));
    }
}
