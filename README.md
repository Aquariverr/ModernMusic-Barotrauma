# Modern Music · 潜渊症版

在《潜渊症》里按 **Ctrl+M** 打开播放器。可以自己听，也可以和同船玩家同步播放。移植自 Aquariverr 的 Minecraft Modern Music 1.0.5。

## 开始收听

1. 将完整的 `Modern Music` 文件夹放入游戏的 `LocalMods`，在主菜单的「模组」中启用并应用。检测到未确认的插件 DLL 时，游戏会显示自定义代码警告。游戏按 DLL 的完整路径和文件哈希记录确认。
2. 按 **Ctrl+M** 打开播放器。搜索框左侧依次提供网易云音乐、QQ 音乐、酷狗音乐、B 站、抖音、服务器音频和本地音频。切换来源时保留输入内容。
3. 输入歌名或歌手并回车。结果行的播放键可以马上听歌，加号只把歌放进目标队列。点「多选」可以跨页整理。粘贴可识别的歌曲、歌单或网易云专辑链接时，操作按钮会显示对应的导入动作；纯 ID 可手动选择输入类型。
4. 默认双栏布局左侧显示封面和同步歌词，右侧显示队列。点顶部的「曲库布局」把队列和搜索结果放在左侧，右侧保留正在播放的信息，底部播放条在浏览时始终可用。点同一处的「双栏布局」切回。在「HUD 与快捷键」可选紧凑、标准、大字三档字号。

支持 Windows x64 和原生 Linux x64（glibc）的《潜渊症》**1.15.38.1** 客户端及专用服务器。游戏插件按需启动随包的 .NET 音乐服务，通过本机回环地址通信。玩家和服主无需另装 Java 或 .NET。歌曲从默认音频设备输出，模组音量与本机静音开关可独立控制。

Linux 客户端需要 FFmpeg 和 SDL2。在 Debian 12 上运行 `sudo apt install ffmpeg libsdl2-2.0-0`，然后将 `Modern Music` 目录放入游戏的 `LocalMods/`。专用服务器的共享账号服务可以在无图形界面、无声卡的环境运行，无需安装这两个播放组件。如果解压工具丢失了可执行权限，在模组目录运行 `chmod +x Linux/Bridge/ModernMusic.Bridge`。

在任一在线来源粘贴 B 站或抖音的公开视频链接、短链或分享文本后回车。首次添加到空个人队列时会自动播放。有点歌权限时可从群组页直接添加。

- B 站可直接输入 BV 号或 AV 号，例如 `BV1GJ411x7h7` 和 `AV80433022`。选中 B 站后也可只输入 AV 号的数字。链接里的 `?p=2` 选择第 2 个分 P。
- 选中抖音后也可直接输入视频 ID。Linux 使用 FFmpeg 解码 MP3 和视频中的 AAC 音轨，Windows 使用 Media Foundation。在线音频最多下载 64 MiB，解码后的 PCM 上限为 200 MiB。

## 曲库、外观与账号

- 个人可以保存 64 个队列，每个队列最多 400 首。一个队列可以混合不同平台和本机音频，跨页选择结果后可以批量添加。
- 点击队列名称可选择、新建或重命名队列。鼠标移到曲目上或用方向键选中后会显示行末操作。误删单曲后可在五秒内点「撤销」恢复原位。队列标题旁的定位键可跳到正在播放的个人队列及页码。
- 在个人或群组队列右键曲目，选择「多选」，再用左键勾选歌曲。也可按住 `Ctrl` 逐项选择、按住 `Shift` 选择连续曲目、用 `Ctrl+A` 跨页全选。多选时用垃圾桶或 `Delete` 移除所选，使用队列顶部的加号可在个人和群组队列之间批量加歌，按 `Esc` 退出多选。
- 清空或批量移除会显示队列名称和待移除曲目数，确认后执行。群组移除需要 DJ 或管理权限。在队列管理页右键已保存的队列，可以在确认后删除整个队列。
- 迁移原版收藏时，在播放器主页将 Minecraft 实例的 `config/modernmusic-queues.json` 拖入游戏。导入会合并同名队列、跳过重复在线歌曲，保留队列顺序、播放模式及选曲。本机与服务器音频需要重新添加相应文件。
- 在「本机音频」打开目录或拖入 MP3、WAV，单文件上限为 32 MiB。首次添加到当前空队列时会开始播放。
- 点右上角的调色板可切换十种原版主题。机械动力、应用能源 2、新生魔艺、星辉魔法采用原版像素贴图，封面取色主题随当前曲目变化。「HUD 与快捷键」可开关独立的译词行，并调整 HUD 透明度及快捷键。打开「HUD 预览」后可拖动卡片，用滚轮或滑块缩放，点「完成」保存。
- 在「HUD 与快捷键」可启用或预览回合迷你播放条。预览时拖动封面移动，将鼠标放在播放条上滚动可缩放。歌词 HUD 和迷你播放条共用位置与缩放设置。点迷你播放条的歌名可以打开完整播放器。收听时鼠标移到 HUD 上会显示播放、下一首和队列按钮。加入群组后，队列按钮打开群组队列，群主、管理员和 DJ 可以控制全组播放，其他成员可以在 HUD 上切换本机静音。可选的本机静音快捷键初始为空，静音期间进度继续前进，再按一次恢复自己的音量。
- 「平台账号」支持 Cookie 或扫码登录，网易云另有短信登录。个人账号的头像显示在播放器右上角的「平台账号」按钮和个人账号页。当前平台使用服务器共享账号时，账号按钮右下角显示原版的共享标记，共享不可用时使用错误色。歌曲能否完整播放取决于平台、地区和账号授权。选择记住登录后，Windows 使用当前用户的 DPAPI 保存会话。Linux 会话以明文保存在当前用户的私有文件中，新建目录权限为 `0700`，文件权限为 `0600`。
- Windows 本机数据位于 `%LOCALAPPDATA%\ModernMusic-Barotrauma`。Linux 位于 `$XDG_DATA_HOME/ModernMusic-Barotrauma`，默认是 `~/.local/share/ModernMusic-Barotrauma`。其中 `audio/` 存放本机曲库，`player.json` 保存队列和显示设置，`accounts/` 存放个人登录状态。

## 联机收听

房主或专用服务器与参与收听的玩家启用相同版本。进入「群组」可以加入公共群组，创建私人群组并分享邀请码，或与同阵营船员一起听。房间同步当前歌曲、进度和暂停状态，听众可以只将本机静音。点歌者可加歌，DJ 可控制播放，房主或公共群组管理员可管理成员权限。

服务器音频可加入个人或群组队列。房主或拥有「管理权限」权限的管理员可从播放器上传 MP3、WAV。服主也能把文件放入服务器多人存档目录下的 `ModernMusic/audio-<端口>/`，玩家随后刷新服务器音频列表。群组数据按服务器端口保存。

原版的 FTB Teams 收听在这里对应游戏阵营。未选择共享来源时，在线歌曲由各听众通过本机账号或访客会话播放。

### 服务器共享账号

联机双方需要启用本移植版 **1.0.0** 以使用共享账号。主机和专用服务器按需启动同一个随包音乐服务来管理共享账号。网易云音乐、QQ 音乐和酷狗音乐可以分别绑定账号并配置使用权限。

1. 房主或拥有「管理权限」的管理员打开「平台账号」，选择平台，再进入「共享来源 → 管理共享账号」。同一时间只有一位管理员能编辑。
2. 粘贴专用账号的 Cookie 或浏览器导出的 JSON，然后点「绑定服务器账号」。网易云也可以扫码绑定。绑定后自动保存在服务器上，服务重启时会重新验证。
3. 开启共享，并将使用范围设为「所有玩家」或「仅管理员」。关闭共享会停止该平台的共享播放并保留登录。更换账号前，先点「退出并移除账号」并确认。
4. 玩家在「共享来源」选择「使用服务器共享账号」。勾选「保持共享账号登录」后，下次连接同一服务器时会自动选择该平台的共享账号。个人队列和群组都可使用共享来源。群组会在切换后重新同步，个人队列可重新点播放。

共享账号页不显示头像。搜索、歌单和歌词由本机读取。服务器只向获准的玩家返回短时有效的播放链接，玩家直接从音乐平台下载音频。服务器登录记录按上述平台方式保存在多人存档目录下的 `ModernMusic/shared-accounts-<端口>/private/`。

## 从源码构建

以下命令使用 PowerShell 7.4 和带 .NET 8 目标包的 .NET SDK（8 或更高版本）。首次构建会从 NuGet 还原音频、图像、二维码及目标平台的 .NET 运行时组件。在项目根目录运行以下命令。构建脚本会检查游戏版本，并选用匹配的游戏程序集。

```powershell
./scripts/build.ps1 -GameDir 'E:\SteamLibrary\steamapps\common\Barotrauma'
./scripts/test-playback.ps1
./scripts/test-client.ps1
./scripts/test-rooms.ps1
./scripts/test-accounts.ps1
./scripts/test-ui.ps1
./scripts/install.ps1 -GameDir 'E:\SteamLibrary\steamapps\common\Barotrauma'
```

Linux 示例使用原生游戏安装目录。脚本默认选择当前操作系统，只有专服文件时可用 `-Target Server`。

```sh
game="$HOME/.local/share/Steam/steamapps/common/Barotrauma"
pwsh ./scripts/build.ps1 -GameDir "$game"
pwsh ./scripts/test-playback.ps1
pwsh ./scripts/test-accounts.ps1
pwsh ./scripts/test-client.ps1 -GameDir "$game"
pwsh ./scripts/test-rooms.ps1 -GameDir "$game"
pwsh ./scripts/install.ps1 -GameDir "$game"
```

无声卡的 Linux 测试机可以用 `SDL_AUDIODRIVER=dummy pwsh ./scripts/test-playback.ps1` 检查播放控制和进度。

成品位于 `dist/Modern Music/`。Linux 使用 `Linux/Client/ModernMusic.dll`、`Linux/Server/ModernMusic.dll` 和自包含服务 `Linux/Bridge/ModernMusic.Bridge`。Windows 使用 `Windows/Client/`、`Windows/Server/` 和 `Bridge/ModernMusic.Bridge.exe`。两次构建可以写入同一个模组目录，供两种平台共同分发。

交叉编译时显式指定 `-Platform Linux` 或 `-Platform Windows`。`-ReferenceDir` 指向对应平台的游戏程序集，`-LibraryDir` 指向含该平台 MonoGame 和 Steamworks 的目录，`-GameDir` 提供同版游戏的通用依赖。游戏厂商提供了与 1.15.38.1 对应的[游戏程序集](https://www.nuget.org/packages/Barotrauma.ReferenceAssemblies.Vanilla/1.15.38.1)和[依赖程序集](https://www.nuget.org/packages/Barotrauma.ReferenceAssemblies.Libraries/1.15.38.1)。

音乐平台、账号和音频处理的 C# 源码位于 `bridge/Service/`，游戏插件位于 `CSharp/`。

升级时向安装脚本传入已装版本对应的发布包，如 `-PreviousRelease './dist/ModernMusic-Barotrauma-1.3.1-Windows.zip'`。脚本核对已装文件后，将旧版保存在游戏目录的 `ModernMusic-backups`，再安装新版。Windows 离屏 UI 测试从游戏目录读取渲染器和界面资源，将结果写到 `build/ui-test/`。

原作代码、图标和主题贴图采用 MIT 许可，见 `LICENSE`。界面使用原作的 Modern Music UI Sans，来自 Noto Sans SC，其 SIL 开放字体许可证随附于 `Assets/fonts/NotoSansSC-OFL.txt`。其他随包组件的许可声明位于对应平台的 `Bridge/licenses/` 目录。
