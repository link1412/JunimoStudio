Junimo Orchestra: your own VST® 3 instruments (macOS and Windows, beta)

With this folder, the piano blocks (pianos, electric pianos, harpsichord, clavinet) and the drum kit blocks of Junimo
Orchestra can play VST3 instruments installed on your computer. It needs Junimo Orchestra 1.1.0-beta.2 or later, and macOS 11
or 64-bit Windows 10 or later. The instruments aren't included: they're your own.

1. Put this whole folder, [JO] VST3, in the game's Mods folder, next to JunimoOrchestra.
2. In the game, right-click a piano block or a drum kit block, open the Global tab and pick the instrument with ‹ › on the
   last line. The piano blocks share one instrument, the drum kit blocks another.
3. Only on a Mac: the first time, macOS stops junimo-vst3 (the program in this folder that runs the instrument), because it
   was downloaded and Apple hasn't notarized it. To allow it: close the message, open System Settings > Privacy & Security,
   click Allow Anyway (or Open Anyway) next to junimo-vst3, then click ! in the Global tab. If macOS asks once more, let it
   open. Or do it in Terminal, once, with the path of your own Mods folder:
     xattr -d com.apple.quarantine "<Mods>/[JO] VST3/junimo-vst3"
4. No sound? Many instruments start without a patch: click … in the Global tab to open the instrument's window and pick
   one. Closing the window keeps it.

Good to know
- All piano blocks play the patch you picked, whatever instrument each is tuned to; all drum kit blocks play the drum
  instrument, which needs its drums on the General MIDI keys.
- A block's volume and its distance from you become how hard it strikes the notes.
- If the instrument crashes or can't be loaded, the blocks go back to the SoundFont and a message says so. What went wrong
  is in junimo-vst3.log (the drums' is junimo-vst3.drums.log). The logs and your patches are in:
    Mac:      ~/.config/StardewValley/JunimoOrchestra
    Windows:  %AppData%\StardewValley\JunimoOrchestra

junimo-vst3's source is in github.com/link1412/JunimoStudio (music/engine/plugin, MIT license). It's built with Steinberg's
VST 3 SDK (MIT license: LICENSE-VST3-SDK.txt).
VST is a registered trademark of Steinberg Media Technologies GmbH.


祝尼魔乐团：用你自己的 VST® 3 乐器（macOS 和 Windows，测试版）

有了这个文件夹，祝尼魔乐团的钢琴类方块（钢琴、电钢琴、大键琴、击弦古钢琴）和鼓组方块就能用你电脑上装好的 VST3 乐器
发声。需要祝尼魔乐团 1.1.0-beta.2 以上，系统要 macOS 11 以上或 64 位的 Windows 10 以上。乐器不包含在内，用的是你自己的。

1. 把整个 [JO] VST3 文件夹放进游戏的 Mods 文件夹，和 JunimoOrchestra 并排。
2. 在游戏里右键一个钢琴类方块（或鼓组方块），打开「全局」页，在最下面一行用 ‹ › 选乐器。钢琴类方块共用一个乐器，鼓组方块
   共用另一个。
3. 只有 Mac 要这一步：第一次用时，macOS 会拦下 junimo-vst3（这个文件夹里负责跑乐器的程序），因为它是下载来的，没有经过
   苹果公证。放行的办法：关掉提示，打开「系统设置 > 隐私与安全性」，在 junimo-vst3 旁边点「仍然允许」（或「仍要打开」），
   再回到「全局」页点 !。系统再问一次的话，选打开。也可以在终端里执行一次（换成你自己的 Mods 路径）：
     xattr -d com.apple.quarantine "<Mods>/[JO] VST3/junimo-vst3"
4. 没有声音？很多乐器一开始没有选音色：在「全局」页点 … 打开乐器的窗口，选一个音色。关上窗口就记住了。

要知道的
- 所有钢琴类方块都用你选的那个音色，不管方块自己调成了哪种琴；所有鼓组方块都用那个鼓乐器，它的鼓要在 General MIDI 的键位上。
- 方块的音量和离你的远近，会变成它弹得多用力。
- 乐器崩溃或者加载不了时，方块改回用音色库，并提示你。出了什么问题，看 junimo-vst3.log（鼓的是 junimo-vst3.drums.log）。
  日志和你选的音色都在：
    Mac：      ~/.config/StardewValley/JunimoOrchestra
    Windows：  %AppData%\StardewValley\JunimoOrchestra

junimo-vst3 的源码在 github.com/link1412/JunimoStudio（music/engine/plugin，MIT 许可）。它用 Steinberg 的 VST 3 SDK 编成
（MIT 许可，见 LICENSE-VST3-SDK.txt）。VST 是 Steinberg Media Technologies GmbH 的注册商标。
