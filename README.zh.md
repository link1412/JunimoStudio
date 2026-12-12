# 祝尼魔乐团 Junimo Orchestra

给星露谷加 17 种乐器方块，覆盖全部 General MIDI 音色。走过方块它就会响；右键打开草莓牛奶配色的调音面板。还有三种祝尼魔会帮你演奏。1.0.2 新增[祝尼魔指挥台](#指挥台不懂乐理也能铺一首曲子)：选一首 MIDI，它帮你把方块摆好。

**[English](README.md)** · **[下载](https://github.com/link1412/JunimoStudio/releases)** · **[N 网](https://www.nexusmods.com/stardewvalley/mods/53635)**

![海边一排 17 种方块](JunimoOrchestra/docs/screenshots/blocks.png)

## 安装

1. 安装 [SMAPI](https://smapi.io/) 4.0 或更高版本（星露谷 1.6）。
2. 把发布包解压到游戏的 `Mods` 文件夹，会得到两个文件夹：`JunimoOrchestra` 是模组本体，`[JO] Custom` 放你自己的音色库和贴图（更新模组不会动它）。
3. 启动游戏，配方一开始就会：17 种方块（5 木材 + 5 纤维做 100 个）、祝尼魔跑道和指挥台。

**示例存档**：[JunimoOrchestra-showcase-save.zip](https://github.com/link1412/JunimoStudio/releases/download/v1.0.0/JunimoOrchestra-showcase-save.zip) 是一个房子下面摆好四排曲子的农场：《致爱丽丝》（两种摆法）、德彪西《第一阿拉伯风格曲》、莫扎特《弦乐小夜曲》。解压到存档文件夹（Windows：`%AppData%\StardewValley\Saves`；macOS 和 Linux：`~/.config/StardewValley/Saves`），载入 Maestro 的农场，用 100% 的速度沿着每条小路从左往右跑。

## 怎么玩

| 操作 | 效果 |
|---|---|
| 走到方块旁边 | 演奏（站着不动不会重复） |
| 鼠标停在方块上 | 显示音色和音符，以及从哪些格子能触发它 |
| 按住左 Alt（Mac 上是 Option） | 画面里每个方块都标出自己的音 |
| 右键方块 | 打开调音面板；空格试听 |
| `[` / `]` / `\` | 走慢一点 / 快一点 / 回到 100%（25%–200%；按住 Shift 每次 5%） |

一排方块就是跟着脚步走的曲子。100% 速度跑一格 0.2 秒，所以一格可以是 75 BPM 的十六分音符，或者 150 BPM 的八分音符；慢歌就走慢一点，头顶的小牌子会显示走一格要多久。一个方块也可以装一整小节，按它自己的速度排好时间，下一个方块放在下一小节开始的位置。

方块拆下来再放下去，设置还在；设置不同的方块不会叠在一起。面板里的**复制 / 粘贴**会复制整块设置，也会复制到系统剪贴板，可以发给朋友。

## 调音面板

| 音色 | 音符 | 全局 |
|---|---|---|
| ![音色页](JunimoOrchestra/docs/screenshots/zh-sound.png) | ![音符页](JunimoOrchestra/docs/screenshots/zh-notes.png) | ![全局页](JunimoOrchestra/docs/screenshots/zh-global.png) |

- **音色**：GM 的 16 个乐器家族加一套架子鼓，每族 8 个音色，还有它们的变体。自带的音色库（GeneralUser GS）有全部 128 个 GM 音色、133 个变体和 13 套鼓组。骰子随机挑一个。
- **音符**：简化音符页按八度和音名选音，时值和延迟照乐谱上的写法选，可以照着乐谱一个方块一个方块地调。完整的钢琴卷帘（在全局页打开）有全部 128 个音高、力度和精确的 MIDI tick，一个方块最多 64 个音。
- **效果**：混响、合唱、颤音、声像；谁能触发（自己、村民、小动物），从多远触发（直线上最远 8 格）。
- **全局**：本存档的速度、触发距离、混响空间、移调，没单独设置的方块都跟着它；我自己的音量、显示偏好和音色库。

<details>
<summary>音符页的鼠标和键盘操作</summary>

简化音符页：

| 操作 | 效果 |
|---|---|
| 点上面的音 | 选中它（并试听） |
| 点八度 / 音名 | 把选中的音换过去（C-1 到 G9） |
| 点时值 | 全音符到十六分音符；小圆点是附点，再长一半 |
| 点延迟 | 踩到以后晚多久响（0 是马上响） |
| + / 垃圾桶 | 在同一时刻再加一个音（和弦）/ 删掉选中的音 |

完整音符页：

| 操作 | 效果 |
|---|---|
| 左键琴键 | 把选中的音换成这个音高（没有选中的音时加一个） |
| 右键琴键 | 在同一时刻叠一个音；已有则移除 |
| 左键空白处 | 在那个位置加一个音 |
| 拖音符 / 拖音符上沿 | 改延迟和音高 / 改时值（吸附到其他音的边缘和每 120 tick） |
| 右键音符（或 Delete） | 删除 |
| ← → / ↑ ↓ | 选中的音移半音 / 移八度 |
| 按住 Shift | ± 和拖动都精确到 1 tick |
| 点数字 | 直接输入，Enter 确认 |

</details>

## 指挥台：不懂乐理也能铺一首曲子

![指挥台、祝尼魔跑道和它摆出来的方块，正跑到一半](JunimoOrchestra/docs/screenshots/conductor.png)

1. 合成**祝尼魔跑道**（5 木材 + 5 纤维做 100 格）和**祝尼魔指挥台**（20 木材 + 20 纤维）。
2. 铺一条一格宽的跑道，形状随意，可以拐弯，不能分叉。指挥台放在跑道的一头。
3. 右键指挥台：选一首 MIDI、开关声部（点 ▶ 单独试听某个声部），点**预览**看方块会摆在哪，点**生成**。
4. 从指挥台那头沿跑道跑过去。走在跑道上会自动按这首曲子的速度跑。

![沿跑道跑过去，方块一边响一边跳](JunimoOrchestra/docs/screenshots/conductor-run.gif)

![指挥台面板](JunimoOrchestra/docs/screenshots/zh-conductor.png)

- 自带 4 首公版曲。自己的 `.mid` 放进 `[JO] Custom/midi/`（更新模组不会动它）或 `JunimoOrchestra/midi/`。
- 还没铺跑道时，面板就会告诉你这首要铺多少格。跑道不够长时走速会自动放慢（最低 50%），再短就只放得下前面一段。
- 跑道是长着小花、印着祝尼魔的苔藓小路。嫌它占地方，勾上面板里的“隐藏跑道”就不画了，照常能跑；手里拿着跑道地砖、镐或斧头时会半透明显示，方便改路线。
- **方块疏密**在面板上选：“细”（默认）尽量一个方块一个音，和弦沿着跑道往外排成一列（最远 4 格），跑过去整列一起跳，实在没空位的地方才合在一块；“中”大约一拍一块；“粗”一小节一块。改了要重新点“生成”。
- **速度**记在指挥台上，只管它那条跑道：面板上加减，或在跑道上按 `[` `]`，整首曲子跟着快慢；“重置速度”（或 `\`）回到合适的速度。下了跑道还是平常的走路速度。
- 生成的方块只认自己那一格跑道（鼠标停上去会标出是哪一格），所以跑道挨得近也不会串音。两条跑道之间空三格，和弦最排得开。
- 点**生成**后，戴安全帽的祝尼魔会沿跑道冒出来开工，几秒钟盖完。摆出来的方块用原版长笛块（鼓声部是鼓块）的样子，声音还是各声部的乐器。
- 生成的就是乐器方块，右键能改；敲下来重新摆，就和手动摆的方块一样，走到旁边就响。生成不花材料，**清除**只拿走这台指挥台自己摆的方块，不返还物品。
- 敲下指挥台时，它摆的方块一起清掉。曲子它记着，重新放下点**生成**就回来了。
- 方向是你自己按的，每拐一个弯节拍可能差零点一两秒。

## 祝尼魔

修好社区中心后，祝尼魔会留给你三个配方（不要材料，一次 100 个）：

- **古典祝尼魔**：穿礼服，抱着气派的乐器（竖琴、三角钢琴、低音提琴、定音鼓……）
- **祝尼魔乐手**：真的在拉弓、拨弦、敲鼓
- **乐队祝尼魔**：从祝尼魔小屋里跑出来的祝尼魔，拿着这一族的乐器（键盘、键盘吉他、电吉他、麦克风、架子鼓……）

它们和方块一样演奏，调成什么乐器就换上什么乐器。

## 换音色库和贴图

放在 `Mods/[JO] Custom` 里（详细说明见里面的 `README.txt`）：

- **`soundfonts/`**：放进 `.sf2`，在全局页用 ‹ › 选。音色名、变体和鼓组都跟着音色库走。加载不了的话继续用自带的，并提示原因。音色库是每个玩家自己选的。
- **`textures/`**：和 `JunimoOrchestra/assets/textures/` 里的图同名同尺寸的 png 会替换掉原图：方块、祝尼魔、物品图标、面板、小音符都能换。也可以用 Content Patcher 改，它们是游戏资源 `Mods/link1412.JunimoOrchestra/Blocks`、`Items`、`Classical`、`Band`、`Orchestra`、`UI`、`Fx`、`Track`、`Conductor`。
- **分享**：复制一份这个文件夹，起个自己的名字和 UniqueID。这样的文件夹可以同时装好几个。

## 用你自己的 VST® 3 乐器（macOS 和 Windows，测试版）

<img src="JunimoOrchestra/docs/vst-compatible.png" alt="VST Compatible" width="130" align="right">

1.1.0 的测试版里，钢琴类方块（钢琴、电钢琴、大键琴、击弦古钢琴）和鼓组方块可以不用音色库，改用你电脑上装好的 VST3 乐器发声：钢琴类方块共用一个乐器，鼓组方块共用另一个。

1. 在模组的同一个[发布页](https://github.com/link1412/JunimoStudio/releases)再下载 `JunimoOrchestra-VST3-macOS` 或 `JunimoOrchestra-VST3-Windows`，解压到 `Mods`，会得到 `[JO] VST3` 文件夹，和 `JunimoOrchestra` 并排。
2. 右键一个钢琴类或鼓组方块，打开**全局**页，在最下面一行用 ‹ › 选乐器。
3. 只有 Mac 要这一步：第一次用时，macOS 会拦下 `junimo-vst3`（负责跑乐器的程序），因为它没有经过苹果公证。关掉提示，打开「系统设置 > 隐私与安全性」，在 `junimo-vst3` 旁边点**仍然允许**（或**仍要打开**），再回到全局页点 **!**。系统再问一次的话，选打开。
4. 没有声音？很多乐器一开始没有选音色：点 **…** 打开乐器的窗口，选一个音色。关上窗口就记住了。

<img src="JunimoOrchestra/docs/screenshots/zh-vst3.png" alt="全局页，最下面一行选了 Keyscape" width="470">

方块的音量和离你的远近，会变成它弹得多用力。乐器崩溃或者加载不了时，方块改回用音色库。联机时别人听到的是他们自己的音色。

目前试过的：Mac 上，在游戏里是 Keyscape 和 sfizz，在游戏外是 Pianoteq 9 和 Surge；Windows 上只用 Surge 和 sfizz 跑过自动测试，还没有人在游戏里试过。

## 设置

都在面板的全局页、[Generic Mod Config Menu](https://www.nexusmods.com/stardewvalley/mods/5098)（可选）和 `config.json` 里：

| 设置 | 默认 | 作用 |
|---|---|---|
| `MasterVolume` | 100 | 所有方块的音量，0–127 |
| `SpatialAudio` | true | 离得越远越小声，左右声道跟着位置走 |
| `ShowLabels` | true | 鼠标停在方块上时显示音色和音符 |
| `NoteParticles` | true | 演奏时飘出小音符 |
| `HideTrack` | false | 不画祝尼魔跑道（照常能用） |
| `ShowNotes` | 左 Alt | 按住时每个方块标出自己的音 |
| `SimpleNotes` | true | 简化音符页；关掉是完整的钢琴卷帘 |
| `AutoLearnRecipes` | true | 自动学会配方 |
| `SpeedSlower` / `SpeedFaster` / `SpeedReset` | `[` / `]` / `\` | 走路速度的按键 |
| `SoundFont` | `""` | 留空 = 自带的；`内容包 UniqueID/文件名`，或者完整路径 |
| `FastAudio` | true | macOS：走到方块旁边后更快出声。有爆音就关掉 |
| `KeyboardPlugin` / `DrumPlugin` | `""` | macOS 和 Windows：钢琴类 / 鼓组方块用的 VST3 乐器（完整路径）；留空 = 用音色库 |

存档的速度、触发距离、混响空间、移调存在存档里。

<details>
<summary>和 MIDI 的对应</summary>

| 本模组 | MIDI |
|---|---|
| 音高 / 延迟 / 时值 | Note On/Off 的音符号、时间位置、间隔（四分音符 = 480 tick） |
| 力度 | Note On velocity |
| 乐器 | Bank Select（CC0）+ Program Change；鼓组 = bank 128 |
| 音量 / 混响 / 合唱 / 颤音 / 声像 | CC7 / CC91 / CC93 / CC1 / CC10 |
| 速度 | Set Tempo，每个方块一个 |

</details>

## 兼容性

- 星露谷 1.6 + SMAPI 4.0 以上，鼠标和键盘，中文和英文界面。在 macOS 上测过；Windows 和 Linux 上声音走游戏自己的音频输出，应该一样能用。VST3 乐器在 macOS 和 Windows 上能用。
- 联机还没有充分测试，指挥台完全没测过。每个方块的设置存在方块自己身上，装了模组的玩家听到的是同一个调子；存档的速度、触发距离、空间、移调暂时只对房主有效。
- 调音面板和指挥台面板还不支持手柄。

## 致谢与许可

- 音色库：**GeneralUser GS v2.0.3** by S. Christian Collins，可自由使用和随软件分发（`assets/licenses/GeneralUser-GS-LICENSE.txt`）。
- 合成器：**MeltySynth 2.4.1** by Nobuaki Tanaka，MIT 许可（`assets/licenses/MeltySynth-LICENSE.txt`），有几处修改，编进 `Junimo.Engine.dll`，程序集名是我们自己的，不会和其他带 MeltySynth 的模组冲突。
- VST3 乐器：由我们自己的 `junimo-vst3` 来跑，用 Steinberg 的 VST 3 SDK 3.8.1 编成，MIT 许可（`[JO] VST3` 里的 `LICENSE-VST3-SDK.txt`）。VST 是 Steinberg Media Technologies GmbH 的注册商标。
- 所有贴图都是用代码画的（`art/`）。模组自己的代码：MIT 许可（`LICENSE`）。星露谷和祝尼魔属于 ConcernedApe。

从源码构建：见 [docs/DEVELOPMENT.md](JunimoOrchestra/docs/DEVELOPMENT.md)。
