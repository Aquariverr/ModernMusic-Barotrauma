using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework.Graphics;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private enum AccountPane { Personal, Source, Manage }
    private AccountPane accountPane;
    private bool confirmSharedRemoval, preparingSharedCookie;
    private string sharedQrKey = "";
    private Texture2D sharedQr;

    private string AccountSource => Sources[accountPlatform];

    private void SelectAccountPlatform(int index)
    {
        if (accountPlatform == index) return;
        StopQr();
        CloseSharedAdmin();
        accountPlatform = index;
        accountMethod = 0;
        refresh = true;
    }

    private void SetAccountPane(AccountPane pane)
    {
        if (accountPane == pane) return;
        if (accountPane == AccountPane.Personal) StopQr();
        if (accountPane == AccountPane.Manage) CloseSharedAdmin();
        accountPane = pane;
        if (pane == AccountPane.Manage)
        {
            confirmSharedRemoval = false;
            SharedAccountsClient.OpenAdmin(AccountSource);
        }
        refresh = true;
    }

    private void CloseSharedAdmin()
    {
        SharedAccountsClient.CloseAdmin();
        if (accountPane == AccountPane.Manage) accountPane = AccountPane.Source;
        preparingSharedCookie = confirmSharedRemoval = false;
        ClearSharedQr();
    }

    private void LeaveAccounts()
    {
        StopQr();
        CloseSharedAdmin();
    }

    private void BuildAccount()
    {
        var strip = Surface(Rect(body, 0, .005f, 1, .128f), "tab_strip");
        GUIButton platforms = null;
        platforms = Button(strip, .009f, .11f, .32f, .79f, Platforms[accountPlatform] + " ▼",
            () => ShowChoices(platforms, Platforms.Take(BilibiliSource).ToArray(), accountPlatform, SelectAccountPlatform),
            tooltip: "选择账号平台");
        IconButton(strip, .345f, .11f, .31f, .79f, "account", "个人账号",
            () => SetAccountPane(AccountPane.Personal), style: accountPane == AccountPane.Personal ? "selected" : "button");
        IconButton(strip, .668f, .11f, .322f, .79f, "group", "共享来源",
            () => SetAccountPane(AccountPane.Source), style: accountPane != AccountPane.Personal ? "selected" : "button");
        var content = Region(Rect(body, 0, .157f, 1, .843f));
        if (accountPane == AccountPane.Personal) BuildPersonalAccount(content);
        else if (accountPane == AccountPane.Source) BuildSharedSource(content);
        else BuildSharedAdmin(content);
    }

    private void BuildSharedSource(GUIComponent content)
    {
        SharedAccountsClient.Watch();
        string platform = AccountSource;
        bool selected = SharedAccountsClient.Selected(platform), ready = SharedAccountsClient.Ready(platform);
        bool connected = GameMain.Client != null;
        TextAt(content, .017f, .042f, .96f, .14f, selected ? "当前来源 · 服务器共享账号" : "当前来源 · 本机账号 / 访客",
            "text", large: true);
        string availability = SharedAccountsClient.Access(platform);
        string message = !connected ? "进入多人服务器后可使用共享账号" :
            availability == "unavailable" ? "服务器共享账号暂不可用" : SharedAccountWire.Message(availability);
        TextAt(content, .017f, .205f, .96f, .10f, message, "muted");
        IconButton(content, .017f, .36f, .467f, .145f, selected ? "" : "check", "使用本机账号 / 访客",
            () => SharedAccountsClient.Select(platform, false), connected && selected, style: selected ? "button" : "selected");
        IconButton(content, .51f, .36f, .473f, .145f, selected ? "check" : "", "使用服务器共享账号",
            () => SharedAccountsClient.Select(platform, true), ready && !selected, style: selected ? "selected" : "button");
        bool keep = prefs.KeepsSharedLogin(SharedAccountsClient.ServerId, platform);
        IconButton(content, .017f, .575f, .467f, .133f, keep ? "check" : "", "保持共享账号登录", () =>
        {
            prefs.KeepSharedLogin(SharedAccountsClient.ServerId, platform, !keep);
            Save();
            refresh = true;
        }, SharedAccountsClient.ServerId != null, "下次进入此服务器时自动使用此平台的共享账号", keep ? "selected" : "button");
        if (SharedAccountsClient.CanManage)
            Button(content, .51f, .575f, .473f, .133f, "管理共享账号", () => SetAccountPane(AccountPane.Manage));
        TextAt(content, .017f, .79f, .96f, .11f, "共享来源用于个人和群组播放。搜索、歌单和歌词由本机读取。", "muted");
    }

    private void BuildSharedAdmin(GUIComponent content)
    {
        var view = SharedAccountsClient.AdminView;
        bool active = view.Platform == AccountSource && !string.IsNullOrEmpty(view.Lease);
        bool canEdit = active && !view.Busy && !preparingSharedCookie;
        TextAt(content, .016f, .01f, .71f, .12f, "管理 " + Platforms[accountPlatform] + "共享账号", "text", large: true);
        Button(content, .768f, .01f, .215f, .12f, "返回共享来源", () => SetAccountPane(AccountPane.Source));
        if (!active)
        {
            TextAt(content, .016f, .205f, .96f, .11f, string.IsNullOrEmpty(view.Status) ?
                "正在获取服务器账号状态…" : AdminStatus(view.Status), "muted");
            Button(content, .016f, .365f, .38f, .123f, "连接管理界面", () => SharedAccountsClient.OpenAdmin(AccountSource),
                SharedAccountsClient.CanManage);
            return;
        }

        Button(content, .016f, .16f, .468f, .111f, view.Enabled ? "关闭共享" : "开启共享",
            () => SharedAccountsClient.Admin(view.Enabled ? "disable" : "enable"), canEdit);
        Button(content, .515f, .16f, .468f, .111f, view.OperatorsOnly ? "使用范围 · 仅管理员" : "使用范围 · 所有玩家",
            () => SharedAccountsClient.Admin(view.OperatorsOnly ? "all" : "operators"), canEdit);
        string bound = view.Bound ? view.Saved ? "已绑定并保存在服务器" : "已绑定" : view.Saved ? "服务器有已保存的登录" : "尚未绑定共享账号";
        TextAt(content, .016f, .286f, .966f, .10f, bound, "muted");
        if (sharedQr != null)
        {
            new GUICustomComponent(Rect(content, .022f, .40f, .39f, .48f), (sb, c) => DrawSquare(sb, c.Rect, sharedQr), null)
                { CanBeFocused = false };
            TextAt(content, .435f, .412f, .53f, .13f, AdminStatus(view.Status), "text");
            if (VerificationPage(view.VerificationUrl) is string verify)
                Button(content, .435f, .584f, .53f, .115f, "打开网易云验证页", () => OpenSharedVerification(verify));
            Button(content, .435f, .744f, .53f, .12f, "取消扫码", () => SharedAccountsClient.Admin("cancel"), canEdit);
            return;
        }
        if (view.Bound || view.Saved)
        {
            Button(content, .016f, .41f, .468f, .13f, view.Bound ? "保存登录状态" : "恢复已保存的登录",
                () => SharedAccountsClient.Admin(view.Bound ? "save" : "restore"), canEdit);
            Button(content, .515f, .41f, .468f, .13f, confirmSharedRemoval ? "确认移除账号" : "退出并移除账号", () =>
            {
                if (confirmSharedRemoval) SharedAccountsClient.Admin("logout");
                confirmSharedRemoval = !confirmSharedRemoval;
                refresh = true;
            }, canEdit);
        }
        else
        {
            var cookie = Input(content, .016f, .415f, .966f, .124f, "", "粘贴专用账号 Cookie 或浏览器导出的 JSON");
            cookie.Censor = true;
            cookie.MaxTextLength = 60000;
            float width = accountPlatform == 0 ? .468f : .966f;
            IconButton(content, .016f, .583f, width, .13f, "", "绑定服务器账号", () =>
            {
                string value = cookie.Text;
                if (string.IsNullOrWhiteSpace(value)) { status = "请先粘贴 Cookie"; return; }
                cookie.Text = "";
                BeginSharedCookie(view, value);
            }, canEdit, style: "primary");
            if (accountPlatform == 0)
                Button(content, .515f, .583f, .468f, .13f, "网易云扫码绑定", () => SharedAccountsClient.Admin("qr"), canEdit);
        }
        string message = preparingSharedCookie || view.Busy ? "正在与服务器处理登录请求…" :
            confirmSharedRemoval ? "确认后会删除服务器保存的登录，并停止此平台的共享播放。" :
            string.IsNullOrEmpty(view.Status) ? "请使用专用账号，并确认你信任当前服务器。" : AdminStatus(view.Status);
        TextAt(content, .016f, .78f, .96f, .12f, message, "muted");
    }

    private void BeginSharedCookie(SharedAdminView view, string rawCookie)
    {
        preparingSharedCookie = true;
        refresh = true;
        Run(async () =>
        {
            string normalized = await MusicBridge.NormalizeCookie(view.Platform, rawCookie).ConfigureAwait(false);
            return SharedAccountWire.SealCookie(normalized, view.Platform, view.Lease, view.Key);
        }, sealedCookie =>
        {
            preparingSharedCookie = false;
            if (accountPane == AccountPane.Manage && SharedAccountsClient.AdminView.Lease == view.Lease)
                SharedAccountsClient.Admin("cookie", sealedCookie);
            refresh = true;
        }, error =>
        {
            preparingSharedCookie = false;
            if (accountPane == AccountPane.Manage && SharedAccountsClient.AdminView.Lease == view.Lease)
                status = error;
            refresh = true;
        });
    }

    private void SharedAccountChanged()
    {
        if (accountPane == AccountPane.Manage)
        {
            string key = SharedAccountsClient.AdminView.Qr ?? "";
            if (sharedQrKey != key)
            {
                ClearSharedQr();
                sharedQrKey = key;
                if (key.Length is > 0 and <= 16384)
                {
                    try
                    {
                        byte[] png = Convert.FromBase64String(key);
                        if (png.Length >= 24 && png.AsSpan(12, 4).SequenceEqual("IHDR"u8) &&
                            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)) == 256 &&
                            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)) == 256)
                            sharedQr = LoadTexture(png);
                    }
                    catch (Exception) { status = "无法显示服务器的扫码图片"; }
                }
            }
        }
        if (tab == 4 && accountPane != AccountPane.Personal) refresh = true;
    }

    private void ClearSharedQr()
    {
        sharedQr?.Dispose();
        sharedQr = null;
        sharedQrKey = "";
    }

    private static string AdminStatus(string code) => code switch
    {
        "qr_waiting" => "使用网易云 App 扫码并在手机上确认",
        "qr_confirm" => "已扫码，请在手机上确认",
        "qr_verify_required" => "网易云要求额外安全验证",
        "qr_expired" => "二维码已过期，可以重新获取",
        "qr_cancelled" => "扫码登录已取消",
        _ => SharedAccountWire.Message(code)
    };

    private static string VerificationPage(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == "music.163.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;

    private void OpenSharedVerification(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { status = "请在网易云 App 内完成验证"; }
    }

    private void SharedPlaybackChanged(string platform)
    {
        if (RoomsClient.Joined) RoomsClient.MusicSourceChanged(platform);
        else if (personalTrack?.Source == platform) StopPersonal();
        status = SharedAccountsClient.Selected(platform) ? SharedAccountWire.Message(SharedAccountsClient.Access(platform)) :
            "已切回本机账号 / 访客";
        refresh = true;
    }
}
