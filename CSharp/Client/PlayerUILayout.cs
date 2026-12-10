using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ModernMusic;
public sealed partial class PlayerUI
{
    private static RectTransform Rect(GUIComponent parent, float x, float y, float w, float h) => new RectTransform(new Vector2(w, h), parent.RectTransform)
    {
        RelativeOffset = new Vector2(x, y)
    };
    private static void DrawSquare(SpriteBatch sb, Rectangle bounds, Texture2D texture)
    {
        if (texture == null)
            return;
        int side = Math.Min(bounds.Width, bounds.Height);
        var target = new Rectangle(bounds.Center.X - side / 2, bounds.Center.Y - side / 2, side, side);
        sb.Draw(texture, target, Color.White);
    }

    private GUIComponent stage;
    private GUITextBlock artistLabel, previousLyric, translationLabel, nextLyric, durationLabel;
    private GUITextBox mainBox;
    private string mainQuery = "";
    private int mainKind, oldTheme, queuePage;
    private readonly float[] ribbon = new float[64];
    private static readonly float[] MarkHeights =
    {
        .82f,
        .47f,
        .29f,
        .66f
    };
    private DateTime lastWave;
    private static float GameUiScale => Math.Max(.25f, GUI.IntScale(100) / 100f);
    private float panelScale = 1f;
    private float SkinScale => panel == null ? GameUiScale : panelScale;
    private float HudSkinScale => GameUiScale * prefs.HudScale;
    private float SkinScaleFor(GUIComponent item) =>
        BelongsTo(item, hud) || BelongsTo(item, miniRoot) || BelongsTo(item, hudQueue) ? HudSkinScale : SkinScale;

    private Color Tint(string role) => PlayerSkin.ColorOf(prefs.Theme, role, cover == null ? null : coverAccent);
    private static GUIComponent Region(RectTransform r) => new GUIFrame(r, style: null)
    {
        CanBeFocused = false
    };
    private GUITextBlock TextAt(GUIComponent parent, float x, float y, float w, float h, string text,
        string role = "text", Alignment alignment = Alignment.CenterLeft, bool large = false)
    {
        var label = Label(parent, x, y, w, h, text, large);
        label.TextAlignment = alignment;
        label.TextColor = Tint(role);
        return label;
    }

    private static GUIButton NativeHit(RectTransform rect, Action act, string tip = "")
    {
        var hit = new GUIButton(rect, style: "GUIButtonFreeScale")
        {
            Color = Color.Transparent,
            HoverColor = Color.Transparent,
            PressedColor = Color.Transparent,
            SelectedColor = Color.Transparent,
            ToolTip = tip,
            OnClicked = (_, _) =>
            {
                act();
                return true;
            }
        };
        ClearFace(hit.Frame);
        hit.Frame.AutoDraw = false;
        return hit;
    }

    private void Glyph(GUIComponent parent, float x, float y, float w, float h, string icon, string role)
    {
        new GUICustomComponent(Rect(parent, x, y, w, h), (sb, c) => PlayerSkin.Icon(sb, c.Rect, prefs.Theme, icon, Tint(role), SkinScale), null)
        {
            CanBeFocused = false
        };
    }

    private void Open()
    {
        if (window != null)
            return;
        window = Surface(new RectTransform(Vector2.One, GUI.Canvas), "scrim");
        panel = Surface(new RectTransform(Vector2.One, window.RectTransform, Anchor.Center), "panel");
        tab = 0;
        managingQueues = false;
        BuildPage();
    }

    private void Close()
    {
        if (window == null)
            return;
        if (editor != null)
            EndHudEditor(true);
        if (tab == 5)
            Save();
        if (mainBox != null)
            mainQuery = mainBox.Text;
        if (GUI.KeyboardDispatcher.Subscriber is GUITextBox tb && BelongsTo(tb, window))
            tb.Deselect();
        LeaveAccounts();
        CloseQueueConfirmation();
        Detach(window);
        window = panel = body = null;
        ClearPageReferences();
        personalSelection.Clear();
        roomSelection.Clear();
        captureKey = null;
    }

    private void ClearPageReferences()
    {
        if (roomQueueList != null) roomQueueScroll = roomQueueList.ScrollBar.BarScroll;
        roomQueueList = null;
        trackList = null;
        ResetQueueRows();
        searchOverlay = null;
        searchRows.Clear();
        searchQueueKeys.Clear();
        multiCountLabel = null;
        selectionSubmit = null;
        nowLabel = lyricLabel = statusLabel = clockLabel = artistLabel = previousLyric = translationLabel = nextLyric = durationLabel = null;
        playButton = null;
        platformAccountButton = null;
        playerIdentity = personalProfileLabel = null;
        personalProfilePicture = null;
        seekBar = null;
        mainBox = browseBox = roomBox = null;
        stage = null;
    }

    private static bool BelongsTo(GUIComponent item, GUIComponent container)
    {
        if (container == null) return false;
        for (var c = item; c != null; c = c.Parent)
            if (c == container)
                return true;
        return false;
    }

    private void Navigate(int next)
    {
        if (tab != next) CloseQueueConfirmation();
        if (tab == 4 && next != 4)
            LeaveAccounts();
        if (next == 5)
            oldTheme = prefs.Theme;
        if (next == 4 && tab != 4)
        {
            if (platform < BilibiliSource) SelectAccountPlatform(platform);
            if (SharedAccountsClient.Selected(AccountSource)) SetAccountPane(AccountPane.Source);
        }

        tab = next;
        refresh = true;
    }

    private void Back()
    {
        if (tab == 5)
            Save();
        managingQueues = false;
        Navigate(0);
    }

    private (Point Size, float Scale, float Text, float Heading) layoutViewport;
    private static (Point Size, float Scale, float Text, float Heading) LayoutMetrics(Rectangle screen) =>
        (screen.Size, GameUiScale, GUIStyle.Font.LineHeight, GUIStyle.SubHeadingFont.LineHeight);

    private void ResizePanel(Rectangle screen)
    {
        if (screen.Width <= 0 || screen.Height <= 0) return;
        layoutViewport = LayoutMetrics(screen);
        var dimensions = tab switch
        {
            3 => new Vector2(1280, 810),
            5 => new Vector2(1140, 520),
            4 or 6 => new Vector2(1100, 590),
            _ => new Vector2(1440, 820)
        };
        panelScale = Math.Min(layoutViewport.Scale, Math.Min(screen.Width * .94f / dimensions.X, screen.Height * .92f / dimensions.Y));
        panel.RectTransform.RelativeSize = new Vector2(dimensions.X * panelScale / screen.Width, dimensions.Y * panelScale / screen.Height);
    }

    private void UpdateViewport()
    {
        var screen = GUI.Canvas.Rect;
        if (screen.Width < 1 || screen.Height < 1 || layoutViewport == LayoutMetrics(screen)) return;
        layoutViewport = LayoutMetrics(screen);
        miniDirty = hudQueueDirty = searchRowsDirty = true;
        if (hud != null) BuildHud();
        if (panel == null) return;
        ResizePanel(screen);
        if (editor != null) BuildHudEditor();
        foreach (var box in panel.GetAllChildren<GUITextBox>())
            box.Padding = new Vector4(Math.Max(3, 6 * SkinScale), 0, Math.Max(3, 6 * SkinScale), 0);
        foreach (var label in panel.GetAllChildren<GUITextBlock>())
        {
            var font = label.Font;
            if (font == PlayerFonts.Title || font == PlayerFonts.Regular)
                label.TextScale = TypeScale(font, font == PlayerFonts.Title);
        }
        ResizePersonalQueue();
        ResizeTrackRows();
        FitLyrics();
    }

    private void BuildPage()
    {
        if (browseBox != null)
            query = browseBox.Text;
        if (mainBox != null)
            mainQuery = mainBox.Text;
        if (roomBox != null)
            roomQuery = roomBox.Text;
        if (GUI.KeyboardDispatcher.Subscriber is GUITextBox box && BelongsTo(box, panel))
            box.Deselect();
        ClearPageReferences();
        panel.ClearChildren();
        ResizePanel(GUI.Canvas.Rect);
        if (ShowsPlayer)
            BuildPlayer();
        else
            BuildSecondary();
        Paint();
    }

    private void BuildHeading(string title, string icon, bool back)
    {
        bool compact = tab is 4 or 5 or 6;
        float h = compact ? .14f : .083f;
        Surface(Rect(panel, .003f, .004f, .994f, h), "header").CanBeFocused = false;
        if (ShowsPlayer)
        {
            new GUICustomComponent(Rect(panel, .021f, .025f, .016f, .032f), (sb, c) =>
            {
                if (prefs.Theme >= 6)
                {
                    PlayerSkin.Draw(sb, c.Rect, prefs.Theme, "crest", CoverTint, SkinScale);
                    return;
                }

                for (int i = 0; i < MarkHeights.Length; i++)
                {
                    int h = Math.Max(1, (int)(MarkHeights[i] * c.Rect.Height));
                    GUI.DrawRectangle(sb, new Rectangle(c.Rect.X + i * c.Rect.Width / 4, c.Rect.Bottom - h, Math.Max(1, c.Rect.Width / 7), h), Tint("head_accent"), true);
                }
            }, null)
            {
                CanBeFocused = false
            };
        }
        else
            Glyph(panel, .018f, .012f, .025f, h - .016f, icon, "head_accent");
        TextAt(panel, .046f, .009f, back ? .715f : ShowsPlayer ? .204f : .72f, h - .013f, title, "head_text", large: true);
        if (back)
            IconButton(panel, .894f, .016f, .089f, h - .036f, "left", "返回", Back, style: "button");
    }

    private bool ShowsPlayer => !managingQueues && (tab == 0 || (tab == 1 && prefs.Layout == 1 && !toRoom));

    private void BuildPlayer()
    {
        BuildHeading("Modern Music", "music", false);
        playerIdentity = TextAt(panel, .253f, .012f, .237f, .058f, "", "head_muted", Alignment.CenterRight);
        bool library = prefs.Layout == 1;
        IconButton(panel, .507f, .013f, .131f, .055f, library ? "music" : "queue",
            library ? "双栏布局" : "曲库布局", () =>
            {
                prefs.Layout = library ? 0 : 1;
                Save();
                refresh = true;
            }, tooltip: library ? "切换至双栏布局" : "切换至曲库优先布局", style: "button");
        IconButton(panel, .652f, .013f, .094f, .055f, "group", "群组", () => Navigate(2), style: "button");
        IconButton(panel, .756f, .013f, .077f, .055f, "layout", "HUD", () => Navigate(3), style: "button");
        IconButton(panel, .842f, .012f, .045f, .059f, "palette", "", () => Navigate(5), tooltip: "外观");
        platformAccountButton = IconButton(panel, .891f, .012f, .044f, .059f, "account", "", () => Navigate(4), tooltip: "平台账号");
        IconButton(panel, .940f, .012f, .044f, .059f, "close", "", Close, tooltip: "关闭");

        BuildSearchControls(Region(Rect(panel, .016f, .098f, .968f, .062f)));
        if (library)
        {
            body = Region(Rect(panel, .016f, .180f, .593f, .559f));
            stage = Surface(Rect(panel, .625f, .180f, .359f, .559f), "stage");
            if (tab == 1)
                BuildBrowse(true);
            else
                BuildQueues();
            BuildListeningCard(stage);
            var transport = Surface(Rect(panel, .016f, .757f, .968f, .158f), "card");
            BuildTransport(transport, true);
        }
        else
        {
            stage = Surface(Rect(panel, .016f, .180f, .543f, .735f), "stage");
            BuildListeningCard(Region(Rect(stage, 0, 0, 1, .72f)));
            BuildTransport(Region(Rect(stage, .014f, .720f, .972f, .263f)), false);
            body = Region(Rect(panel, .575f, .180f, .409f, .735f));
            BuildQueues();
        }
        FitLyrics();
        Surface(Rect(panel, .016f, .931f, .968f, .0025f), "divider").CanBeFocused = false;
        statusLabel = TextAt(panel, .024f, .940f, tab == 1 ? .65f : .809f, .044f, "", "muted");
        if (tab == 1)
            IconButton(panel, .682f, .940f, .175f, .043f, "queue", "返回队列", Back, style: "button");
        Button(panel, .87f, .940f, .114f, .043f, "缓存管理", () => Navigate(6));
    }

    private void BuildListeningCard(GUIComponent parent)
    {
        new GUICustomComponent(Rect(parent, .12f, .038f, .76f, .367f), (batch, view) =>
        {
            int side = Math.Min(view.Rect.Width, view.Rect.Height);
            if (side <= 0) return;
            var target = new Rectangle(view.Rect.Center.X - side / 2, view.Rect.Center.Y - side / 2, side, side);
            PlayerSkin.Draw(batch, target, prefs.Theme, "slot", CoverTint, SkinScale);
            if (cover == null)
                PlayerSkin.Icon(batch, target, prefs.Theme, "music", Tint("muted") * .8f, Math.Max(1, side / 40f));
            else
                DrawAlbum(batch, target);
        }, null) { CanBeFocused = false };

        nowLabel = TextAt(parent, .04f, .423f, .92f, .087f, "", "text", Alignment.Center, true);
        artistLabel = TextAt(parent, .04f, .511f, .92f, .060f, "", "muted", Alignment.Center);
        previousLyric = TextAt(parent, .04f, .582f, .92f, .055f, "", "quiet", Alignment.Center);
        lyricLabel = LyricBlock(parent, .035f, .636f, .930f, .168f, true);
        translationLabel = LyricBlock(parent, .045f, .805f, .91f, .119f, false);
        nextLyric = TextAt(parent, .04f, .931f, .92f, .055f, "", "quiet", Alignment.Center);
    }

    private void FitLyrics()
    {
        if (lyricLabel == null || stage == null || previousLyric == null || nextLyric == null) return;
        var screen = GUI.Canvas.Rect;
        bool simple = screen.Height < 760 || screen.Width < 1040 || (prefs.TextSize == 2 && screen.Height < 950);
        previousLyric.Visible = nextLyric.Visible = !simple;
        // Keep the two-line current and translated lyrics above a stationary transport.
        lyricLabel.RectTransform.RelativeOffset = new Vector2(.035f, simple ? .580f : .636f);
        lyricLabel.RectTransform.RelativeSize = new Vector2(.930f, simple ? .227f : .168f);
        translationLabel.RectTransform.RelativeOffset = new Vector2(.045f, simple ? .802f : .805f);
        translationLabel.RectTransform.RelativeSize = new Vector2(.91f, simple ? .178f : .119f);
    }

    private sealed class LyricLayout(GUITextBlock upper, GUITextBlock lower, bool alignBottom)
    {
        internal readonly GUITextBlock Upper = upper, Lower = lower;
        internal readonly bool AlignBottom = alignBottom;
        internal string Source;
        internal int Width;
        internal float Scale;
    }

    private GUITextBlock LyricBlock(GUIComponent parent, float x, float y, float width, float height, bool current)
    {
        string role = current ? "text" : "muted";
        var block = TextAt(parent, x, y, width, height, "", role, Alignment.Center, current);
        block.AutoDraw = false;
        var upper = TextAt(block, 0, 0, 1, .5f, "", role, Alignment.Center, current);
        var lower = TextAt(block, 0, .5f, 1, .5f, "", role, Alignment.Center, current);
        block.UserData = new LyricLayout(upper, lower, current);
        return block;
    }

    private static void SetLyricText(GUITextBlock label, string source)
    {
        if (label?.UserData is not LyricLayout layout) return;
        source ??= "";
        int width = label.Rect.Width;
        float scale = label.TextScale;
        if (layout.Source == source && layout.Width == width && layout.Scale == scale) return;
        layout.Source = source;
        layout.Width = width;
        layout.Scale = scale;
        // Use the same private font as the visible labels, including its CJK fallback.
        var face = label.Font.GetFontForStr(source);
        float available = Math.Max(1, width - 1) / Math.Max(.01f, scale);
        string wrapped = source.Length == 0 || width < 2 ? source : face.WrapText(source.Replace("\r", ""), available);
        string[] lines = wrapped.Split('\n');
        string first = lines[0], second = lines.Length > 1 ? lines[1].TrimEnd() : "";
        if (lines.Length > 2)
        {
            int[] offsets = StringInfo.ParseCombiningCharacters(second);
            for (int i = offsets.Length - 1; i >= 0 && face.MeasureString(second + "…").X > available; i--)
                second = second[..offsets[i]].TrimEnd();
            second += "…";
        }
        label.Text = second.Length == 0 ? first : first + "\n" + second;
        bool lowerOnly = layout.AlignBottom && second.Length == 0;
        layout.Upper.Text = lowerOnly ? "" : first;
        layout.Lower.Text = lowerOnly ? first : second;
    }

    private void BuildTransport(GUIComponent parent, bool wide)
    {
        float timeWidth = wide ? .073f : .103f;
        float railWidth = 1 - 2 * timeWidth;
        new GUICustomComponent(Rect(parent, timeWidth, .015f, railWidth, .184f), DrawWaveform, null)
        {
            CanBeFocused = false
        };
        clockLabel = TextAt(parent, 0, .189f, timeWidth - .011f, .281f, "", "muted", Alignment.CenterRight);
        durationLabel = TextAt(parent, 1 - timeWidth + .011f, .189f, timeWidth - .011f, .281f, "", "muted");
        seekBar = Slider(parent, timeWidth, .166f, railWidth, .329f, 0,
            v => Seek(v * (MusicPlayer.Duration > 0 ? MusicPlayer.Duration : PlayingTrack?.Duration ?? 0)));

        bool inRoom = RoomsClient.Joined;
        bool control = !inRoom || RoomsClient.CanControl;
        string permission = "需要 DJ 权限";
        seekBar.Enabled = control;
        seekBar.ToolTip = control ? inRoom ? "调整全组播放进度" : "调整进度" : permission;
        int mode = inRoom ? Math.Max(0, Array.IndexOf(RoomModes, RoomsClient.Mode)) : PlaybackQueue.Mode;
        string[] icons = { "order", "repeat_one", "repeat", "shuffle" };
        // Keep the transport hit areas independent of the glyph size.
        float modeX = wide ? .031f : .014f;
        float step = wide ? .054f : .091f;
        IconButton(parent, modeX, .505f, step, .450f, icons[mode], "", () =>
        {
            if (inRoom)
                RoomsClient.Command("mode", RoomModes[(mode + 1) % 4]);
            else
            {
                PlaybackQueue.Mode = (PlaybackQueue.Mode + 1) % 4;
                Save();
            }
            refresh = true;
        }, control, control ? ModeNames[mode] : permission, "bare");
        IconButton(parent, modeX + step, .505f, step, .450f, "stop", "", Stop, control,
            control ? inRoom ? "停止全组播放" : "停止" : permission, "bare");

        float primary = inRoom ? (wide ? .135f : .199f) : step;
        float playLeft = .5f - primary / 2;
        IconButton(parent, playLeft - step - .008f, .505f, step, .450f, "previous", "", () => Skip(-1),
            control, control ? inRoom ? "为全组播放上一首" : "上一首" : permission, "bare");
        string caption = inRoom ? control ? (RoomsClient.State == "playing" ? "全组暂停" : "全组播放") :
            (LocalMuted ? "恢复收听" : "本机静音") : "";
        playButton = IconButton(parent, playLeft, .502f, primary, .469f, control ? "play" : "volume", caption,
            control ? TogglePlay : ToggleLocalMute, tooltip: control ? ScopePauseTip : caption, style: inRoom ? "primary" : "solid");
        IconButton(parent, playLeft + primary + .008f, .505f, step, .450f, "next", "", () => Skip(1),
            control, control ? inRoom ? "为全组切歌" : "下一首" : permission, "bare");

        float volumeStart = wide ? .753f : .708f;
        float speakerWidth = wide ? .052f : .061f;
        IconButton(parent, volumeStart, .505f, speakerWidth, .450f, VolumeIcon, "", ToggleLocalMute,
            tooltip: LocalMuted ? "恢复本机音量" : "本机静音", style: LocalMuted ? "selected" : "bare");
        float sliderX = volumeStart + speakerWidth + .006f;
        if (inRoom)
            TextAt(parent, sliderX, .483f, .978f - sliderX, .191f, "我的音量", "muted", Alignment.Center);
        float volumeY = inRoom ? .67f : .505f;
        var volume = Slider(parent, sliderX, volumeY, .978f - sliderX, .955f - volumeY, prefs.Volume, v =>
        {
            MusicPlayer.Volume = prefs.Volume = v;
            Save();
        }, v => MusicPlayer.Volume = prefs.Volume = v);
        volume.ToolTip = "我的音量，仅影响本机";
    }

    private void DrawAlbum(SpriteBatch sb, Rectangle target)
    {
        if (prefs.Theme >= 5)
        {
            DrawSquare(sb, target, cover);
            return;
        }

        // Crop square from the center and clip the rounded corners in the existing sprite batch.
        int sourceSide = Math.Min(cover.Width, cover.Height);
        int sourceX = (cover.Width - sourceSide) / 2, sourceY = (cover.Height - sourceSide) / 2;
        int radius = Math.Max(1, target.Width / 9);
        void Strip(int y, int height, int inset)
        {
            int srcLeft = sourceX + inset * sourceSide / target.Width, srcTop = sourceY + y * sourceSide / target.Height;
            int srcRight = sourceX + (target.Width - inset) * sourceSide / target.Width, srcBottom = sourceY + (y + height) * sourceSide / target.Height;
            sb.Draw(cover, new Rectangle(target.X + inset, target.Y + y, target.Width - 2 * inset, height), new Rectangle(srcLeft, srcTop, Math.Max(1, srcRight - srcLeft), Math.Max(1, srcBottom - srcTop)), Color.White);
        }

        for (int y = 0; y < radius; y++)
        {
            float d = radius - y - .5f;
            int inset = (int)MathF.Round(radius - MathF.Sqrt(radius * radius - d * d));
            Strip(y, 1, inset);
            Strip(target.Height - 1 - y, 1, inset);
        }

        if (target.Height > 2 * radius)
            Strip(radius, target.Height - 2 * radius, 0);
    }

    private void DrawWaveform(SpriteBatch sb, GUICustomComponent element)
    {
        var samples = MusicPlayer.Waveform;
        var r = element.Rect;
        if (seekBar != null)
        {
            var (left, right) = PlayerSkin.SliderTravel(seekBar);
            r.X = left;
            r.Width = right - left;
        }
        if (r.Width <= 0) return;
        int count = ribbon.Length;
        var quiet = Tint("quiet");
        var accent = Accent;
        var now = DateTime.UtcNow;
        float dt = (float)Math.Clamp((now - lastWave).TotalSeconds, 0, .1);
        lastWave = now;
        float spacing = (float)r.Width / count;
        for (int i = 0; i < count; i++)
        {
            float sample = samples.Count > 0 ? samples[Math.Min(samples.Count - 1, i * samples.Count / count)] : 0;
            ribbon[i] += (sample - ribbon[i]) * (1 - MathF.Exp(-dt / (sample > ribbon[i] ? .055f : .160f)));
            float level = Math.Clamp(ribbon[i], 0, 1) * (.35f + .65f * MathF.Sin(MathF.PI * (i + .5f) / count));
            int h = Math.Max(2, (int)(2 + level * (r.Height - 2)));
            int width = Math.Max(1, (int)Math.Min(3 * SkinScale, spacing * .50f));
            var bar = new Rectangle(r.Left + (int)((i + .5f) * spacing - width * .5f), r.Center.Y - h / 2, width, h);
            GUI.DrawRectangle(sb, bar, Color.Lerp(quiet, accent, .45f + .55f * level) * (.40f + .6f * level), true);
        }
    }

    private void BuildSecondary()
    {
        string title = managingQueues && tab == 0 ? "我的播放队列" : tab switch
        {
            1 => IsFileSource(platform) ? "浏览音频" : "搜索" + Platforms[platform],
            2 => RoomsClient.Joined ? RoomsClient.RoomName + " · 一起听" : "听歌群组",
            3 => "HUD 与快捷键",
            4 => Platforms[accountPlatform] + "账号",
            5 => "外观",
            6 => "缓存管理",
            _ => "播放队列"
        };
        string icon = tab switch
        {
            1 => IsFileSource(platform) ? "music" : "search",
            2 => "group",
            3 => "layout",
            4 => "account",
            5 => "palette",
            6 => "clear",
            _ => "queue"
        };
        BuildHeading(title, icon, tab != 5);
        body = Region(Rect(panel, .019f, tab == 5 ? .156f : tab is 4 or 6 ? .144f : .091f, .962f, tab == 5 ? .82f : tab is 4 or 6 ? .763f : .838f));
        switch (tab)
        {
            case 0:
                BuildQueues();
                break;
            case 1:
                BuildBrowse();
                break;
            case 2:
                BuildRooms();
                break;
            case 3:
                BuildSettings();
                break;
            case 4:
                BuildAccount();
                break;
            case 5:
                BuildThemes();
                break;
            case 6:
                BuildCache();
                break;
        }

        if (tab != 5)
            statusLabel = TextAt(panel, .021f, .943f, .958f, .035f, "", "muted");
    }

    private void BuildThemes()
    {
        string[] notes =
        {
            "强调色和播放区的光晕随封面主色变化。",
            "黑胶唱片色调，搭配金色细节。",
            "深蓝色背景与柔和的蓝紫色高光。",
            "浅色背景与莓红色点缀。",
            "清浅的绿色与薄荷色控件。",
            "硬边像素面板与绿色进度条。",
            "黄铜边框与木质面板。",
            "浅灰色终端与紫色控件。",
            "羊皮纸背景与镀金边框。",
            "星幕背景与大理石镶边。"
        };
        for (int i = 0; i < ThemeNames.Length; i++)
        {
            int theme = i;
            var tile = new GUICustomComponent(Rect(body, (i % 5) * .202f, .015f + (i / 5) * .317f, .187f, .294f), (sb, c) =>
            {
                var r = c.Rect;
                Color a = PlayerSkin.ColorOf(theme, "accent", cover == null ? null : coverAccent);
                PlayerSkin.Draw(sb, r, theme, "stage", cover == null ? null : coverAccent, SkinScale);
                Rectangle Block(float x, float y, float w, float h) => new(r.X + (int)(r.Width * x), r.Y + (int)(r.Height * y), (int)(r.Width * w), (int)(r.Height * h));
                var disc = Block(.06f, .11f, .30f, .47f);
                if (theme == 0 && cover != null)
                    DrawSquare(sb, disc, cover);
                else
                    GUI.DrawRectangle(sb, disc, a * .85f, true);
                GUI.DrawRectangle(sb, Block(.43f, .15f, .33f, .046f), PlayerSkin.ColorOf(theme, "text"), true);
                GUI.DrawRectangle(sb, Block(.43f, .26f, .21f, .035f), PlayerSkin.ColorOf(theme, "muted"), true);
                GUI.DrawRectangle(sb, Block(.43f, .49f, .43f, .026f), PlayerSkin.ColorOf(theme, "quiet"), true);
                GUI.DrawRectangle(sb, Block(.43f, .49f, .25f, .026f), a, true);
                if (theme == prefs.Theme)
                    GUI.DrawRectangle(sb, r, a, false, thickness: Math.Max(2, SkinScale));
            }, null)
            {
                CanBeFocused = false
            };
            var name = Label(tile, .08f, .67f, .82f, .26f, ThemeNames[i]);
            name.TextColor = PlayerSkin.ColorOf(i, "text", cover == null ? null : coverAccent);
            NativeHit(Rect(tile, 0, 0, 1, 1), () =>
            {
                prefs.Theme = theme;
                Detach(hud);
                hud = null;
                refresh = true;
            }, ThemeNames[i]);
        }

        TextAt(body, .002f, .66f, .99f, .10f, notes[prefs.Theme], "muted");
        Button(body, .704f, .842f, .137f, .111f, "取消", () =>
        {
            prefs.Theme = oldTheme;
            Back();
        });
        IconButton(body, .853f, .842f, .145f, .111f, "", "完成", Back, style: "primary");
    }

    private void BuildCache()
    {
        TextAt(body, .025f, .12f, .95f, .09f, "封面与歌词", "text", large: true);
        TextAt(body, .025f, .22f, .94f, .075f, "重新读取当前曲目的封面和歌词。", "muted");
        Button(body, .027f, .34f, .30f, .084f, "重新载入", () =>
        {
            LoadDetails(PlayingTrack);
            status = "已重新载入曲目信息";
        }, PlayingTrack != null);
        TextAt(body, .025f, .52f, .95f, .09f, "服务器音频缓存", "text", large: true);
        TextAt(body, .025f, .62f, .94f, .075f, "已下载的共享音频会在下次播放时重新获取。", "muted");
        Button(body, .027f, .74f, .30f, .084f, "清理音频缓存", ClearAudioCache);
    }

    private void ClearAudioCache()
    {
        Run(() => System.Threading.Tasks.Task.FromResult(ClearCachedFiles()), count => status = "已清理 " + count + " 个缓存文件");
    }

    private static int ClearCachedFiles()
    {
        var dir = new System.IO.DirectoryInfo(System.IO.Path.Combine(MusicPaths.DataDirectory, "server-audio"));
        if (!dir.Exists || (dir.Attributes & System.IO.FileAttributes.ReparsePoint) != 0)
            return 0;
        int n = 0;
        foreach (var file in dir.EnumerateFiles())
        {
            if (!SharedAudioWire.ValidId(file.Name) || !SharedAudioWire.SafeFile(file))
                continue;
            try
            {
                file.Delete();
                n++;
            }
            catch (System.IO.IOException)
            {
            }
        }

        return n;
    }

    private void ChangeSettings(Action change)
    {
        change();
        Save();
        ClearHud();
        refresh = true;
    }

    private static readonly string[] KeyActions =
    {
        "open",
        "play",
        "next",
        "stop",
        "hud",
        "mute"
    };
    private static readonly string[] KeyNames =
    {
        "打开播放器",
        "播放 / 暂停",
        "下一首",
        "停止",
        "显示歌词 HUD",
        "本机静音 / 恢复"
    };
    private static readonly string[] ModifierNames = { "", "Ctrl+", "Shift+", "Ctrl+Shift+", "Alt+", "Ctrl+Alt+", "Shift+Alt+", "Ctrl+Shift+Alt+" };
    private static string Modifiers() => ModifierNames[(PlayerInput.IsCtrlDown() ? 1 : 0) |
        (PlayerInput.IsShiftDown() ? 2 : 0) | (PlayerInput.IsAltDown() ? 4 : 0)];
    private bool Hit(string action)
    {
        if (!prefs.Keys.TryGetValue(action, out string binding) || string.IsNullOrEmpty(binding))
            return false;
        int cut = binding.LastIndexOf('+') + 1;
        return binding.AsSpan(0, cut).SequenceEqual(Modifiers()) && Enum.TryParse(binding.AsSpan(cut), out Keys key) && PlayerInput.KeyHit(key);
    }

    private void CaptureBinding()
    {
        foreach (var key in PlayerInput.GetKeyboardState.GetPressedKeys())
        {
            if (!PlayerInput.KeyHit(key) || key is Keys.LeftControl or Keys.RightControl or Keys.LeftShift or Keys.RightShift or Keys.LeftAlt or Keys.RightAlt)
                continue;
            if (key != Keys.Escape)
            {
                var binding = key == Keys.Back && captureKey != "open" ? "" : Modifiers() + key;
                if (prefs.Keys.Any(k => k.Key != captureKey && k.Value == binding && binding.Length > 0))
                {
                    status = "该组合键已被播放器使用";
                    return;
                }

                prefs.Keys[captureKey] = binding;
                Save();
            }

            captureKey = null;
            refresh = true;
            return;
        }
    }

    private void BuildSettings()
    {
        var appearance = Surface(Rect(body, 0, .014f, .53f, .976f), "card");
        var controls = Surface(Rect(body, .546f, .014f, .454f, .976f), "card");
        TextAt(appearance, .04f, .017f, .92f, .08f, "播放信息", "text", large: true);
        TextAt(controls, .04f, .017f, .92f, .08f, "快捷键", "text", large: true);
        Surface(Rect(appearance, .04f, .104f, .92f, .003f), "divider").CanBeFocused = false;
        Surface(Rect(controls, .04f, .104f, .92f, .003f), "divider").CanBeFocused = false;
        GUIComponent section = appearance;
        int index = 0;
        void Setting(string label, string option, Action click)
        {
            var row = Region(Rect(section, .038f, .124f + .084f * index++, .924f, .072f));
            TextAt(row, 0, 0, .46f, 1, label);
            Button(row, .473f, .025f, .526f, .95f, option, click);
        }

        Setting("外观主题", ThemeNames[prefs.Theme], () => Navigate(5));
        Setting("游戏内播放信息", prefs.Hud ? "显示" : "隐藏", () => ChangeSettings(() => prefs.Hud = !prefs.Hud));
        string[] corners =
        {
            "左下角",
            "右下角",
            "左上角",
            "右上角"
        };
        Setting("播放信息位置", prefs.HudX < 0 ? corners[prefs.HudCorner] : "自定义", () => ChangeSettings(() =>
        {
            prefs.HudCorner = (prefs.HudCorner + 1) % 4;
            prefs.HudX = prefs.HudY = -1;
        }));
        Setting("HUD 预览", "预览并调整", BeginHudEditor);
        Setting("封面", prefs.HudCover ? "显示" : "隐藏", () => ChangeSettings(() => prefs.HudCover = !prefs.HudCover));
        Setting("歌词", prefs.HudLyrics ? "显示" : "隐藏", () => ChangeSettings(() => prefs.HudLyrics = !prefs.HudLyrics));
        Setting("译词", prefs.Translation ? "显示" : "隐藏", () => ChangeSettings(() => prefs.Translation = !prefs.Translation));
        Setting("进度条", prefs.HudProgress ? "显示" : "隐藏", () => ChangeSettings(() => prefs.HudProgress = !prefs.HudProgress));
        Setting("背景不透明度", (int)(prefs.HudOpacity * 100) + "%", () => ChangeSettings(() => prefs.HudOpacity = prefs.HudOpacity >= 1 ? .25f : Math.Min(1, prefs.HudOpacity + .15f)));
        Setting("播放信息大小", HudScaleText, BeginHudEditor);
        section = controls;
        index = 0;
        for (int i = 0; i < KeyActions.Length; i++)
        {
            string key = KeyActions[i];
            string binding = prefs.Keys.GetValueOrDefault(key, "");
            Setting(KeyNames[i], captureKey == key ? "按下组合键…" : binding.Length == 0 ? "未绑定" : binding, () =>
            {
                captureKey = key;
                status = "按下新按键，Esc 取消，退格可清除可选绑定";
                refresh = true;
            });
        }

        Surface(Rect(controls, .04f, .634f, .92f, .003f), "divider").CanBeFocused = false;
        TextAt(controls, .038f, .669f, .28f, .072f, "界面字号");
        string[] sizes = { "紧凑", "标准", "大字" };
        for (int i = 0; i < sizes.Length; i++)
        {
            int size = i;
            IconButton(controls, .325f + .216f * i, .669f, .207f, .072f, "", sizes[i],
                () => ChangeSettings(() => prefs.TextSize = size),
                style: prefs.TextSize == size ? "selected" : "button");
        }
        index = 8;
        Setting("回合迷你播放条", prefs.MiniInRound ? "开启" : "关闭", () => ChangeSettings(() => prefs.MiniInRound = !prefs.MiniInRound));
        IconButton(controls, .038f, .899f, .924f, .072f, "layout", "预览迷你播放条",
            PreviewMini, tooltip: "拖动封面移动，滚轮缩放", style: "button");
    }
}
