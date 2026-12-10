using System;
using System.IO;
using System.Reflection;
using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework.Input;

namespace ModernMusic;

public sealed class ModernMusicPlugin : IBarotraumaPlugin
{
    private static PlayerUI ui;
    private static bool? previousMetadataOverlay;
    private static readonly FieldInfo Metadata = AccessTools.Field(typeof(GUI), "debugDrawMetaData");
    private static readonly FieldInfo MetadataEnabled = Metadata?.FieldType.GetField("Enabled",
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly Func<bool> ConsoleOpenGetter = AccessTools.PropertyGetter(
        typeof(GUI).Assembly.GetType("Barotrauma.DebugConsole"), "IsOpen")?.CreateDelegate<Func<bool>>();
    internal static bool ConsoleIsOpen => ConsoleOpenGetter?.Invoke() == true;
    private ISimpleHookService hooks;
    private IDebugConsole console;

    public void Init()
    {
        MusicPaths.ModDirectory = Path.GetFullPath(PluginServiceProvider.GetService<IContentPackageRetrievalService>().ContentPackage.Dir);
        Directory.CreateDirectory(MusicPaths.AudioDirectory);
        MusicBridge.Initialize();
        RoomsClient.Init();
        hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        console = PluginServiceProvider.GetService<IDebugConsole>();
        hooks.RegisterHook<PluginOnPostUpdateDelegate>(Tick);
        hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(Escape);
        // Each screen builds its GUI list before GUI.Update processes input.
        PluginServiceProvider.GetService<IHarmonyProvider>().GetHarmony().Patch(
            AccessTools.Method(typeof(GUI), nameof(GUI.Update), new[] { typeof(float) }),
            prefix: new HarmonyMethod(typeof(ModernMusicPlugin), nameof(AddPlayer)));
        console.NewMessage("[Modern Music] 已加载。按 Ctrl+M 打开播放器。");
    }
    public void OnContentLoaded() { }
    private static void AddPlayer()
    {
        previousMetadataOverlay = PlayerInput.IsCtrlDown() && PlayerInput.KeyHit(Keys.M)
            ? MetadataEnabled?.GetValue(Metadata.GetValue(null)) as bool? : null;
        if (GameMain.Instance?.LoadingScreenOpen == false) ui?.AddToGUIUpdateList();
    }
    internal static void ConsumeOpenShortcut()
    {
        // GUI.Update uses Ctrl+M for a diagnostic overlay. Preserve its previous state when
        // the player actually consumes that chord; a rebound shortcut leaves the game alone.
        if (previousMetadataOverlay.HasValue)
        {
            object settings = Metadata.GetValue(null);
            MetadataEnabled.SetValue(settings, previousMetadataOverlay.Value);
            Metadata.SetValue(null, settings);
        }
        previousMetadataOverlay = null;
    }
    private static bool Escape() => ui?.HandleEscape() ?? false;
    private static void Tick(float deltaTime)
    {
        if (GameMain.Instance?.HasLoaded != true || GameMain.Instance.LoadingScreenOpen || Screen.Selected == null) return;
        ui ??= new PlayerUI();
        SharedAccountsClient.Update();
        MusicPlayer.Update();
        RoomsClient.Update();
        ui.Update();
    }
    public void Dispose()
    {
        hooks?.DeregisterHook<PluginOnPostUpdateDelegate>(Tick);
        hooks?.DeregisterHook<PluginHandleEscapeKeyDelegate>(Escape);
        ui?.Dispose();
        ui = null;
        PlayerFonts.Dispose();
        RoomsClient.Dispose();
        MusicPlayer.Dispose();
        MusicBridge.Dispose();
    }
}
