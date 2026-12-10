using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using ModernMusic;

internal static class UiTest
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string directory);

    private sealed class GameContext(string game, string mod) : AssemblyLoadContext
    {
        protected override Assembly Load(AssemblyName name)
        {
            if ((name.Name == "System" || name.Name.StartsWith("System.") || name.Name.StartsWith("Microsoft.Win32.")) &&
                name.Version.Major <= 8) return null;
            string path = name.Name == "ModernMusic" ? Path.Combine(mod, "Windows", "Client", "ModernMusic.dll")
                : Path.Combine(game, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    private static void Main(string[] args)
    {
        string game = args[0], mod = args[1], work = args[2];
        SetDllDirectory(game);
        Directory.SetCurrentDirectory(work);
        try
        {
            var scene = new GameContext(game, mod).LoadFromAssemblyPath(typeof(UiTest).Assembly.Location)
                .GetType("UiScene", true);
            scene.GetMethod("Run").Invoke(null, new object[] { game, mod, work, int.Parse(args[3]), int.Parse(args[4]) });
        }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
    }
}

internal static class UiScene
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public |
                                       BindingFlags.Instance | BindingFlags.Static;
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr hwnd);
    private static int Width, Height;
    private static void Static(Type t, string field, object value) => t.GetField(field, Flags).SetValue(null, value);
    private static object Get(object o, string field) => o.GetType().GetField(field, Flags).GetValue(o);
    private static void Set(object o, string field, object value) => o.GetType().GetField(field, Flags).SetValue(o, value);
    private static void Call(object o, string method, params object[] args) =>
        o.GetType().GetMethod(method, Flags).Invoke(o, args);

    public static void Run(string game, string mod, string work, int width, int height)
    {
        Width = width;
        Height = height;
        IntPtr hwnd = CreateWindowExW(0, "STATIC", "Modern Music offscreen test", 0, 0, 0, Width, Height, 0, 0, 0, 0);
        if (hwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            using var device = new GraphicsDevice(GraphicsAdapter.DefaultAdapter, GraphicsProfile.HiDef,
                new PresentationParameters { BackBufferWidth = Width, BackBufferHeight = Height,
                    DeviceWindowHandle = hwnd, DepthStencilFormat = DepthFormat.Depth24Stencil8 });
            Console.WriteLine("Graphics adapter: " + device.Adapter.Description);
            Render(device, mod, work);
        }
        finally { DestroyWindow(hwnd); }
    }

    private static void Render(GraphicsDevice device, string mod, string output)
    {
        var plugin = typeof(PlayerUI).Assembly;
        var engine = typeof(GameMain).Assembly;
        var data = Activator.CreateInstance(engine.GetType("Barotrauma.PluginData", true), Flags, null, new object[] { plugin, null }, null);
        var network = Activator.CreateInstance(engine.GetType("Barotrauma.Plugins.ImplGameNetwork", true), Flags,
            null, new object[] { data, plugin }, null);
        network.GetType().GetMethod("RegisterNetworkHeaders").MakeGenericMethod(plugin.GetType("ModernMusic.RoomHeader", true))
            .Invoke(network, null);
        var accounts = plugin.GetType("ModernMusic.SharedAccountsClient", true);
        accounts.GetMethod("Init", Flags).Invoke(null, new[] { network });
        accounts.GetMethod("Dispose", Flags).Invoke(null, null);
        Type paths = plugin.GetType("ModernMusic.MusicPaths", true);
        paths.GetProperty("DataDirectory", Flags).SetValue(null, Path.Combine(output, "profiles", Guid.NewGuid().ToString("N")));
        paths.GetProperty("ModDirectory", Flags).SetValue(null, mod);
        var player = new PlayerUI();
        var main = (GameMain)RuntimeHelpers.GetUninitializedObject(typeof(GameMain));
        Type platformType = typeof(Game).Assembly.GetType("Microsoft.Xna.Framework.SdlGamePlatform", true);
        object platform = RuntimeHelpers.GetUninitializedObject(platformType);
        platformType.BaseType.GetField("_isActive", Flags).SetValue(platform, true);
        typeof(Game).GetField("Platform", Flags).SetValue(main, platform);
        var manager = (GraphicsDeviceManager)RuntimeHelpers.GetUninitializedObject(typeof(GraphicsDeviceManager));
        typeof(GraphicsDeviceManager).GetField("_graphicsDevice", Flags).SetValue(manager, device);
        typeof(Game).GetField("_graphicsDeviceService", Flags).SetValue(main, manager);
        Static(typeof(GameMain), "<Instance>k__BackingField", main);
        Static(typeof(GameMain), "<GraphicsDeviceManager>k__BackingField", manager);
        Static(typeof(GameMain), "<MainThread>k__BackingField", Thread.CurrentThread);
        Static(typeof(GameMain), "<GraphicsWidth>k__BackingField", Width);
        Static(typeof(GameMain), "<GraphicsHeight>k__BackingField", Height);
        Static(typeof(PlayerInput), "allowInput", true);
        var config = typeof(GameSettings).GetNestedType("Config", Flags);
        object settings = config.GetMethod("GetDefault", Flags).Invoke(null, null);
        Static(typeof(GameSettings), "currentConfig", settings);
        var dispatcher = typeof(GUI).GetProperty("KeyboardDispatcher", Flags).PropertyType;
        Static(typeof(GUI), "<KeyboardDispatcher>k__BackingField", RuntimeHelpers.GetUninitializedObject(dispatcher));
        typeof(GUI).Assembly.GetType("Barotrauma.TextureLoader", true).GetMethod("Init", Flags).Invoke(null, new object[] { device, false });
        GUI.Init();
        var package = (ContentPackage)Activator.CreateInstance(typeof(CorePackage), Flags, null,
            new object[] { XDocument.Parse("<ContentPackage name='UI Test' corepackage='true' />"),
                Path.Combine(output, "ui-test-package.xml") }, null);
        var style = (UIStyleFile)Activator.CreateInstance(typeof(UIStyleFile), Flags, null,
            new object[] { package, ContentPath.FromRaw(package, "Content/UI/style.xml") }, null);
        style.LoadFile();
        var debug = typeof(GUI).Assembly.GetType("Barotrauma.DebugConsole", true);
        var startupMessages = ((System.Collections.IEnumerable)debug.GetField("queuedMessages", Flags).GetValue(null))
            .Cast<object>().Select(line => line.GetType().GetField("Text", Flags)?.GetValue(line)?.ToString() ?? line.ToString())
            .ToArray();
        File.WriteAllLines(Path.Combine(output,"bootstrap.log"),startupMessages);
        if (startupMessages.Any(text => text.Contains("not found!", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("A vanilla skin asset is missing. See bootstrap.log.");
        Static(debug, "isOpen", false);
        // Dispatch keyboard and pointer input to the test process's actual Barotrauma input
        // state. This never moves the desktop pointer or sends messages to another window.
        var prefs = Get(player, "prefs");
        var keys = (Dictionary<string,string>)prefs.GetType().GetProperty("Keys", Flags).GetValue(prefs);
        string[] binding = keys["open"].Split('+');
        Keys[] chord = binding.Select(k => k switch
        {
            "Ctrl" => Keys.LeftControl, "Shift" => Keys.LeftShift, "Alt" => Keys.LeftAlt, _ => Enum.Parse<Keys>(k)
        }).ToArray();
        Static(typeof(PlayerInput), "oldKeyboardState", new KeyboardState());
        Static(typeof(PlayerInput), "keyboardState", new KeyboardState(chord));
        player.Update();
        if (Get(player, "window") == null) throw new Exception($"Production shortcut {keys["open"]} not accepted. " +
            $"Active={GameMain.WindowActive} ctrl={PlayerInput.IsCtrlDown()} " +
            $"hit={player.GetType().GetMethod("Hit", Flags).Invoke(player, new object[] { "open" })} pause={GUI.PauseMenuOpen} " +
            $"console={typeof(PlayerUI).Assembly.GetType("ModernMusic.ModernMusicPlugin").GetProperty("ConsoleIsOpen", Flags).GetValue(null)} "+
            $"subscriber={GUI.KeyboardDispatcher.Subscriber} capture={Get(player, "captureKey")}");
        Static(typeof(PlayerInput), "oldKeyboardState", new KeyboardState(chord));
        Static(typeof(PlayerInput), "keyboardState", new KeyboardState());
        var window = (GUIComponent)Get(player, "window") ?? throw new Exception("Production keyboard binding did not open the player");
        Demo(player, prefs, device);
        using var target = new RenderTarget2D(device, Width, Height, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8);
        using var batch = new SpriteBatch(device);
        var colors = new Color[Width * Height];
        string Snapshot(string name, params GUIComponent[] roots)
        {
            if (roots.Length == 0) roots = new[] { window };
            for (int i = 0; i < 2; i++)
            {
                GUI.ClearUpdateList();
                foreach (var root in roots) root.AddToGUIUpdateList();
                GUI.Update(1f/60);
            }
            device.SetRenderTarget(target);
            device.Clear(new Color(25, 31, 37));
            batch.Begin();
            var drawList = (IEnumerable<GUIComponent>)typeof(GUI).GetField("updateList", Flags).GetValue(null);
            var draw = typeof(GUIComponent).GetMethod("DrawAuto", Flags);
            foreach (var component in drawList) draw.Invoke(component,new object[] { batch });
            batch.End();
            device.SetRenderTarget(null);
            target.GetData(colors);
            if (name is "theme-00" or "library-layout") {
                AssertLyricPixels((GUITextBlock)Get(player,"lyricLabel"), "我们沿着潮汐走远", colors);
                AssertLyricPixels((GUITextBlock)Get(player,"translationLabel"), "We walk away along the tide", colors);
            }
            if (name is "shared-account-badge" or "shared-account-badge-unavailable")
            {
                Rectangle button = Find(window, "平台账号").Rect;
                var tint = player.GetType().GetMethod("Tint", Flags);
                var fill = (Color)tint.Invoke(player, new object[] { name == "shared-account-badge" ? "accent" : "error" });
                var ink = (Color)tint.Invoke(player, new object[] { "ink" });
                bool HasCornerColor(Color expected)
                {
                    for (int y = button.Center.Y; y < button.Bottom; y++)
                        for (int x = button.Center.X; x < button.Right; x++)
                            if (colors[y * Width + x] == expected) return true;
                    return false;
                }
                if (!HasCornerColor(fill) || !HasCornerColor(ink))
                    throw new Exception("The shared account mark did not render with its status color and glyph in the button corner.");
            }
            foreach (var root in roots)
            {
                var region = ReferenceEquals(root, window) ? (GUIComponent)Get(player, "panel") : root;
                if (!GUI.Canvas.Rect.Contains(region.Rect) || region.Rect.Width <= 0 || region.Rect.Height <= 0)
                    throw new Exception(name + " panel extends beyond canvas: " + region.Rect);
            }
            if (colors.Where((c,i) => i % 79 == 0).Distinct().Take(30).Count() < 30)
                throw new Exception(name + " rendered too few distinct colors");
            using var file = File.Create(Path.Combine(output, name + ".png"));
            target.SaveAsPng(file, Width, Height);
            if (name == "mini-queue")
            {
                Rectangle crop = Rectangle.Union(roots[0].Rect, roots[1].Rect);
                crop.Inflate(6,6);
                crop = Rectangle.Intersect(crop, new Rectangle(0,0,Width,Height));
                using var detail = new Texture2D(device,crop.Width,crop.Height);
                var detailPixels = new Color[crop.Width * crop.Height];
                for (int i = 0; i < crop.Height; i++)
                    Array.Copy(colors, (crop.Top+i)*Width+crop.Left, detailPixels,i*crop.Width,crop.Width);
                detail.SetData(detailPixels);
                using var detailFile = File.Create(Path.Combine(output,"mini-detail.png"));
                detail.SaveAsPng(detailFile,crop.Width,crop.Height);
            }
            return Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<Color>(colors)));
        }
        const int count = 7;
        var themeSetting = prefs.GetType().GetProperty("Theme", Flags);
        var seen = new HashSet<string>();
        for (int i = 0; i < 10; i++)
        {
            themeSetting.SetValue(prefs, i);
            Call(player, "BuildPage");
            if (!seen.Add(Snapshot($"theme-{i:00}"))) throw new Exception("Two themes produced identical output");
        }
        themeSetting.SetValue(prefs, 0);
        using (var guest = JsonDocument.Parse("""{"loggedIn":false}"""))
            Call(player, "SetPersonalProfile", 0, guest.RootElement);
        for (int tab = 0; tab < count; tab++)
        {
            player.GetType().GetField("tab", Flags).SetValue(player, tab);
            Call(player, "BuildPage");
            Snapshot($"page-{tab}");
            var buttons = Walk(window).OfType<GUIButton>().Where(b => b.Visible && b.OnClicked != null).ToArray();
            if (buttons.Length == 0) throw new Exception("Page has no actions: " + tab);
            foreach (var b in buttons)
                if (b.Rect.Width < 1 || b.Rect.Height < 1)
                    throw new Exception($"Page {tab} has empty action {b.Text}: {b.Rect}");
        }
        var errors = ((System.Collections.IEnumerable)debug.GetField("queuedMessages", Flags).GetValue(null))
            .Cast<object>().Skip(startupMessages.Length).Select(line => line.GetType().GetField("Text",Flags)?.GetValue(line)?.ToString() ?? line.ToString()).Distinct().ToArray();
        File.WriteAllLines(Path.Combine(output,"render.log"),errors);
        if ((bool)debug.GetProperty("IsOpen",Flags).GetValue(null))
            throw new Exception("Rendering raised the game's error console: " + string.Join("\n", errors.TakeLast(6)));
        player.GetType().GetField("tab", Flags).SetValue(player, 0);
        Call(player, "BuildPage");
        // Reflow the already open player the same way the game handles a resolution
        // change. Preserve the input component (and its text), not just the panel ratio.
        var input = (GUITextBox)Get(player, "mainBox");
        input.Text = "深海";
        void Resize(int w, int h)
        {
            Static(typeof(GameMain), "<GraphicsWidth>k__BackingField", w);
            Static(typeof(GameMain), "<GraphicsHeight>k__BackingField", h);
            var updateCanvas = GUI.Canvas.GetType().GetMethod("RecalculateSize",Flags);
            updateCanvas.Invoke(updateCanvas.IsStatic ? null : GUI.Canvas, null);
            player.Update();
            var rect = ((GUIComponent)Get(player,"panel")).Rect;
            if (GUI.Canvas.Rect.Width != w || GUI.Canvas.Rect.Height != h || Math.Abs((double)rect.Width/rect.Height - 1440d/820d) > .009 ||
                !GUI.Canvas.Rect.Contains(rect) || !ReferenceEquals(input, Get(player,"mainBox")) || input.Text != "深海")
                throw new Exception($"Reflow failed at {w}×{h}: {rect}, canvas {GUI.Canvas.Rect}");
        }
        Resize(1280,720);
        if (((GUITextBlock)Get(player,"previousLyric")).Visible || ((GUITextBlock)Get(player,"nextLyric")).Visible)
            throw new Exception("The compact viewport left background lyric rows visible.");
        Resize(Width,Height);
        var standardLabel = (GUITextBlock)Get(player, "artistLabel");
        if (Math.Abs(standardLabel.Font.LineHeight * standardLabel.TextScale - GUIStyle.Font.LineHeight) > 1.5f)
            throw new Exception("The standard player text does not match the game font's line height.");
        TestVolumeSlider(player, window, prefs, "我的音量，仅影响本机");
        var queue = Get(player, "playingQueue");
        var mode = queue.GetType().GetProperty("Mode", Flags);
        int beforeMode = (int)mode.GetValue(queue);
        var modeNames = (string[])player.GetType().GetField("ModeNames", Flags).GetValue(null);
        Click(player, window, Walk(window).OfType<GUIButton>().Single(b => Caption(b, modeNames[beforeMode])));
        if ((int)mode.GetValue(queue) != (beforeMode + 1) % modeNames.Length)
            throw new Exception("Playback mode did not advance after its button received a click.");
        var tracks = (List<MusicTrack>)queue.GetType().GetProperty("Tracks", Flags).GetValue(queue);
        const int removeRow = 2;
        var expected = tracks.Where((track, index) => index != removeRow).Select(track => track.Id).ToArray();
        string playingId = ((MusicTrack)Get(player, "personalTrack")).Id;
        var crosses = Walk(window).OfType<GUIButton>().Where(b => Caption(b, "从队列中移除")).OrderBy(b => b.Rect.Y).ToArray();
        if (crosses.Length != Math.Min(tracks.Count, (int)Get(player, "queueRowsPerPage")))
            throw new Exception("Visible queue rows and removal controls do not correspond.");
        if (crosses[removeRow].Visible) throw new Exception("Inactive row exposed its remove button.");
        Click(player, window, crosses[removeRow]);
        if (!tracks.Select(track => track.Id).SequenceEqual(expected) || ((MusicTrack)Get(player, "personalTrack")).Id != playingId)
            throw new Exception("Removing row 3 changed another song, the queue order, or the current track.");
        Snapshot("queue-undo");
        Click(player, window, Find(window, "撤销"));
        if (tracks[removeRow].Title != "Starlight Avenue" || !tracks.Where((track, index) => index != removeRow).Select(t => t.Id).SequenceEqual(expected))
            throw new Exception("Undo failed to restore the original queue position.");
        TestQueueNavigation(player, window, prefs, queue, tracks);
        TestQueueSelection(player, window, prefs, tracks, () => Snapshot("queue-clear-confirmation"));
        Click(player,window,Walk(window).OfType<GUIButton>().First(b=>Caption(b,"外观")));
        if ((int)Get(player,"tab") != 5) throw new Exception("Appearance navigation failed");
        Click(player,window,Walk(window).OfType<GUIButton>().First(b=>Caption(b,"OreUI")));
        if ((int)themeSetting.GetValue(prefs) != 5) throw new Exception("Theme tile did not change the active appearance");
        Click(player,window,Walk(window).OfType<GUIButton>().First(b=>Caption(b,"完成")));
        var roomButton = Walk(window).OfType<GUIButton>().First(b => Caption(b, "群组"));
        Click(player, window, roomButton);
        if ((int)Get(player, "tab") != 2) throw new Exception("Room navigation did not receive the click");
        if (Get(player,"body") == null)
        {
            var lines = ((System.Collections.IEnumerable)debug.GetField("queuedMessages", Flags).GetValue(null))
                .Cast<object>().Select(line => line.GetType().GetField("Text", Flags)?.GetValue(line)?.ToString() ?? line.ToString());
            throw new Exception("Window closed while changing tab: " + string.Join("\n", lines.TakeLast(4)));
        }
        var roomActions = Walk((GUIComponent)Get(player, "body")).OfType<GUIButton>().Where(b => b.OnClicked != null).ToArray();
        if (roomActions.Length < 3 || roomActions.Any(b => b.Enabled))
            throw new Exception("Multiplayer join action was enabled without a connection");
        TestRoomRoles(player, window, tracks, () => Snapshot("room-listener"));
        Set(player, "tab", 0);
        themeSetting.SetValue(prefs,0);
        Call(player, "BuildPage");
        TestFontSizesAndLayout(player, window, prefs, name => Snapshot(name));
        TestSearch(player, window, prefs, tracks, name => Snapshot(name));
        TestRoomRequests(player,window);
        TestAccountViews(player, window, prefs, device, name => Snapshot(name));
        ((Texture2D)Get(player,"cover"))?.Dispose();
        Demo(player,prefs,device);
        TestHudPreview(player, window, prefs, name => Snapshot(name, window,
            (GUIComponent)Get(player, "hud"), (GUIComponent)Get(player, "editor")));
        TestMini(player, prefs, keys, (name, roots) => Snapshot(name, roots));
        TestLiveHud(player, prefs, (name, roots) => Snapshot(name, roots));
        TestLongLists(player, prefs);
        File.Copy(Path.Combine(output,"theme-00.png"),Path.Combine(output,"player.png"),true);
        if ((bool)debug.GetProperty("IsOpen",Flags).GetValue(null))
            throw new Exception("A player interaction opened the game error console.");
        Console.WriteLine($"PASS: {count} UI pages, 10 themes, native volume, HUD hover controls and room permissions, video entry points, queues and accounts.");
        // Several saves can overlap a write. An edit made after the last save must stay out of its snapshot.
        Call(player, "Close");
        var savedQueue = ((System.Collections.IList)prefs.GetType().GetProperty("Queues").GetValue(prefs))[0];
        var nameProperty = savedQueue.GetType().GetProperty("Name");
        for (int i = 0; i < 8; i++)
        {
            nameProperty.SetValue(savedQueue, "队列 " + i);
            Call(player, "Save");
        }
        nameProperty.SetValue(savedQueue, "尚未保存");
        player.Dispose();
        string file = Path.Combine((string)paths.GetProperty("DataDirectory", Flags).GetValue(null), "player.json");
        using var saved = JsonDocument.Parse(File.ReadAllBytes(file));
        if (saved.RootElement.GetProperty("Queues")[0].GetProperty("Name").GetString() != "队列 7")
            throw new Exception("The final committed preference snapshot was lost or mutated.");
        Static(typeof(GameMain), "<Instance>k__BackingField", null);
        Console.WriteLine("PASS: scrolling through 512 library entries and 400 room tracks, offscreen selection and save-on-unload.");
    }

    private static void TestLongLists(PlayerUI player, object prefs)
    {
        Call(player, "Open");
        var window = (GUIComponent)Get(player, "window");
        var library = Enumerable.Range(0, 512).Select(i =>
            new MusicTrack { Source = "local", Id = i + ".wav", Title = "长列表 " + i }).ToArray();
        var queues = (System.Collections.IList)prefs.GetType().GetProperty("Queues").GetValue(prefs);
        object target = Activator.CreateInstance(queues[0].GetType());
        Set(player, "targetQueue", queues.Add(target));
        Set(player, "tab", 1);
        Set(player, "platform", 6);
        Set(player, "toRoom", false);
        Set(player, "multiSelect", false);
        Set(player, "results", library);
        Call(player, "BuildPage");
        GUIComponent LastRow(int count)
        {
            var list = (GUIListBox)Get(player, "trackList");
            var last = list.Content.GetChild(count - 1);
            if (list.Content.CountChildren != count || last.CountChildren != 0)
                throw new Exception("Offscreen track controls were built before scrolling.");
            for (int i = 0; i < 4; i++)
            {
                GUI.ClearUpdateList();
                window.AddToGUIUpdateList();
                GUI.Update(1f / 60);
                list.BarScroll = 1;
            }
            if (last.CountChildren == 0) throw new Exception("Scrolling to the end left a blank row.");
            return last;
        }
        var last = LastRow(library.Length);
        Click(player, window, Find(last, "加入个人队列"));
        var added = (List<MusicTrack>)target.GetType().GetProperty("Tracks").GetValue(target);
        if (added.Single() != library[^1] || Find(last, "加入个人队列").Enabled)
            throw new Exception("A newly visible search result had stale actions.");
        var room = typeof(RoomsClient);
        Static(room, "room", 132);
        Static(room, "myRole", "dj");
        Static(room, "appliedVersion", 1);
        Static(room, "version", 1);
        room.GetProperty("Queue", Flags).SetValue(null, library[..400]);
        Set(player, "tab", 2);
        Call(player, "BuildPage");
        var tail = LastRow(400);
        if (!Walk(tail).OfType<GUITextBlock>().Any(label => label.Text?.ToString() == library[399].Title))
            throw new Exception("Scrolled room row displays the wrong track.");
        Key(player, Keys.LeftControl, Keys.A);
        var selection = Get(player, "roomSelection");
        if (((HashSet<string>)Get(selection, "Keys")).Count != 400)
            throw new Exception("Select-all skipped offscreen room tracks.");
        Static(room, "room", 0);
        room.GetProperty("Queue", Flags).SetValue(null, Array.Empty<MusicTrack>());
    }

    // A synthetic playback snapshot based on the origin project's UiGallery fixture.
    // No live accounts, network resources, audio device or user playlists are involved.
    private static void Demo(PlayerUI player, object prefs, GraphicsDevice device)
    {
        object q = ((System.Collections.IList)prefs.GetType().GetProperty("Queues",Flags).GetValue(prefs))[0];
        var tracks = (List<MusicTrack>)q.GetType().GetProperty("Tracks",Flags).GetValue(q);
        string[] names = { "晚风与海 (Evening Breeze)", "群青の夏", "Starlight Avenue", "時光倒流的旅程", "山海之间", "Paper Planes in July", "夜航星", "Lighthouse" };
        string[] artists = { "林夕 / Aurora", "Aoi Hoshi", "Neon Coast", "陳綺", "青柠乐队", "Mira Lane", "北辰", "The Tides" };
        tracks.Clear();
        for (int i = 0; i < names.Length; i++)
            tracks.Add(new MusicTrack { Source = "netease", Id = (42+i).ToString(), Title = names[i],
                Artist = artists[i], Album = "Evening Breeze", Duration = 218-i*3 });
        q.GetType().GetProperty("Name").SetValue(q,"深海电台");
        void Field(string key, object val) => player.GetType().GetField(key, Flags).SetValue(player,val);
        Field("playingQueue",q);
        Field("personalTrack",tracks[0]);
        Field("detailTrack",tracks[0]);
        var a = typeof(PlayerUI).Assembly;
        var lyric = a.GetType("ModernMusic.LyricLine",true);
        var lines = Array.CreateInstance(lyric,3);
        string[] verses = { "晚风轻轻吹过海面", "我们沿着潮汐走远", "灯塔在远处闪烁" };
        string[] en = { "The evening breeze drifts across the sea", "We walk away along the tide", "A lighthouse flickers far away" };
        for(int i=0;i<3;i++)
        {
            var line=Activator.CreateInstance(lyric);
            lyric.GetProperty("Time").SetValue(line, 78d+i*6);
            lyric.GetProperty("Text").SetValue(line, verses[i]);
            lyric.GetProperty("Translation").SetValue(line,en[i]);
            lines.SetValue(line,i);
        }
        Field("lyrics",lines);
        var texture = new Texture2D(device,256,256);
        var art = new Color[256*256];
        for (int y = 0; y < 256; y++) for (int x = 0; x < 256; x++)
        {
            double t = y / 255.0;
            var color = new Color((int)(40+190*t),(int)(40+70*t),(int)(110+40*(1-t)));
            double sun = Math.Sqrt((x-170)*(x-170) + (y-120)*(y-120));
            if(sun<42) color = new Color(255,214-(int)sun,150);
            if(y>170) { double wave=Math.Sin(x/9d+y/3d); color=new Color((int)(30+20*wave),(int)(70+30*wave),(int)(120+30*wave)); }
            art[y*256+x]=color;
        }
        texture.SetData(art);
        Field("cover",texture);
        Field("coverAccent", new Color(197,140,168));
        Type music=a.GetType("ModernMusic.MusicPlayer",true);
        Static(music,"measured",85d);
        Static(music,"duration",218d);
        Static(music,"playing",true);
        // Freeze only the fixture's clock; GUI rendering still uses real update passes.
        var clock=(System.Diagnostics.Stopwatch)music.GetField("Clock",Flags).GetValue(null);
        clock.Stop();
        Static(music,"stamp",clock.Elapsed.TotalSeconds);
        Static(music,"hasWaveform",true);
        music.GetProperty("WaveformVisible",Flags).SetValue(null,true);
        var levels=(float[])music.GetField("levels",Flags).GetValue(null);
        for (int i=0;i<levels.Length;i++) levels[i]=(float)(.24+.42*Math.Abs(Math.Cos(i*.67))+.17*Math.Sin(i*.3));
    }

    private static IEnumerable<GUIComponent> Walk(GUIComponent item)
    {
        yield return item;
        foreach (var child in item.Children)
            foreach (var desc in Walk(child)) yield return desc;
    }

    private static bool Caption(GUIButton button, string label) =>
        button.Text?.Value == label || button.ToolTip?.ToString() == label ||
        Walk(button).OfType<GUITextBlock>().Any(text => text.Text?.ToString() == label);

    private static GUIButton Find(GUIComponent root, string label) =>
        Walk(root).OfType<GUIButton>().FirstOrDefault(b => b.Visible && Caption(b, label))
        ?? throw new Exception("Cannot find visible action: " + label);

    private static void Key(PlayerUI player, params Keys[] keys)
    {
        Static(typeof(PlayerInput), "oldKeyboardState", new KeyboardState());
        Static(typeof(PlayerInput), "keyboardState", new KeyboardState(keys));
        player.Update();
        Static(typeof(PlayerInput), "oldKeyboardState", new KeyboardState(keys));
        Static(typeof(PlayerInput), "keyboardState", new KeyboardState());
    }

    private static void AssertLyricPixels(GUITextBlock label, string expected, Color[] pixels)
    {
        string text = label?.Text?.ToString() ?? "";
        if (label == null || !label.Visible || text.Replace("\n","").Trim() != expected)
            throw new Exception($"Current/translated lyric missing: expected {expected}, got '{text}' at {label?.Rect}");
        int contrasting = 0;
        var r = label.Rect;
        for (int y = r.Top + 1; y < r.Bottom - 1; y++)
        {
            var bg = pixels[y*Width+r.Left+1];
            for (int x = r.Left + 4; x < r.Right-4; x++)
            {
                var ink = pixels[y*Width+x];
                if (Math.Abs(ink.R-bg.R)+Math.Abs(ink.G-bg.G)+Math.Abs(ink.B-bg.B)>95) contrasting++;
            }
        }
        if (contrasting < 30) throw new Exception($"'{text}' at {r} has only {contrasting} visible glyph pixels.");
    }

    private static void TestRoomRequests(PlayerUI player, GUIComponent window)
    {
        var room = typeof(RoomsClient);
        Static(room,"room",30);
        Static(room,"myRole","requester");
        Set(player,"wasJoined",true);
        Set(player,"tab",1);
        Set(player,"platform",0);
        Set(player,"multiSelect",false);
        Set(player,"toRoom",true);
        var result = new MusicTrack { Source="netease",Id="330",Title="点歌测试",Duration=184 };
        Set(player,"results", new[] { result });
        Call(player,"BuildPage");
        Click(player,window,Find(window,"点歌"));
        if (Find(window,"正在提交…").Enabled) throw new Exception("A pending request can be double-submitted.");
        var deadlines = (System.Collections.IDictionary)room.GetField("requestDeadlines",Flags).GetValue(null);
        deadlines[result.Source+"\n"+result.Id] = -1d;
        Call(player,"PaintSearchRows");
        if (!Find(window,"重试").Enabled) throw new Exception("The requester cannot retry an unconfirmed request.");
        // The client learns positions from snapshots; a stale local guess must never be shown as confirmed.
        room.GetProperty("Queue",Flags).SetValue(null,new[]{ new MusicTrack {Source="netease",Id="123",Title="已有歌曲"}, result });
        room.GetMethod("RecordQueuePositions",Flags).Invoke(null,null);
        Call(player,"PaintSearchRows");
        if (Find(window,"已加入 · 第 2 首").Enabled) throw new Exception("An acknowledged room song can be resubmitted.");
        room.GetProperty("Queue",Flags).SetValue(null,Array.Empty<MusicTrack>());
        room.GetMethod("RecordQueuePositions",Flags).Invoke(null,null);
        Static(room,"room",0);
        Static(room,"myRole","");
        Set(player,"toRoom",false);
        Set(player,"wasJoined",false);
    }

    private static void TestRoomRoles(PlayerUI player, GUIComponent window, IList<MusicTrack> tracks, Action snapshot)
    {
        var type = typeof(RoomsClient);
        // Server synchronization is covered by RoomsSmoke. Present the two role snapshots to the native GUI.
        Static(type, "room", 85);
        Static(type, "myRole", "listener");
        type.GetProperty("Queue", Flags).SetValue(null, tracks.ToArray());
        type.GetProperty("Index", Flags).SetValue(null, 0);
        type.GetProperty("State", Flags).SetValue(null, "playing");
        type.GetProperty("RoomName", Flags).SetValue(null, "深海电台");
        Call(player, "BuildPage");
        snapshot();
        var locked = Walk(window).OfType<GUIButton>().Where(b => Caption(b, "需要 DJ 权限")).ToArray();
        if (locked.Length == 0 || locked.Any(b => b.Enabled)) throw new Exception("A listener can control shared playback.");
        Click(player, window, Find(window, "本机静音"));
        var muted = player.GetType().GetProperty("LocalMuted", Flags);
        if (!(bool)muted.GetValue(player) || RoomsClient.State != "playing" || RoomsClient.Index != 0)
            throw new Exception("Listener mute changed the room or failed to mute local audio.");
        Call(player, "ToggleLocalMute");
        Static(type, "myRole", "dj");
        Static(type, "appliedVersion", 1);
        Static(type, "version", 1);
        Call(player, "BuildPage");
        if (!Find(window, "为全组切歌").Enabled || !Find(window, "暂停全组").Enabled)
            throw new Exception("DJ controls do not show who is affected.");
        Click(player, window, Find(window, "清空群组队列"));
        Click(player, window, Find(window, "取消"));
        if (!RoomsClient.Queue.SequenceEqual(tracks)) throw new Exception("Cancelling a room clear changed its queue.");
        TestVolumeSlider(player, window, Get(player, "prefs"), "群组本机音量");
        Static(type, "room", 0);
        Static(type, "myRole", "");
        type.GetProperty("State", Flags).SetValue(null, "stopped");
        type.GetProperty("Index", Flags).SetValue(null, -1);
        type.GetProperty("Queue", Flags).SetValue(null, Array.Empty<MusicTrack>());
        type.GetProperty("RoomName", Flags).SetValue(null, "");
    }

    private static void TestFontSizesAndLayout(PlayerUI player, GUIComponent window, object prefs, Action<string> snapshot)
    {
        var size = prefs.GetType().GetProperty("TextSize");
        var layout = prefs.GetType().GetProperty("Layout");
        var scales = new List<float>();
        foreach (int n in new[]{0,1,2})
        {
            size.SetValue(prefs, n);
            Call(player, "BuildPage");
            scales.Add(((GUITextBlock)Get(player,"nowLabel")).TextScale);
            if (n == 2) snapshot("large-text");
        }
        if (!(scales[0] < scales[1] && scales[1] < scales[2])) throw new Exception("Font sizes failed to scale visibly.");
        size.SetValue(prefs, 1);
        Call(player, "BuildPage");
        Click(player, window, Find(window, "曲库布局"));
        if ((int)layout.GetValue(prefs) != 1) throw new Exception("Layout selector did not change the saved preference.");
        var stage = (GUIComponent)Get(player, "stage");
        var body = (GUIComponent)Get(player, "body");
        if (body.Rect.Center.X > stage.Rect.Center.X || body.Rect.Width <= stage.Rect.Width)
            throw new Exception("Library layout did not put the wider list on the left.");
        snapshot("library-layout");
        var lines = (System.Collections.IList)Get(player,"lyrics");
        var line = lines[1];
        var text = line.GetType().GetProperty("Text");
        var translation = line.GetType().GetProperty("Translation");
        string previous = (string)text.GetValue(line), originalTranslation = (string)translation.GetValue(line);
        Rectangle transport = ((GUIButton)Get(player,"playButton")).Rect;
        text.SetValue(line, string.Concat(Enumerable.Repeat("我们沿着潮汐走远，直到灯塔消失在水面。",20)));
        translation.SetValue(line, string.Concat(Enumerable.Repeat("We walk along the tide until the lighthouse fades. ",20)));
        Call(player,"Paint");
        foreach (string field in new[]{"lyricLabel","translationLabel"})
        {
            string wrapped = ((GUITextBlock)Get(player,field)).Text.ToString();
            if (wrapped.Split('\n').Length != 2 || !wrapped.EndsWith("…"))
                throw new Exception("Long lyric did not fit the reserved two-line space: "+wrapped);
        }
        if (((GUIButton)Get(player,"playButton")).Rect != transport) throw new Exception("Two-line lyrics pushed the transport.");
        snapshot("library-long-lyrics");
        text.SetValue(line,previous);
        translation.SetValue(line,originalTranslation);
        Call(player,"Paint");
    }

    private static void TestSearch(PlayerUI player, GUIComponent window, object prefs, IList<MusicTrack> tracks, Action<string> snapshot)
    {
        var paths = typeof(PlayerUI).Assembly.GetType("ModernMusic.MusicPaths",true);
        string dir = Directory.CreateDirectory((string)paths.GetProperty("AudioDirectory",Flags).GetValue(null)).FullName;
        foreach (string name in new[]{"潮汐 01 返航.wav","潮汐 02 归港.wav"})
            File.WriteAllBytes(Path.Combine(dir,name),Array.Empty<byte>());
        var box = (GUITextBox)Get(player,"mainBox");
        foreach (var item in new[] {
            ("分享：https://music.163.com/playlist?id=218001","导入歌单"),
            ("https://y.qq.com/n/ryqq/songDetail/003042000abcde","导入歌曲"),
            ("https://music.163.com/album?id=218002","导入专辑"),
            ("分享 https://www.bilibili.com/video/BV1GJ411x7h7/?p=2","添加视频"),
            ("AV80433022","添加视频"),
            ("BV1GJ411x7h7","添加视频"),
            ("打开抖音 https://v.douyin.com/AbCdE/","添加视频")
        })
        {
            box.Text = "";
            box.ReceiveTextInput(item.Item1);
            if (!Find(window,item.Item2).Enabled) throw new Exception("Pasting a known link did not offer the matching import.");
        }
        box.Text = "潮汐";
        Click(player, window, Find(window, "选择音乐来源"));
        Click(player, window, Find(window, "本地音频"));
        var sources = (string[])typeof(PlayerUI).GetField("Sources", Flags).GetValue(null);
        if (!sources.SequenceEqual(new[] {"netease", "qq", "kugou", "bilibili", "douyin", "server", "local"}) ||
            sources[(int)Get(player, "platform")] != "local")
            throw new Exception("Source order or direct local source choice was incorrect.");
        string retained = ((GUITextBox)(Get(player,"mainBox") ?? Get(player,"browseBox")))?.Text;
        if (retained != "潮汐") throw new Exception("Source switch discarded the typed query.");

        var timeout = DateTime.UtcNow.AddSeconds(3);
        while ((bool)Get(player,"searching") && DateTime.UtcNow < timeout) { Thread.Sleep(10); player.Update(); }
        var results = (IReadOnlyList<MusicTrack>)Get(player,"results");
        if (results.Count != 2 || (int)Get(player,"tab") != 1) throw new Exception("Source switch failed to rerun the real local search.");
        var first = results[0];
        var queues = (System.Collections.IList)prefs.GetType().GetProperty("Queues").GetValue(prefs);
        object target = Activator.CreateInstance(queues[0].GetType());
        target.GetType().GetProperty("Name").SetValue(target,"待听");
        queues.Add(target);
        var targetTracks = (IList<MusicTrack>)target.GetType().GetProperty("Tracks").GetValue(target);
        var current = (MusicTrack)Get(player, "personalTrack");
        Call(player, "BuildPage");
        snapshot("library-search");
        Click(player, window, Find(window, "选择目标队列"));
        Click(player, window, Find(window, "待听"));
        Click(player, window, Find(window, "加入个人队列"));
        if (targetTracks.Count != 1 || targetTracks[0].Id != first.Id || tracks.Any(t=>t.Id==first.Id) ||
            !ReferenceEquals(current, Get(player, "personalTrack")))
            throw new Exception("Adding a result interrupted playback or failed to append the song.");
        Click(player, window, Find(window, "多选"));
        Click(player, window, Find(window, "选择歌曲"));
        if (((System.Collections.IDictionary)Get(player,"selection")).Count != 1)
            throw new Exception("Multi-select did not select exactly one result.");
        Click(player, window, Find(window, "退出多选"));
        Click(player, window, Find(window, "立即播放"));
        if (((MusicTrack)Get(player,"personalTrack"))?.Id != first.Id)
            throw new Exception("Clicking play on a search result did not play that result.");
    }

    private sealed class ProfileResponses(byte[] avatar) : HttpMessageHandler
    {
        private const string Avatar = "https://p1.music.126.net/fixture.png?mode=profile&size=128";
        private volatile bool loggedIn = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri;
            var query = uri.Query.Split('&', '?');
            bool netease = query.Contains("platform=netease");
            if (uri.AbsolutePath == "/account/avatar" && netease && loggedIn &&
                query.Any(value => Uri.UnescapeDataString(value) == "avatar=" + Avatar))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(avatar) });
            if (uri.AbsolutePath == "/account/logout" && netease && request.Method == HttpMethod.Post)
                loggedIn = false;
            if (uri.AbsolutePath is "/account" or "/account/logout")
            {
                bool personal = netease && loggedIn;
                string profile = JsonSerializer.Serialize(new { loggedIn = personal, nickname = personal ? "测试用户" : "",
                    avatar = personal ? Avatar : "" });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(profile) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static void TestAccountViews(PlayerUI player, GUIComponent window, object prefs, GraphicsDevice device, Action<string> snapshot)
    {
        var assembly = typeof(PlayerUI).Assembly;
        using var image = new Texture2D(device, 16, 16);
        image.SetData(Enumerable.Repeat(new Color(76, 173, 230), 256).ToArray());
        using var png = new MemoryStream();
        image.SaveAsPng(png, 16, 16);
        // Use the mod's regular HTTP client path without starting a bridge or reading a real account.
        using var http = new HttpClient(new ProfileResponses(png.ToArray())) { BaseAddress = new Uri("http://127.0.0.1/") };
        using var child = Process.GetCurrentProcess();
        var bridge = assembly.GetType("ModernMusic.MusicBridge", true);
        var process = assembly.GetType("ModernMusic.BridgeProcess", true);
        var session = process.GetNestedType("Session", Flags);
        var fake = Activator.CreateInstance(process, Flags, null, new object[] { "", "", false }, null);
        var connected = Activator.CreateInstance(session, Flags, null, new object[] { child, http }, null);
        var ready = typeof(Task).GetMethod(nameof(Task.FromResult)).MakeGenericMethod(session).Invoke(null, new[] { connected });
        Set(fake, "session", ready);
        var previous = bridge.GetField("process", Flags).GetValue(null);
        Static(bridge, "process", fake);
        try { TestAccountViews(player, window, prefs, snapshot, assembly); }
        finally { Static(bridge, "process", previous); }
    }

    private static void TestAccountViews(PlayerUI player, GUIComponent window, object prefs, Action<string> snapshot, Assembly assembly)
    {
        var shared = assembly.GetType("ModernMusic.SharedAccountsClient", true);
        object Shared(string name, params object[] args) => shared.GetMethod(name, Flags).Invoke(null, args);
        Call(player, "RecheckPersonalProfile", 0);
        Set(player, "tab", 0);
        Set(player, "platform", 0);
        Call(player, "BuildPage");
        var search = (GUITextBox)Get(player, "mainBox");
        Texture2D HeaderAvatar() => (Texture2D)Get(Find(window, "平台账号"), "IconTexture");
        bool? HeaderBadge() => (bool?)Get(Find(window, "平台账号"), "SharedAccountReady");
        void Await(Func<bool> ready, string failure)
        {
            var timeout = Stopwatch.StartNew();
            do
            {
                player.Update();
                if (ready()) return;
                Thread.Sleep(20);
            } while (timeout.ElapsedMilliseconds < 4000);
            throw new Exception(failure);
        }
        Await(() => HeaderAvatar() != null, "A remembered personal login did not display its avatar on the player button.");
        if (!ReferenceEquals(search, Get(player, "mainBox")))
            throw new Exception("Loading the profile rebuilt the player's search field.");
        var avatar = HeaderAvatar();
        if (HeaderBadge() != null) throw new Exception("The personal account showed the shared mark.");
        snapshot("platform-account-avatar");
        Set(player, "platform", 1);
        Call(player, "BuildPage");
        if (HeaderAvatar() != null) throw new Exception("The previous provider's avatar appeared after switching platforms.");
        Set(player, "platform", 0);
        Call(player, "BuildPage");
        if (HeaderAvatar() != avatar) throw new Exception("Returning to the personal login did not reuse its avatar.");
        Click(player, window, Find(window, "平台账号"));
        bool HasAvatar() => Walk(window).Any(c => c.Visible && Equals(c.UserData, "personal-account-avatar"));
        if (!HasAvatar()) throw new Exception("A personal profile with a loaded avatar did not show it.");
        snapshot("personal-account-avatar");

        var connection = (Barotrauma.Networking.GameClient)RuntimeHelpers.GetUninitializedObject(typeof(Barotrauma.Networking.GameClient));
        GameMain.Client = connection;
        string server = Guid.NewGuid().ToString("N");
        prefs.GetType().GetMethod("KeepSharedLogin", Flags).Invoke(prefs, new object[] { server, "netease", true });
        var itemType = assembly.GetType("ModernMusic.SharedPlatformState", true);
        var stateType = assembly.GetType("ModernMusic.SharedAccountState", true);
        void State(int revision, string netease)
        {
            var list = Array.CreateInstance(itemType, 3);
            string[] names = { "netease", "qq", "kugou" };
            for (int i = 0; i < list.Length; i++)
                list.SetValue(Activator.CreateInstance(itemType, new object[] { names[i], revision, i == 0 ? netease : "ready" }), i);
            Shared("ReceiveState", Activator.CreateInstance(stateType, new object[] { server, false, list }));
        }
        State(1, "ready");
        if (!(bool)Shared("Selected", "netease") || (bool)Shared("Selected", "qq"))
            throw new Exception("A remembered shared source was not restored independently by platform.");
        Click(player, window, Find(window, "共享来源"));
        if (HasAvatar() || Walk(window).OfType<GUITextBlock>().Any(c => c.Text.ToString().Contains("测试用户")))
            throw new Exception("The shared source displayed personal identity or an avatar.");
        snapshot("shared-account-source");
        Click(player, window, Find(window, "返回"));
        if (HeaderAvatar() != null || HeaderBadge() != true)
            throw new Exception("The account button did not show only the ready shared mark.");
        snapshot("shared-account-badge");
        Set(player, "platform", 1);
        Call(player, "BuildPage");
        if (HeaderBadge() != null) throw new Exception("The shared mark carried over to another provider.");
        Set(player, "platform", 0);
        Call(player, "BuildPage");
        Click(player, window, Find(window, "平台账号"));

        Click(player, window, Find(window, "使用本机账号 / 访客"));
        State(2, "ready");
        if ((bool)Shared("Selected", "netease")) throw new Exception("A manual source change was lost after a server status update.");
        Click(player, window, Find(window, "返回"));
        if (HeaderBadge() != null || HeaderAvatar() != avatar)
            throw new Exception("Switching to the personal account did not restore its avatar.");
        Click(player, window, Find(window, "平台账号"));
        Click(player, window, Find(window, "使用服务器共享账号"));
        State(3, "forbidden");
        if (!(bool)Shared("Selected", "netease") || (bool)Shared("Ready", "netease"))
            throw new Exception("Revocation silently selected another account or kept playback available.");
        Click(player, window, Find(window, "返回"));
        if (HeaderAvatar() != null || HeaderBadge() != false)
            throw new Exception("An unavailable shared source did not stay marked with its error state.");
        snapshot("shared-account-badge-unavailable");
        Click(player, window, Find(window, "平台账号"));
        GameMain.Client = null;
        Shared("Update");
        if ((bool)Shared("Selected", "netease")) throw new Exception("A shared source remained selected off its server.");
        prefs.GetType().GetMethod("KeepSharedLogin", Flags).Invoke(prefs, new object[] { server, "netease", false });
        GameMain.Client = (Barotrauma.Networking.GameClient)RuntimeHelpers.GetUninitializedObject(typeof(Barotrauma.Networking.GameClient));
        Shared("Update");
        Call(player, "BuildPage");
        if (!(bool)shared.GetField("watching", Flags).GetValue(null))
            throw new Exception("An open shared source page failed to discover a new server.");
        GameMain.Client = null;
        Shared("Update");

        Click(player, window, Find(window, "个人账号"));
        if (!HasAvatar()) throw new Exception("Changing source removed the local personal avatar.");
        Click(player, window, Find(window, "已保存"));
        Click(player, window, Find(window, "退出并删除登录"));
        Await(() => !HasAvatar(), "Logging out did not remove the personal avatar.");
        Click(player, window, Find(window, "返回"));
        if (HeaderAvatar() != null || !avatar.IsDisposed) throw new Exception("The player used a logged-out profile avatar.");
    }

    private static void TestMini(PlayerUI player, object prefs, Dictionary<string,string> keys, Action<string,GUIComponent[]> snapshot)
    {
        Call(player, "PreviewMini");
        var mini = (GUIComponent)Get(player, "miniRoot");
        if (mini == null || Get(player, "window") != null) throw new Exception("Mini player did not replace the modal player.");
        snapshot("mini-player", new[]{mini});
        bool before = (bool)Get(player, "paused");
        Click(player, mini, Find(mini, before ? "播放" : "暂停"));
        if ((bool)Get(player,"paused") == before) throw new Exception("Mini transport did not toggle pause.");
        mini = (GUIComponent)Get(player, "miniRoot");
        Click(player, mini, Find(mini, "展开队列"));
        mini = (GUIComponent)Get(player, "miniRoot");
        var drawer = (GUIComponent)Get(player, "hudQueue");
        if (drawer == null || drawer.Rect.Bottom > mini.Rect.Top || !GUI.Canvas.Rect.Contains(drawer.Rect))
            throw new Exception("The expanded bottom-docked queue clipped or obscured the bar.");
        snapshot("mini-queue", new[]{mini,drawer});
        var music = typeof(PlayerUI).Assembly.GetType("ModernMusic.MusicPlayer",true);
        var volume = music.GetProperty("Volume", Flags);
        var muted = music.GetProperty("LocalMuted", Flags);
        var initial = (float)volume.GetValue(null);
        keys["mute"]="F8";
        Key(player, Keys.F8);
        if (!(bool)muted.GetValue(null)) throw new Exception("Mute shortcut did not silence local playback.");
        Key(player, Keys.F8);
        if ((bool)muted.GetValue(null) || (float)volume.GetValue(null) != initial) throw new Exception("Unmuting changed volume.");
        if (!player.HandleEscape() || Get(player,"hudQueue") != null) throw new Exception("Escape did not dismiss just the mini queue.");
        mini = (GUIComponent)Get(player, "miniRoot");
        var grip = (GUIComponent)Get(player, "miniDragHandle");
        var beforeBounds = mini.Rect;
        DragPointer(player, grip.Rect.Center, grip.Rect.Center + new Point(125, -120), mini);
        if (mini.Rect.X < beforeBounds.X + 100 || mini.Rect.Y > beforeBounds.Y - 100)
            throw new Exception("The mini preview was not relocated by dragging its cover.");
        ScrollPointer(player, mini.Rect.Center, 120, mini);
        if (((GUIComponent)Get(player,"miniRoot")).Rect.Width <= beforeBounds.Width)
            throw new Exception("The mini preview did not grow with the mouse wheel.");
    }

    public class HudNetworkCapture : DispatchProxy
    {
        internal readonly List<object> Commands = new();
        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == "Send") Commands.Add(args[1]);
            return null;
        }
    }

    private static void TestLiveHud(PlayerUI player, object prefs, Action<string, GUIComponent[]> snapshot)
    {
        Call(player, "HideMini");
        Call(player, "ClearHud");
        prefs.GetType().GetProperty("HudX").SetValue(prefs, -1f);
        prefs.GetType().GetProperty("HudY").SetValue(prefs, -1f);
        prefs.GetType().GetProperty("HudScale").SetValue(prefs, 1f);
        var miniInRound = prefs.GetType().GetProperty("MiniInRound");
        miniInRound.SetValue(prefs, false);
        var outside = new Point(Width - 2, Height / 2);
        void Frame(Point at) => PointerFrame(player, MouseAt(at), MouseAt(at), Array.Empty<GUIComponent>());
        void Press(GUIButton button)
        {
            var at = button.Rect.Center;
            Frame(at);
            PointerFrame(player, MouseAt(at), MouseAt(at, true), Array.Empty<GUIComponent>());
            PointerFrame(player, MouseAt(at, true), MouseAt(at), Array.Empty<GUIComponent>());
        }
        Frame(outside);
        var hud = (GUIComponent)Get(player, "hud");
        var buttons = Walk(hud).OfType<GUIButton>().ToArray();
        if (buttons.Length != 3 || buttons.Any(b => b.Visible)) throw new Exception("Idle gameplay HUD showed transport controls.");
        snapshot("live-hud-idle", new[] { hud });
        Frame(hud.Rect.Center);
        if (buttons.Any(b => !b.Visible)) throw new Exception("The gameplay HUD did not show all three buttons on hover.");
        var title = (GUITextBlock)Get(player, "hudTitle");
        string visibleTitle = title.Text.ToString();
        if (title.Font.GetFontForStr(visibleTitle).MeasureString(visibleTitle).X * title.TextScale > title.Rect.Width)
            throw new Exception("HUD title exceeds the space beside the revealed controls.");
        snapshot("live-hud-hover", new[] { hud });
        bool paused = (bool)Get(player, "paused");
        Press(Find(hud, paused ? "播放" : "暂停"));
        if ((bool)Get(player, "paused") == paused) throw new Exception("The live HUD play button did not change personal playback.");
        var previous = Get(player, "personalTrack");
        Press(Find(hud, "下一首"));
        if (ReferenceEquals(previous, Get(player, "personalTrack"))) throw new Exception("The live HUD did not advance the personal queue.");
        Press(Find(hud, "展开队列"));
        var drawer = (GUIComponent)Get(player, "hudQueue");
        if (drawer == null || drawer.Rect.Intersects(hud.Rect)) throw new Exception("The live HUD queue overlapped its buttons.");
        Frame(drawer.Rect.Center);
        if (buttons.Any(b => b.Visible) || Get(player, "hudQueue") != drawer)
            throw new Exception("Moving to the queue did not hide just the HUD buttons.");
        snapshot("live-hud-queue", new[] { hud, drawer });
        if (!player.HandleEscape()) throw new Exception("Escape did not close the live HUD queue.");

        var room = typeof(RoomsClient);
        var roomType = typeof(Barotrauma.Networking.GameClient);
        var connection = (Barotrauma.Networking.GameClient)RuntimeHelpers.GetUninitializedObject(roomType);
        var network = DispatchProxy.Create<Barotrauma.Plugins.IGameNetwork, HudNetworkCapture>();
        var capture = (HudNetworkCapture)(object)network;
        void RoomValue(string property, object value) => room.GetProperty(property, Flags).SetValue(null, value);
        void ExpectCommand(string action, int value)
        {
            var packet = capture.Commands.Last();
            var type = packet.GetType();
            if ((string)type.GetProperty("Action").GetValue(packet) != action || (int)type.GetProperty("Value").GetValue(packet) != value ||
                (int)type.GetProperty("Room").GetValue(packet) != 94)
                throw new Exception("HUD action did not target the current room and track.");
        }
        try
        {
            GameMain.Client = connection;
            Static(room, "connection", connection);
            Static(room, "network", network);
            Static(room, "room", 94);
            Static(room, "myRole", "listener");
            Static(room, "appliedVersion", 1);
            Static(room, "version", 1);
            var tracks = new[]
            {
                new MusicTrack { Source = "netease", Id = "91", Title = "群组曲目", Artist = "合奏" },
                new MusicTrack { Source = "netease", Id = "92", Title = "群组下一首", Artist = "合奏" }
            };
            RoomValue("Queue", tracks);
            RoomValue("RoomName", "群组 HUD 测试");
            RoomValue("Index", 0);
            RoomValue("State", "playing");
            Call(player, "RoomChanged");
            Frame(hud.Rect.Center);
            if (Find(hud, "需要 DJ 权限").Enabled) throw new Exception("A listener was offered the room next-track action.");
            Press(Find(hud, "本机静音"));
            if (!(bool)player.GetType().GetProperty("LocalMuted", Flags).GetValue(player) || capture.Commands.Count != 0)
                throw new Exception("The listener HUD action did not mute locally.");
            Frame(hud.Rect.Center);
            Press(Find(hud, "恢复我的声音"));
            Press(Find(hud, "展开队列"));
            Frame(hud.Rect.Center);
            drawer = (GUIComponent)Get(player, "hudQueue");
            var readOnlyRow = Find(drawer, "需要 DJ 权限");
            if (readOnlyRow.Enabled || !Walk(drawer).OfType<GUITextBlock>().Any(t => t.Text.ToString() == tracks[1].Title))
                throw new Exception("The listener did not receive the read-only room queue.");
            snapshot("live-room-hud-listener", new[] { hud, drawer });

            Static(room, "myRole", "dj");
            Call(player, "RoomChanged");
            Frame(hud.Rect.Center);
            Press(Find(hud, "暂停全组"));
            ExpectCommand("pause", -1);
            Press(Find(hud, "为全组切歌"));
            ExpectCommand("next", 0);
            drawer = (GUIComponent)Get(player, "hudQueue");
            var label = (string)tracks[1].GetType().GetProperty("Label", Flags).GetValue(tracks[1]);
            Press(Find(drawer, label));
            ExpectCommand("play", 1);
            Static(room, "version", 2);
            Call(player, "RoomChanged");
            Frame(hud.Rect.Center);
            if (Find((GUIComponent)Get(player, "hudQueue"), "群组队列同步中").Enabled)
                throw new Exception("The room HUD allowed a stale queue selection.");
            player.HandleEscape();

            miniInRound.SetValue(prefs, true);
            Set(player, "wasInRound", true);
            Call(player, "UpdateMini");
            var mini = (GUIComponent)Get(player, "miniRoot");
            void RegisterOverlayAt(Point position)
            {
                Static(typeof(PlayerInput), "mouseState", MouseAt(position));
                GUI.ClearUpdateList();
                player.AddToGUIUpdateList();
            }
            RegisterOverlayAt(mini.Rect.Center);
            var miniControls = new[] { Find(mini, "暂停全组"), Find(mini, "为全组切歌"), Find(mini, "展开队列") };
            snapshot("live-mini-hud-hover", new[] { mini });
            RegisterOverlayAt(outside);
            if (miniControls.Any(b => b.Visible)) throw new Exception("The round mini player failed to hide its controls.");
        }
        finally
        {
            Call(player, "HideMini");
            Set(player, "wasInRound", false);
            miniInRound.SetValue(prefs, false);
            room.GetMethod("Reset", Flags).Invoke(null, null);
            Static(room, "network", null);
            Static(room, "connection", null);
            GameMain.Client = null;
        }
    }

    private static void TestHudPreview(PlayerUI player, GUIComponent window, object prefs, Action<string> snapshot)
    {
        float Pref(string name) => (float)prefs.GetType().GetProperty(name, Flags).GetValue(prefs);
        void Restore(string name, float value) => prefs.GetType().GetProperty(name, Flags).SetValue(prefs, value);
        float x = Pref("HudX"), y = Pref("HudY"), scale = Pref("HudScale");
        Set(player, "tab", 3);
        Call(player, "BuildPage");
        Click(player, window, Find(window, "预览并调整"));
        var editor = (GUIComponent)Get(player, "editor");
        var hud = (GUIComponent)Get(player, "hud");
        var original = (GUITextBlock)Get(player, "hudLyric");
        var translated = (GUITextBlock)Get(player, "hudTranslation");
        if (original.Text.ToString() != "我们沿着潮汐走远" || translated.Text.ToString() != "We walk away along the tide" ||
            translated.Rect.Top < original.Rect.Bottom || original.Rect.X != translated.Rect.X)
            throw new Exception("The HUD lyric and translation do not occupy consecutive separate rows.");
        snapshot("hud-preview");

        var before = hud.Rect;
        DragPointer(player, hud.Rect.Center, hud.Rect.Center + new Point(145, -180), window, hud, editor);
        if (hud.Rect.X < before.X + 130 || hud.Rect.Y > before.Y - 165)
            throw new Exception("Dragging the HUD preview did not move the card.");
        ScrollPointer(player, hud.Rect.Center, 120, window, hud, editor);
        hud = (GUIComponent)Get(player, "hud");
        if (hud.Rect.Width <= before.Width || Pref("HudScale") <= scale)
            throw new Exception("The HUD preview did not grow with the mouse wheel.");
        var slider = Walk(editor).OfType<GUIScrollBar>().Single(b => b.ToolTip?.ToString() == "HUD 缩放");
        SetNativeSlider(player, slider, .78f, window, hud, editor);
        if (Math.Abs(Pref("HudScale") - (.65f + .78f * .85f)) > .025f)
            throw new Exception("The HUD preview scale slider did not resize the card.");
        Click(player, editor, Find(editor, "取消"));
        if (Pref("HudX") != x || Pref("HudY") != y || Pref("HudScale") != scale)
            throw new Exception("Cancelling the preview retained edited position or scale.");

        Click(player, window, Find(window, "预览并调整"));
        editor = (GUIComponent)Get(player, "editor");
        hud = (GUIComponent)Get(player, "hud");
        DragPointer(player, hud.Rect.Center, editor.Rect.Center, window, hud, editor);
        if (editor.Rect.Intersects(hud.Rect) || editor.Rect.Center.Y <= Height / 2)
            throw new Exception("The preview tools obscured a HUD dragged to the top center.");
        DragPointer(player, hud.Rect.Center, new Point(-40, Height + 50), window, hud, editor);
        if (!GUI.Canvas.Rect.Contains(hud.Rect) || hud.Rect.Left > GUI.Canvas.Rect.Left + 1)
            throw new Exception("Dragging the HUD out of bounds left the card off screen.");
        ScrollPointer(player, hud.Rect.Center, -120, window, hud, editor);
        Click(player, editor, Find(editor, "完成"));
        if (!(Pref("HudScale") < scale && Pref("HudX") >= 0 && Get(player, "editor") == null))
            throw new Exception("The HUD preview did not keep the accepted changes.");
        Restore("HudX", x);
        Restore("HudY", y);
        Restore("HudScale", scale);
        Set(player, "tab", 0);
        Call(player, "BuildPage");
    }

    private static void TestVolumeSlider(PlayerUI player, GUIComponent window, object prefs, string tip)
    {
        var slider = Walk(window).OfType<GUIScrollBar>().Single(b => b.ToolTip?.ToString() == tip);
        var playerType = typeof(PlayerUI).Assembly;
        var musicVolume = playerType.GetType("ModernMusic.MusicPlayer", true).GetProperty("Volume", Flags);
        var volumePref = prefs.GetType().GetProperty("Volume", Flags);
        float previous = (float)volumePref.GetValue(prefs);
        var sliderTravel = playerType.GetType("ModernMusic.PlayerSkin", true).GetMethod("SliderTravel", Flags);
        var (start, end) = ((int, int))sliderTravel.Invoke(null, new object[] { slider });
        slider.BarScroll = 0;
        int left = slider.Bar.Rect.Center.X;
        slider.BarScroll = 1;
        int right = slider.Bar.Rect.Center.X;
        if (left != start || right != end || right <= left) throw new Exception("Painted rail does not match the native thumb travel.");
        if (Math.Abs(slider.Bar.Rect.Center.Y - slider.Parent.Rect.Center.Y) > 1)
            throw new Exception("The native knob is vertically offset from its control row.");
        foreach (float value in new[] { .15f, .5f, .85f })
        {
            SetNativeSlider(player, slider, value, window);
            float effective = (float)musicVolume.GetValue(null);
            if (Math.Abs(effective - value) > .025f || (float)volumePref.GetValue(prefs) != effective)
                throw new Exception($"Pointer volume {value} produced gain {effective}, native slider {slider.BarScroll} ({slider.Rect}, {slider.Bar.Rect}).");
        }
        const float clickedValue = .33f;
        var click = new Point(left + (int)MathF.Round((right - left) * clickedValue), slider.Bar.Rect.Center.Y);
        PointerFrame(player, MouseAt(click), MouseAt(click), new[] { window });
        PointerFrame(player, MouseAt(click), MouseAt(click, true), new[] { window });
        PointerFrame(player, MouseAt(click, true), MouseAt(click), new[] { window });
        float clicked = (float)musicVolume.GetValue(null);
        if (Math.Abs(clicked - clickedValue) > .025f) throw new Exception($"Clicking the visible rail at {clickedValue} produced gain {clicked}.");
        musicVolume.SetValue(null, previous);
        volumePref.SetValue(prefs, previous);
        slider.BarScroll = previous;
    }

    private static void SetNativeSlider(PlayerUI player, GUIScrollBar slider, float value, params GUIComponent[] roots)
    {
        float old = slider.BarScroll;
        slider.BarScroll = 0;
        Point start = slider.Bar.Rect.Center;
        slider.BarScroll = 1;
        Point end = slider.Bar.Rect.Center;
        slider.BarScroll = old;
        int x = (int)MathF.Round(start.X + value * (end.X - start.X));
        DragPointer(player, slider.Bar.Rect.Center, new Point(x, start.Y), roots);
    }

    private static MouseState MouseAt(Point point, bool held = false, int wheel = 0) =>
        new(point.X, point.Y, wheel, held ? ButtonState.Pressed : ButtonState.Released, ButtonState.Released,
            ButtonState.Released, ButtonState.Released, ButtonState.Released);

    private static void PointerFrame(PlayerUI player, MouseState old, MouseState current, GUIComponent[] roots)
    {
        Static(typeof(PlayerInput), "oldMouseState", old);
        Static(typeof(PlayerInput), "mouseState", current);
        GUI.ClearUpdateList();
        if (roots.Length == 0) player.AddToGUIUpdateList();
        else foreach (var root in roots) root.AddToGUIUpdateList();
        typeof(GUI).GetMethod("RefreshUpdateList", Flags).Invoke(null, null);
        GUI.UpdateMouseOn();
        GUI.Update(1f / 60);
        player.Update();
    }

    private static void DragPointer(PlayerUI player, Point start, Point end, params GUIComponent[] roots)
    {
        PointerFrame(player, MouseAt(start), MouseAt(start), roots);
        PointerFrame(player, MouseAt(start), MouseAt(start, true), roots);
        PointerFrame(player, MouseAt(start, true), MouseAt(end, true), roots);
        PointerFrame(player, MouseAt(end, true), MouseAt(end), roots);
    }

    private static void ScrollPointer(PlayerUI player, Point point, int wheel, params GUIComponent[] roots)
    {
        PointerFrame(player, MouseAt(point), MouseAt(point, wheel: wheel), roots);
        PointerFrame(player, MouseAt(point, wheel: wheel), MouseAt(point, wheel: wheel), roots);
    }

    private static void TestQueueNavigation(PlayerUI player, GUIComponent window, object prefs, object queue, List<MusicTrack> tracks)
    {
        var previous = (MusicTrack)Get(player, "personalTrack");
        var originalTracks = tracks.ToArray();
        int rows = (int)Get(player, "queueRowsPerPage");
        while (tracks.Count < rows + 3)
            tracks.Add(new MusicTrack { Source = "local", Id = tracks.Count + ".wav", Title = "跨页 " + tracks.Count });
        var last = tracks[^1];
        Set(player, "personalTrack", last);
        Set(player, "detailTrack", last);
        var queues = (System.Collections.IList)prefs.GetType().GetProperty("Queues").GetValue(prefs);
        var other = Activator.CreateInstance(queue.GetType());
        queues.Add(other);
        prefs.GetType().GetProperty("QueueIndex").SetValue(prefs, queues.Count - 1);
        Call(player, "BuildPage");
        Click(player, window, Find(window, "定位到正在播放"));
        if (!ReferenceEquals(Get(player, "visibleQueue"), queue) || (int)Get(player, "focusedRow") != tracks.Count - 1 ||
            (int)Get(player, "queuePage") != (tracks.Count - 1) / rows)
            throw new Exception("Locate failed to select the playing queue, page and track.");
        Key(player, Keys.Up);
        if ((int)Get(player, "focusedRow") != tracks.Count - 2) throw new Exception("Queue keyboard selection failed.");
        var selected = tracks[^2];
        Key(player, Keys.Delete);
        if (tracks.Contains(selected)) throw new Exception("Keyboard remove did not remove the highlighted row.");
        Click(player, window, Find(window, "撤销"));
        if (!ReferenceEquals(tracks[^2], selected)) throw new Exception("Keyboard deletion was not reversible.");
        Key(player, Keys.Delete);
        var input = (GUITextBox)Get(player, "mainBox");
        input.Text = "保留搜索输入";
        Thread.Sleep(5050);
        player.Update();
        if (Walk(window).OfType<GUIButton>().Any(b => b.Visible && Caption(b, "撤销")) ||
            !ReferenceEquals(input, Get(player, "mainBox")) || input.Text != "保留搜索输入")
            throw new Exception("Undo timeout either left an expired action or discarded the search input.");
        queues.Remove(other);
        tracks.Clear();
        tracks.AddRange(originalTracks);
        Set(player, "personalTrack", previous);
        Set(player, "detailTrack", previous);
        Set(player, "queuePage", 0);
        Call(player, "BuildPage");
    }

    private static void TestQueueSelection(PlayerUI player, GUIComponent window, object prefs,
        List<MusicTrack> tracks, Action snapshot)
    {
        MusicTrack[] original = tracks.ToArray();
        var playing = (MusicTrack)Get(player, "personalTrack");
        var picked = original.Where(track => !ReferenceEquals(track, playing)).Take(2).ToArray();
        GUIButton TrackHit(MusicTrack track) => Find(window, track.Title + (string.IsNullOrEmpty(track.Artist)
            ? "" : " · " + track.Artist) + "  ·  右键操作");
        Click(player, window, TrackHit(picked[0]), secondary: true);
        Click(player, window, Find(window, "多选"));
        foreach (var track in picked) Click(player, window, TrackHit(track));
        if (!ReferenceEquals(playing, Get(player, "personalTrack")))
            throw new Exception("Queue selection interrupted the playing song.");
        Key(player, Keys.Delete);
        Click(player, window, Find(window, "取消"));
        if (!tracks.SequenceEqual(original)) throw new Exception("Cancelling personal removal changed the queue.");
        Click(player, window, Find(window, "移除所选歌曲"));
        Click(player, window, Find(window, "确认"));
        if (!tracks.SequenceEqual(original.Except(picked)) || !ReferenceEquals(playing, Get(player, "personalTrack")))
            throw new Exception("Personal removal deleted an unselected track or stopped playback.");

        Key(player, Keys.LeftControl, Keys.A);
        Click(player, window, Find(window, "移除所选歌曲"));
        var extra = new MusicTrack { Source = "netease", Id = "12345689", Title = "新增歌曲" };
        tracks.Add(extra);
        Click(player, window, Find(window, "确认"));
        if (!tracks.Contains(extra) || !tracks.SequenceEqual(original.Except(picked).Append(extra)))
            throw new Exception("An old selection removed tracks after the queue changed.");
        player.HandleEscape();
        player.Update();
        Click(player, window, Find(window, "清空队列"));
        snapshot();
        Click(player, window, Find(window, "取消"));
        tracks.Clear();
        tracks.AddRange(original);

        var queues = (System.Collections.IList)prefs.GetType().GetProperty("Queues").GetValue(prefs);
        int count = queues.Count;
        var saved = Activator.CreateInstance(queues[0].GetType());
        saved.GetType().GetProperty("Name").SetValue(saved, "待删除");
        queues.Add(saved);
        Call(player, "BuildPage");
        Click(player, window, Find(window, "管理与切换队列，或拖入原版 modernmusic-queues.json"));
        Click(player, window, Find(window, "待删除   ·   0 首"), secondary: true);
        Click(player, window, Find(window, "删除队列"));
        Click(player, window, Find(window, "确认"));
        if (queues.Count != count || queues.Contains(saved)) throw new Exception("Saved queue deletion failed.");
        Click(player, window, Find(window, "返回"));
    }

    private static void Click(PlayerUI player, GUIComponent window, GUIButton button, bool secondary = false)
    {
        if (!button.Enabled) throw new Exception($"Action is disabled: {button.Text}");
        GUI.ClearUpdateList();
        window.AddToGUIUpdateList();
        GUI.Update(1f/60);
        Point p = button.Rect.Center;
        var up = new MouseState(p.X,p.Y,0,ButtonState.Released,ButtonState.Released,ButtonState.Released,ButtonState.Released,ButtonState.Released);
        var down = new MouseState(p.X,p.Y,0,secondary ? ButtonState.Released : ButtonState.Pressed,
            ButtonState.Released,secondary ? ButtonState.Pressed : ButtonState.Released,ButtonState.Released,ButtonState.Released);
        Static(typeof(PlayerInput), "mouseState", up);
        Static(typeof(PlayerInput), "oldMouseState", up);
        // Queue actions reveal on the frame preceding the button press.
        if (!button.Visible) Call(player, "UpdateQueueInteractions");
        GUI.ClearUpdateList();
        window.AddToGUIUpdateList();
        typeof(GUI).GetMethod("RefreshUpdateList", Flags).Invoke(null, null);
        var hit = GUI.UpdateMouseOn();
        if (!GUI.IsMouseOn(button)) throw new Exception($"Button {button.Text} at {p} is covered by {hit?.GetType().Name}: {hit?.Rect}");
        Static(typeof(PlayerInput), "mouseState", down);
        button.UpdateManually(1f/60f, false, false);
        Static(typeof(PlayerInput), "oldMouseState", down);
        Static(typeof(PlayerInput), "mouseState", up);
        button.UpdateManually(1f/60f, false, false);
        Static(typeof(PlayerInput), "oldMouseState", up);
        player.Update();
    }
}
