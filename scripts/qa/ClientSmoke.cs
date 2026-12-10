using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

// Load the shipped DLL and its real game dependencies. All test audio, settings and accounts
// live in the disposable directory supplied by the caller.
internal static class ClientSmoke
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private sealed class GameContext(string game) : AssemblyLoadContext
    {
        protected override Assembly Load(AssemblyName name)
        {
            if ((name.Name == "System" || name.Name.StartsWith("System.") || name.Name.StartsWith("Microsoft.Win32."))
                && name.Version.Major <= 8) return null;
            string file = Path.Combine(game, name.Name + ".dll");
            return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
        }
    }
    private static void Main(string[] args)
    {
        string game = Path.GetFullPath(args[0]), mod = Path.GetFullPath(args[1]), temp = Path.GetFullPath(args[2]);
        var assembly = new GameContext(game).LoadFromAssemblyPath(Path.Combine(mod, OperatingSystem.IsLinux() ? "Linux" : "Windows", "Client", "ModernMusic.dll"));
        var entry = assembly.GetTypes().Single(t => t.GetInterfaces().Any(i => i.FullName == "Barotrauma.Plugins.IBarotraumaPlugin"));
        if (entry.Name != "ModernMusicPlugin") throw new Exception("Unexpected game entry point");
        var paths = assembly.GetType("ModernMusic.MusicPaths", true);
        paths.GetProperty("ModDirectory", Static).SetValue(null, mod);
        paths.GetProperty("DataDirectory", Static).SetValue(null, temp);
        string dir = Directory.CreateDirectory(Path.Combine(temp, "audio")).FullName;
        string filename = "本机音乐测试.wav";
        using (var sound = new BinaryWriter(File.Create(Path.Combine(dir, filename))))
        {
            int rate = 22050, length = rate * 4;
            sound.Write(Encoding.ASCII.GetBytes("RIFF")); sound.Write(36 + length);
            sound.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); sound.Write(16);
            sound.Write((short)1); sound.Write((short)1); sound.Write(rate); sound.Write(rate * 2);
            sound.Write((short)2); sound.Write((short)16);
            sound.Write(Encoding.ASCII.GetBytes("data")); sound.Write(length);
            for (int frame = 0; frame < length / 2; frame++)
                sound.Write((short)(8000 * Math.Sin(2 * Math.PI * 220 * frame / rate)));
        }
        var bridge = assembly.GetType("ModernMusic.MusicBridge", true);
        var player = assembly.GetType("ModernMusic.MusicPlayer", true);
        object Call(string method, params object[] values) => player.GetMethod(method, Static).Invoke(null, values);
        T Get<T>(string property) => (T)player.GetProperty(property, Static).GetValue(null);
        string error = null;
        bool ended = false;
        player.GetEvent("Failed", Static).AddEventHandler(null, (Action<string>)(reason => error = reason));
        player.GetEvent("Ended", Static).AddEventHandler(null, (Action)(() => ended = true));
        void Wait(Func<bool> predicate, int timeoutSeconds = 15)
        {
            var timer = Stopwatch.StartNew();
            do {
                Call("Update");
                if (error != null) throw new IOException(error);
                if (predicate()) return;
                Thread.Sleep(25);
            } while (timer.Elapsed < TimeSpan.FromSeconds(timeoutSeconds));
            throw new TimeoutException("Playback state did not advance");
        }
        bridge.GetMethod("Initialize", Static).Invoke(null, null);
        try
        {
            object track = Activator.CreateInstance(assembly.GetType("ModernMusic.MusicTrack", true));
            track.GetType().GetProperty("Id").SetValue(track, filename);
            track.GetType().GetProperty("Source").SetValue(track, "local");
            // Reproduce the affected configuration with the game's background music slider at zero.
            var gameAssembly = AssemblyLoadContext.GetLoadContext(assembly).LoadFromAssemblyName(new AssemblyName("Barotrauma"));
            var settingsType = gameAssembly.GetType("Barotrauma.GameSettings", true);
            var configType = settingsType.GetNestedType("Config", BindingFlags.Public | BindingFlags.NonPublic);
            object config = configType.GetMethod("GetDefault", Static).Invoke(null, null);
            var audioField = configType.GetField("Audio");
            object audio = audioField.GetValue(config);
            audio.GetType().GetField("MusicVolume").SetValue(audio, 0f);
            audio.GetType().GetField("MuteOnFocusLost").SetValue(audio, false);
            audioField.SetValue(config, audio);
            settingsType.GetField("currentConfig", Static).SetValue(null, config);
            player.GetProperty("Volume", Static).SetValue(null, .4f);
            float expectedGain = (float)Call("CurrentGain");
            if (expectedGain != .4f) throw new Exception("Zero game music volume suppressed the Modern Music output");
            var status = (Task<JsonElement>)bridge.GetMethod("Account", Static)
                .Invoke(null, new object[] {"netease", "status", "", "", false});
            if (status.GetAwaiter().GetResult().GetProperty("loggedIn").GetBoolean()) throw new Exception("Test data not isolated");
            player.GetProperty("WaveformVisible", Static).SetValue(null, true);
            Call("Play", track, 0d);
            // The local clock advances between bridge snapshots. Wait for a sample from the tone.
            Wait(() => Get<bool>("IsPlaying") && Get<double>("Position") > .05 &&
                    Get<IReadOnlyList<float>>("Waveform") is { Count: 64 } wave && wave.Any(level => level >= .1f));
            var mute = player.GetProperty("LocalMuted", Static);
            double beforeMute = Get<double>("Position");
            mute.SetValue(null, true);
            Wait(() => Get<double>("Position") > beforeMute + .1);
            if (!Get<bool>("IsPlaying") || (float)Call("CurrentGain") != 0 || Get<float>("Volume") != .4f)
                throw new Exception("Mute changed transport or discarded the user's volume");
            mute.SetValue(null, false);
            if ((float)Call("CurrentGain") != expectedGain) throw new Exception("Restore volume mismatch");
            Call("Pause");
            if (Get<IReadOnlyList<float>>("Waveform").Count != 0) throw new Exception("Paused waveform still visible");
            Call("Seek", 1.1);
            Wait(() => Get<bool>("IsPaused") && Get<double>("Duration") == 2);
            Call("Resume");
            player.GetProperty("WaveformVisible", Static).SetValue(null, false);
            if (Get<IReadOnlyList<float>>("Waveform").Count != 0) throw new Exception("Hidden player still shows a waveform");
            Wait(() => ended);
            Console.WriteLine("PASS: native client, local WAV tone with game music volume at zero, mute/restore, pause/seek/end.");

            if (args.Contains("--live-video"))
            {
                player.GetProperty("Volume", Static).SetValue(null, 0f);
                player.GetProperty("WaveformVisible", Static).SetValue(null, true);
                foreach (var sample in new[] {
                    (Source: "bilibili", Reference: "AV80433022"),
                    (Source: "douyin", Reference: "分享 https://v.douyin.com/qyEDNnBNMCc/")
                })
                {
                    var request = (Task)bridge.GetMethod("Import", Static).Invoke(null,
                        new object[] {"netease", "song", sample.Reference});
                    request.GetAwaiter().GetResult();
                    var result = (System.Collections.IEnumerable)request.GetType().GetProperty("Result").GetValue(request);
                    object video = result.Cast<object>().Single();
                    if ((string)video.GetType().GetProperty("Source").GetValue(video) != sample.Source)
                        throw new Exception("Video platform was not detected from the reference");
                    Call("Play", video, 0d);
                    Wait(() => Get<bool>("IsPlaying") && Get<double>("Position") > .05 &&
                        Get<IReadOnlyList<float>>("Waveform").Any(level => level > .02f), 60);
                    Console.WriteLine($"PASS: native client imported and played public {sample.Source} video.");
                    Call("Stop");
                }
            }
        }
        finally { Call("Dispose"); bridge.GetMethod("Dispose", Static).Invoke(null, null); }
    }
}
