using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModernMusic;
public sealed partial class PlayerUI
{
    private const int BilibiliSource = 3, DouyinSource = 4, ServerSource = 5, LocalSource = 6;
    private static readonly string[] Sources =
    {
        "netease",
        "qq",
        "kugou",
        "bilibili",
        "douyin",
        "server",
        "local"
    };
    private static readonly string[] Platforms =
    {
        "网易云音乐",
        "QQ 音乐",
        "酷狗音乐",
        "B 站",
        "抖音",
        "服务器音频",
        "本地音频"
    };
    private static bool IsVideoSource(int source) => source is BilibiliSource or DouyinSource;
    private static bool IsFileSource(int source) => source is LocalSource or ServerSource;
    private static readonly string[] Kinds =
    {
        "搜索",
        "歌曲 ID / 链接",
        "歌单 ID / 链接",
        "专辑 ID / 链接"
    };
    private static readonly string[] KindCodes =
    {
        "",
        "song",
        "playlist",
        "album"
    };
    private int platform, kind, browseGeneration, resultOffset, targetQueue = -1;
    private bool toRoom, managingQueues, searching;
    private string query = "", lastSearch = "";
    private GUITextBox browseBox;
    private IReadOnlyList<MusicTrack> results = Array.Empty<MusicTrack>();
    private readonly Dictionary<string, MusicTrack> selection = new(StringComparer.Ordinal);
    private readonly object importLock = new();
    private int importCount;
    private void BuildQueues()
    {
        var queue = SelectedQueue;
        if (managingQueues)
        {
            var name = Input(body, 0, 0, .46f, .14f, queue.Name, "输入队列名称");
            name.MaxTextLength = 60;
            Button(body, .47f, 0, .16f, .14f, "新建", () =>
            {
                string title = name.Text.Trim();
                if (title.Length == 0 || prefs.Queues.Any(q => q.Name == title))
                {
                    status = "请输入未使用的队列名称";
                    return;
                }

                if (prefs.Queues.Count >= 64)
                {
                    status = "最多保存 64 个队列";
                    return;
                }

                prefs.Queues.Add(new PersonalQueue { Name = title });
                prefs.QueueIndex = prefs.Queues.Count - 1;
                Save();
                refresh = true;
            });
            Button(body, .64f, 0, .19f, .14f, "重命名", () =>
            {
                string title = name.Text.Trim();
                if (title.Length == 0 || prefs.Queues.Any(q => q != queue && q.Name == title))
                {
                    status = "请输入未使用的队列名称";
                    return;
                }

                queue.Name = title;
                Save();
                refresh = true;
            });
            Button(body, .84f, 0, .16f, .14f, "返回", () =>
            {
                managingQueues = false;
                refresh = true;
            });
            var choices = SkinList(Rect(body, 0, .18f, 1, .82f));
            foreach (var candidate in prefs.Queues)
            {
                var r = Row(choices);
                void OpenQueue()
                {
                    prefs.QueueIndex = targetQueue = prefs.Queues.IndexOf(candidate);
                    managingQueues = false;
                    Save();
                    refresh = true;
                }
                var open = Button(r, .01f, .07f, .98f, .85f, candidate.Name + "   ·   " + candidate.Tracks.Count + " 首",
                    OpenQueue, tooltip: "右键管理已保存的队列");
                open.OnSecondaryClicked = (_, _) =>
                {
                    ShowChoices(open, new[] { "打开队列", "删除队列" }, -1,
                        index => { if (index == 0) OpenQueue(); else ConfirmDeleteSavedQueue(candidate); });
                    return true;
                };
            }

            return;
        }

        BuildQueueList(queue);
    }

    private void ConfirmDeleteSavedQueue(PersonalQueue queue)
    {
        var original = queue.Tracks.ToArray();
        ShowQueueConfirmation("删除队列", queue.Name, original.Length, () =>
        {
            if (!prefs.Queues.Contains(queue) || !original.SequenceEqual(queue.Tracks))
            {
                status = "队列已更新，请重新选择";
                return;
            }
            var active = SelectedQueue;
            var target = TargetQueue();
            int removed = prefs.Queues.IndexOf(queue);
            if (playingQueue == queue) StopPersonal();
            prefs.Queues.RemoveAt(removed);
            if (prefs.Queues.Count == 0) prefs.Queues.Add(new PersonalQueue());
            prefs.QueueIndex = active == queue ? Math.Min(removed, prefs.Queues.Count - 1) : prefs.Queues.IndexOf(active);
            targetQueue = target == queue ? prefs.QueueIndex : prefs.Queues.IndexOf(target);
            removedTracks.RemoveAll(removal => removal.Queue == queue);
            if (selectionQueue == queue) personalSelection.Clear();
            status = $"已删除「{queue.Name}」";
            Save();
            refresh = true;
        });
    }

    private static string TrackArtist(MusicTrack track) => track == null ? "" : track.Source switch
    {
        "local" => "本机音频",
        "server" => "服务器音频",
        _ => track.Artist
    };
    private void SharedLibraryChanged()
    {
        if (!string.IsNullOrWhiteSpace(SharedAudioClient.Notice))
            status = SharedAudioClient.Notice;
        if (Sources[platform] == "server")
            SetServerResults();
        else if (Sources[platform] == "local" && tab == 1)
            RefreshResultPage();
    }

    private void SetServerResults()
    {
        results = SharedAudioClient.Library.Where(t => t.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        resultOffset = 0;
        searching = false;
        RefreshResultPage();
    }

    private static bool AudioFile(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) || ext.Equals(".wav", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<MusicTrack> LocalTracks(string text)
    {
        Directory.CreateDirectory(MusicPaths.AudioDirectory);
        return new DirectoryInfo(MusicPaths.AudioDirectory).EnumerateFiles()
            .Where(f => AudioFile(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0 &&
                f.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(512)
            .Select(f => new MusicTrack { Source = "local", Id = f.Name, Title = Path.GetFileNameWithoutExtension(f.Name) })
            .ToList();
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(MusicPaths.AudioDirectory);
            Process.Start(new ProcessStartInfo(MusicPaths.AudioDirectory) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            status = MusicPaths.AudioDirectory;
        }
    }

    private void FileDropped(object sender, FileDropEventArgs e)
    {
        if (disposed || window == null || string.IsNullOrWhiteSpace(e.FilePath))
            return;
        if (tab == 0 && Path.GetExtension(e.FilePath).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            string file = e.FilePath;
            Run(() => Task.FromResult(MinecraftQueues.Read(file)), incoming =>
            {
                status = incoming.MergeInto(prefs);
                targetQueue = prefs.QueueIndex;
                Save();
                refresh = true;
            }, _ => status = "队列导入失败，请选择有效的 Minecraft 版 modernmusic-queues.json（最多 16 MiB）");
            return;
        }

        if (tab == 0 && Sources[platform] is "local" or "server" && AudioFile(e.FilePath))
            Navigate(1);
        if (tab != 1 || Sources[platform] is not ("local" or "server"))
            return;
        if (!AudioFile(e.FilePath))
        {
            status = "请选择 MP3 或 WAV 文件";
            return;
        }

        if (Sources[platform] == "server")
        {
            if (SharedAudioClient.CanUpload)
                SharedAudioClient.UploadFile(e.FilePath);
            else
                status = "上传服务器音频需要管理员权限";
            return;
        }

        if (importCount >= 32)
        {
            status = "一次最多导入 32 个文件";
            return;
        }

        importCount++;
        string path = e.FilePath;
        Run(() =>
        {
            lock (importLock)
            {
                var input = new FileInfo(path);
                if (!input.Exists || input.Length <= 0 || input.Length > 32 * 1024 * 1024)
                    throw new IOException("单个音频文件须在 32 MiB 以内");
                Directory.CreateDirectory(MusicPaths.AudioDirectory);
                string name = input.Name;
                string target = Path.Combine(MusicPaths.AudioDirectory, name);
                if (!string.Equals(input.FullName, target, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    for (int i = 2; File.Exists(target); i++)
                    {
                        name = Path.GetFileNameWithoutExtension(input.Name) + " (" + i + ")" + input.Extension;
                        target = Path.Combine(MusicPaths.AudioDirectory, name);
                    }

                    string staging = Path.Combine(MusicPaths.AudioDirectory, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        File.Copy(path, staging);
                        File.Move(staging, target);
                    }
                    finally
                    {
                        if (File.Exists(staging))
                            File.Delete(staging);
                    }
                }

                return Task.FromResult(name);
            }
        }, name =>
        {
            importCount--;
            status = "已导入 " + name;
            if (Sources[platform] == "local")
            {
                Search(0);
                var t = new MusicTrack
                {
                    Source = "local",
                    Id = name,
                    Title = Path.GetFileNameWithoutExtension(name)
                };
                selection[t.Key] = t;
            }
        }, error =>
        {
            importCount--;
            status = error;
        });
    }
}
