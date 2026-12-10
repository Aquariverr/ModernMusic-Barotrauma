using System;
using System.Diagnostics;
using System.Text.Json;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private sealed class PersonalProfile
    {
        internal string Label, AvatarKey = "";
        internal Texture2D Avatar;
        internal DateTime NextRead;
        internal bool Reading;
        internal int Revision;
    }

    private readonly PersonalProfile[] personalProfiles = [new(), new(), new()];
    private bool remember = true, accountBusy, pollBusy;
    private int accountPlatform, accountGeneration, accountMethod;
    private string challenge, verificationUrl, qrMessage = "";
    private DateTime nextPoll;
    private MusicButton platformAccountButton;
    private GUITextBlock playerIdentity, personalProfileLabel;
    private GUICustomComponent personalProfilePicture;

    private int VisiblePersonalPlatform
    {
        get
        {
            if (window == null) return -1;
            if (tab == 4) return accountPane == AccountPane.Personal ? accountPlatform : -1;
            return ShowsPlayer && platform < BilibiliSource && !SharedAccountsClient.Selected(Sources[platform]) ? platform : -1;
        }
    }

    private void BuildPersonalAccount(GUIComponent content)
    {
        string[] options = accountPlatform switch
        {
            0 => new[]
            {
                "Cookie",
                "App 扫码",
                "手机验证码",
                "已保存"
            },
            1 => new[]
            {
                "Cookie",
                "QQ 扫码",
                "微信扫码",
                "已保存"
            },
            _ => new[]
            {
                "Cookie",
                "App 扫码",
                "已保存"
            }
        };
        accountMethod = Math.Clamp(accountMethod, 0, options.Length - 1);
        var strip = Surface(Rect(content, 0, .012f, 1, .123f), "well");
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            IconButton(strip, .009f + i * .988f / options.Length, .125f, .967f / options.Length, .75f, "", options[i], () =>
            {
                if (accountMethod == index)
                    return;
                StopQr();
                accountMethod = index;
                refresh = true;
            }, style: index == accountMethod ? "selected" : "button");
        }

        if (accountMethod == 0)
        {
            TextAt(content, .008f, .185f, .97f, .072f, Platforms[accountPlatform] + " Cookie / JSON", "muted");
            var cookie = Input(content, .009f, .267f, .981f, .098f, "", "粘贴 Cookie 或浏览器导出的 JSON");
            cookie.Censor = true;
            cookie.MaxTextLength = 60000;
            IconButton(content, .009f, .404f, .981f, .101f, "", "验证并登录", () =>
            {
                if (string.IsNullOrWhiteSpace(cookie.Text))
                {
                    status = "请先粘贴 Cookie";
                    return;
                }

                string input = cookie.Text;
                cookie.Text = "";
                AccountAction("cookie", input);
            }, !accountBusy, style: "primary");
            TextAt(content, .01f, .546f, .98f, .103f, "使用 " + Platforms[accountPlatform] + " 官网已登录账号的 Cookie 或完整 JSON。", "muted");
        }
        else if (accountMethod == options.Length - 1)
        {
            DrawPersonalProfile(content, .016f, .192f, .96f, .17f, "text", true);
            Button(content, .016f, .42f, .445f, .119f, remember ? "记住登录" : "仅本次登录", () =>
            {
                remember = !remember;
                refresh = true;
            });
            Button(content, .484f, .42f, .492f, .119f, "退出并删除登录", () => AccountAction("logout"), !accountBusy);
        }
        else if (accountPlatform == 0 && accountMethod == 2)
        {
            TextAt(content, .008f, .168f, .98f, .07f, "区号与手机号", "muted");
            var country = Input(content, .009f, .248f, .111f, .102f, "86", "国家区号");
            country.MaxTextLength = 5;
            var phone = Input(content, .137f, .248f, .536f, .102f, "", "手机号");
            phone.MaxTextLength = 20;
            string Data(string code) => JsonSerializer.Serialize(new { countryCode = country.Text.Trim(), number = phone.Text.Trim(), code });
            Button(content, .687f, .248f, .302f, .102f, "发送验证码", () => AccountAction("sms/send", Data("")), !accountBusy);
            var otp = Input(content, .009f, .428f, .664f, .102f, "", "短信验证码");
            otp.MaxTextLength = 8;
            IconButton(content, .687f, .428f, .302f, .102f, "", "验证并登录", () => AccountAction("sms/login", Data(otp.Text.Trim())), !accountBusy, style: "primary");
        }
        else
        {
            string method = accountPlatform == 1 ? accountMethod == 1 ? "qq" : "wechat" : "app";
            if (qr != null)
            {
                new GUICustomComponent(Rect(content, .031f, .175f, .40f, .59f), (sb, c) => DrawSquare(sb, c.Rect, qr), null);
                TextAt(content, .46f, .26f, .53f, .16f, qrMessage, "text");
                if (verificationUrl != null)
                    Button(content, .46f, .46f, .48f, .105f, "打开平台验证页", OpenVerification);
                Button(content, .46f, .625f, .48f, .105f, "取消扫码", () =>
                {
                    StopQr();
                    refresh = true;
                });
            }
            else
                IconButton(content, .015f, .265f, .969f, .133f, "", "获取登录二维码", () => AccountAction("qr", method: method), !accountBusy, style: "primary");
        }

        Surface(Rect(content, .009f, .816f, .981f, .004f), "divider").CanBeFocused = false;
        if (accountMethod != options.Length - 1)
            DrawPersonalProfile(content, .01f, .848f, .63f, .11f, "muted", false);
        Button(content, .67f, .845f, .32f, .109f, remember ? "记住登录" : "仅本次登录", () =>
        {
            remember = !remember;
            refresh = true;
        }, !accountBusy);
    }

    private void DrawPersonalProfile(GUIComponent parent, float x, float y, float width, float height, string tone, bool large)
    {
        var profile = personalProfiles[accountPlatform];
        var row = Region(Rect(parent, x, y, width, height));
        personalProfilePicture = new GUICustomComponent(Rect(row, 0, .02f, .105f, .96f),
            (sb, image) => DrawSquare(sb, image.Rect, profile.Avatar), null)
        {
            CanBeFocused = false,
            Visible = false,
            UserData = "personal-account-avatar"
        };
        personalProfileLabel = TextAt(row, 0, 0, 1, 1, "", tone, large: large);
    }

    private void PaintPersonalProfile()
    {
        int source = VisiblePersonalPlatform;
        var profile = source >= 0 ? personalProfiles[source] : null;
        if (profile != null) RefreshPersonalProfile(source, profile);
        if (platformAccountButton != null)
        {
            string playbackPlatform = Sources[platform];
            bool shared = SharedAccountsClient.Selected(playbackPlatform);
            platformAccountButton.IconTexture = profile?.Avatar;
            platformAccountButton.SharedAccountReady = shared ? SharedAccountsClient.Ready(playbackPlatform) : null;
            playerIdentity.Text = RoomsClient.Joined ? "群组 · " + RoomsClient.RoomName :
                shared ? "个人 · 服务器共享" :
                profile?.Label?.StartsWith("已登录", StringComparison.Ordinal) == true ? profile.Label : "个人收听";
        }
        if (personalProfileLabel != null)
        {
            bool hasAvatar = profile?.Avatar != null;
            if (personalProfilePicture.Visible != hasAvatar)
            {
                float left = hasAvatar ? .13f : 0;
                personalProfilePicture.Visible = hasAvatar;
                personalProfileLabel.RectTransform.RelativeOffset = new Vector2(left, 0);
                personalProfileLabel.RectTransform.RelativeSize = new Vector2(1 - left, 1);
            }
            personalProfileLabel.Text = profile?.Label ?? "正在读取登录状态…";
        }
    }

    private void RefreshPersonalProfile(int source, PersonalProfile profile)
    {
        if (profile.Reading || DateTime.UtcNow < profile.NextRead) return;
        profile.Reading = true;
        int revision = profile.Revision;
        Run(() => MusicBridge.Account(Sources[source], "status"), data =>
        {
            profile.Reading = false;
            if (revision == profile.Revision) SetPersonalProfile(source, data);
        }, _ =>
        {
            profile.Reading = false;
            if (revision != profile.Revision) return;
            profile.NextRead = DateTime.UtcNow.AddSeconds(10);
            profile.Label ??= "账号状态暂不可用";
        });
    }

    private void SetPersonalProfile(int source, JsonElement data)
    {
        var profile = personalProfiles[source];
        profile.Revision++;
        profile.NextRead = DateTime.UtcNow.AddSeconds(30);
        bool loggedIn = data.TryGetProperty("loggedIn", out var logged) && logged.ValueKind == JsonValueKind.True;
        profile.Label = loggedIn ? "已登录 · " + Field(data, "nickname") : "未登录";
        string nextKey = loggedIn ? Field(data, "avatar") : "";
        if (nextKey.Length > 4096) nextKey = "";
        if (nextKey == profile.AvatarKey) return;
        profile.AvatarKey = nextKey;
        if (profile.Avatar != null)
        {
            profile.Avatar.Dispose();
            profile.Avatar = null;
        }
        if (nextKey.Length == 0) return;
        void RetryAvatar()
        {
            if (profile.AvatarKey != nextKey || profile.Avatar != null) return;
            profile.AvatarKey = "";
            profile.NextRead = DateTime.UtcNow.AddSeconds(10);
        }
        Run(() => MusicBridge.Avatar(Sources[source], nextKey), bytes =>
        {
            if (profile.AvatarKey != nextKey || profile.Avatar != null) return;
            try { profile.Avatar = LoadTexture(bytes); }
            catch (Exception) { RetryAvatar(); return; }
        }, _ => RetryAvatar());
    }

    private void StopQr()
    {
        accountGeneration++;
        qr?.Dispose();
        qr = null;
        verificationUrl = challenge = null;
        accountBusy = pollBusy = false;
    }

    private void RecheckPersonalProfile(int index)
    {
        var profile = personalProfiles[index];
        profile.Revision++;
        profile.NextRead = DateTime.UtcNow;
    }

    private static string Field(JsonElement data, string field) => data.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private void AccountAction(string action, string value = "", string method = "")
    {
        if (accountBusy)
            return;
        accountBusy = true;
        int gen = accountGeneration, index = accountPlatform;
        string source = Sources[index];
        bool save = remember;
        status = "正在联系" + Platforms[index] + "…";
        Run(() => MusicBridge.Account(source, action, value, method, save), data =>
        {
            if (gen != accountGeneration)
            {
                if (action is "cookie" or "sms/login" or "logout") RecheckPersonalProfile(index);
                return;
            }
            accountBusy = false;
            if (action == "sms/send")
            {
                status = "验证码已发送";
                return;
            }

            if (action == "qr")
            {
                qr = LoadTexture(Convert.FromBase64String(Field(data, "image")));
                challenge = Field(data, "challenge");
                nextPoll = DateTime.UtcNow.AddSeconds(2);
                qrMessage = "请扫描二维码并在手机上确认";
            }
            else
            {
                SetPersonalProfile(index, data);
                status = action == "logout" ? "已退出个人账号" : "个人账号已登录";
            }

            if (tab == 4)
                refresh = true;
        }, error =>
        {
            if (gen != accountGeneration)
                return;
            accountBusy = false;
            status = error;
            if (tab == 4 && action != "sms/send")
                refresh = true;
        });
    }

    private void PollAccount()
    {
        if (window == null || tab != 4 || accountPane != AccountPane.Personal ||
            challenge == null || pollBusy || DateTime.UtcNow < nextPoll)
            return;
        pollBusy = true;
        int index = accountPlatform;
        string source = Sources[index], handle = challenge;
        bool save = remember;
        int gen = accountGeneration;
        Run(() => MusicBridge.Account(source, "poll", handle, "", save), data =>
        {
            string state = Field(data, "state");
            if (gen != accountGeneration)
            {
                if (state == "authorized") RecheckPersonalProfile(index);
                return;
            }
            pollBusy = false;
            nextPoll = DateTime.UtcNow.AddSeconds(2);
            string next = state switch
            {
                "confirm" => "请在手机上确认登录",
                "verify_required" => "平台要求额外验证",
                "expired" => "二维码已过期，请重新扫码",
                "cancelled" => "已取消登录",
                "authorized" => "个人账号已登录",
                _ => "请扫描二维码并在手机上确认"
            };
            if (state is "expired" or "cancelled" or "authorized")
            {
                StopQr();
                if (state == "authorized") SetPersonalProfile(index, data);
                status = next;
                refresh = true;
            }
            else if (next != qrMessage || (state == "verify_required" && verificationUrl == null))
            {
                qrMessage = next;
                string url = Field(data, "verificationUrl");
                verificationUrl = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "music.163.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0 ? uri.ToString() : null;
                refresh = true;
            }
        }, error =>
        {
            if (gen != accountGeneration)
                return;
            pollBusy = false;
            nextPoll = DateTime.UtcNow.AddSeconds(5);
            status = error;
        });
    }

    private void OpenVerification()
    {
        if (verificationUrl != null)
            try
            {
                Process.Start(new ProcessStartInfo(verificationUrl) { UseShellExecute = true })?.Dispose();
            }
            catch
            {
                status = "请在平台 App 内完成验证";
            }
    }
}
