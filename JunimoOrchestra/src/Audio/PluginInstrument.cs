using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Junimo.Engine.Mixing;
using Junimo.Engine.Performance;

namespace JunimoOrchestra.Audio
{
    internal enum PluginState { Off, Loading, Silent, Playing, Failed }

    /// <summary>Whose instrument a plug-in is: the keyboard blocks' or the drum kits'.</summary>
    internal enum PluginRole { Keyboards, Drums }

    /// <summary>
    /// The player's VST3 instrument for the keyboard blocks, or for the drum kits, in junimo-vst3, a process of its own.
    /// It's one instrument, as in a DAW: every one of those blocks plays its patch, the blocks differ only in how hard
    /// they strike it, and its whole sound is where the blocks played lately are (<see cref="InstrumentStrip"/>). Whatever
    /// goes wrong with it, the SoundFont plays instead; if it was playing, it's started again a few times.
    /// </summary>
    internal sealed class PluginInstrument : IDisposable
    {
        private const int Unit = 0;
        private const int StartMs = 3_000;            // the helper says hello long before
        private const int LoadTimeoutMs = 120_000;    // a big instrument's first load
        private const int AbsentMs = 100;             // without an answer: the SoundFont plays the notes meanwhile
        private const int HangMs = 5_000;             // without an answer: it hangs
        private const int HangInWindowMs = 60_000;    // while the player is choosing a patch, which may take its time
        private const int MostRestarts = 3;           // in...
        private const int RestartsWithinMs = 300_000;
        private const int Keyboards = 8;              // General MIDI programs 0-7: pianos, harpsichord, clavinet

        private readonly PluginRole role;
        private readonly string helper;
        private readonly string dataFolder;
        private readonly int rate;
        private readonly float level;
        private readonly Action<string> log;
        private readonly InstrumentStrip strip;
        private readonly ConcurrentQueue<(string Message, string Name)> news = new();
        private readonly Queue<long> restarts = new();   // when
        private volatile Session? current;
        private volatile Session? stale;      // to load again: with the patch just kept, or after a crash

        /// <param name="helper">The junimo-vst3 program.</param>
        /// <param name="dataFolder">Where patches are kept: outside the mod's folder, which an update replaces.</param>
        /// <param name="level">What the instrument's output is multiplied by in the synth's mix.</param>
        public PluginInstrument(PluginRole role, string helper, string dataFolder, int rate, float level, Action<string> log)
        {
            this.role = role;
            this.helper = helper;
            this.dataFolder = dataFolder;
            this.rate = rate;
            this.level = level;
            this.log = log;
            this.strip = new InstrumentStrip(rate);
        }

        /// <summary>Whether this system can host one at all.</summary>
        public bool Available => OperatingSystem.IsMacOS() && File.Exists(this.helper);

        public PluginState State => this.current?.State ?? PluginState.Off;

        /// <summary>The chosen instrument's file, or "".</summary>
        public string Path => this.current?.Path ?? "";

        public string Name => this.current?.Name ?? "";

        public bool WindowOpen => this.current?.WindowOpen ?? false;

        /// <summary>macOS doesn't let the helper run until the player allows it.</summary>
        public bool Blocked => this.current?.Blocked ?? false;

        /// <summary>How many samples late its sound comes.</summary>
        public int Latency => this.current is { State: PluginState.Playing } s ? s.Latency : 0;

        /// <summary>Times a stretch of its sound wasn't ready when it was needed, and the mix went on without it.</summary>
        public int Missed { get; private set; }

        /// <summary>Times it was started again after it crashed or hung.</summary>
        public int Restarts { get; private set; }

        /// <summary>The VST3 plug-ins installed for this user and for everyone.</summary>
        public static List<string> Installed()
        {
            var found = new List<string>();
            foreach (string root in new[]
                     {
                         System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Audio/Plug-Ins/VST3"),
                         "/Library/Audio/Plug-Ins/VST3"
                     })
            {
                if (!Directory.Exists(root))
                    continue;
                foreach (string folder in Directory.EnumerateDirectories(root))
                {
                    if (folder.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
                        found.Add(folder);
                    else    // a vendor's folder
                        found.AddRange(Directory.EnumerateDirectories(folder, "*.vst3"));
                }
            }
            return found.OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /****
        ** Game thread
        ****/
        /// <summary>Play these blocks with an instrument ("": none). Choosing the same one again does nothing,
        /// unless it failed or macOS blocked it, which tries it again.</summary>
        public void Choose(string path)
        {
            Session? before = this.current;
            if (before != null && before.Path == path && before.State != PluginState.Failed && !before.Blocked)
                return;
            this.Switch(path);
        }

        /// <summary>Each game tick.</summary>
        public void Update()
        {
            this.current?.SeeToFailure();
            if (this.stale is not Session old)
                return;
            this.stale = null;
            if (old == this.current)
                this.Switch(old.Path);
        }

        private void Switch(string path)
        {
            Session? before = this.current;
            Session? next = null;
            if (path.Length > 0 && this.Available)
            {
                next = new Session(this, path);
                next.Start();
            }
            this.current = next;
            if (before != null)
                Task.Run(before.Close);   // waits for the helper to leave
        }

        /// <summary>Show the instrument's own window, to choose its patch; closing it keeps the choice.</summary>
        public void ShowWindow()
        {
            if (this.current is Session s && s.State is PluginState.Silent or PluginState.Playing)
                s.Host!.ShowWindow(Unit, true);
        }

        /// <summary>For tests: close the window as its close button would.</summary>
        public void CloseWindow()
        {
            if (this.current is Session s && s.WindowOpen)
                s.Host!.ShowWindow(Unit, false);
        }

        /// <summary>What the player should be told: ("silent", "blocked", "failed" or "failed-drums", the instrument's name).</summary>
        public bool TryTakeNews(out (string Message, string Name) item) => this.news.TryDequeue(out item);

        public void Dispose()
        {
            Session? s = this.current;
            this.current = null;
            s?.Close();
        }

        /// <summary>The voice a note goes to, or null for the SoundFont's.</summary>
        public Session? VoiceFor(in ChannelParams p)
            => this.current is { State: PluginState.Playing } s && this.Plays(p) ? s : null;

        private bool Plays(in ChannelParams p) => this.role == PluginRole.Drums ? p.Bank >= Data.Families.DrumBank
            : p.Program < Keyboards && p.Bank < Data.Families.DrumBank;

        /// <summary>Its patch and its log: the drums' have names of their own, the same plug-in may play both.</summary>
        private string Suffix => this.role == PluginRole.Drums ? ".drums" : "";

        private string Blocks => this.role == PluginRole.Drums ? "drum blocks" : "keyboard blocks";

        /****
        ** Render thread
        ****/
        /// <summary>The room the blocks play in.</summary>
        public void SetRoom(float size, float damp, float wet) => this.strip.SetRoom(size, damp, wet);

        /// <summary>Let go of the notes a group holds.</summary>
        public void Release(long sample, long group) => this.current?.Release(sample, group);

        public void ReleaseAll(long sample) => this.current?.ReleaseAll(sample);

        /// <summary>Set the instrument to work on its next frames; its notes for them have been sent.</summary>
        /// <returns>Whether it had its last ones ready only after they were needed.</returns>
        public bool Begin(long start, int frames) => this.current?.Begin(start, frames) ?? false;

        /// <summary>Add what it was set to work on to the mix.</summary>
        /// <param name="patienceMs">How long to wait for it; the mix goes on without it then.</param>
        public void Add(float[] left, float[] right, int patienceMs)
        {
            ReadOnlySpan<float> audio = default;
            if (this.current is Session s && s.Working)
            {
                audio = s.Collect(patienceMs);
                if (audio.IsEmpty)
                    this.Missed++;
            }
            this.strip.Add(audio, this.level, left, right);
        }

        private bool MayRestart()
        {
            long now = Environment.TickCount64;
            while (this.restarts.Count > 0 && now - this.restarts.Peek() > RestartsWithinMs)
                this.restarts.Dequeue();
            if (this.restarts.Count >= MostRestarts)
                return false;
            this.restarts.Enqueue(now);
            this.Restarts++;
            return true;
        }

        /// <summary>One run of the helper with one instrument.</summary>
        internal sealed class Session
        {
            private readonly PluginInstrument owner;
            private readonly Stopwatch since = Stopwatch.StartNew();
            private volatile bool loaded;
            private volatile bool playing;
            private volatile string? failure;   // why it can't be used any more
            private bool seenTo;                // game thread
            private volatile bool windowOpen;
            private volatile int latency;

            // render thread
            private readonly List<(long Group, long Token, int Key)> held = new();
            private readonly Stopwatch asked = new();
            private double trouble;     // how many of the last thousand stretches came late, about

            public Session(PluginInstrument owner, string path)
            {
                this.owner = owner;
                this.Path = path;
                this.Name = System.IO.Path.GetFileNameWithoutExtension(path);
            }

            public string Path { get; }
            public string Name { get; }
            public VstHost? Host { get; private set; }
            public bool WindowOpen => this.windowOpen;
            public bool Blocked { get; private set; }
            public int Latency => this.latency;

            /// <summary>It's at work on the stretch it was last told to begin.</summary>
            public bool Working { get; private set; }

            private string Preset => System.IO.Path.Combine(this.owner.dataFolder, this.Name + this.owner.Suffix + ".vstpreset");

            public PluginState State => this.failure != null || this.Host is { Alive: false } ? PluginState.Failed
                : !this.loaded ? PluginState.Loading
                : this.playing ? PluginState.Playing
                : PluginState.Silent;

            public void Start()
            {
                try
                {
                    Directory.CreateDirectory(this.owner.dataFolder);
                    VstHost host = new(this.owner.helper, this.owner.rate, offline: false, pace: 0, this.owner.log,
                        System.IO.Path.Combine(this.owner.dataFolder, "junimo-vst3" + this.owner.Suffix + ".log"));
                    host.Loaded += this.OnLoaded;
                    host.LatencyChanged += (_, samples) => this.latency = samples;
                    host.Window += this.OnWindow;
                    host.Saved += this.OnSaved;
                    this.Host = host;
                    host.Load(Unit, this.Path, File.Exists(this.Preset) ? this.Preset : "");
                }
                catch (Exception ex)
                {
                    this.Fail(ex.Message);
                }
            }

            private void OnLoaded(LoadResult result)
            {
                if (!result.Ok)
                {
                    // a patch the instrument no longer takes would fail every time: set it aside
                    if (result.Name.StartsWith(this.Preset, StringComparison.Ordinal) && File.Exists(this.Preset))
                        File.Move(this.Preset, this.Preset + ".bad", overwrite: true);
                    this.Fail(result.Name);
                    return;
                }
                this.latency = result.Latency;
                this.playing = result.Audible;
                this.loaded = true;
                this.owner.log($"{result.Name} loaded in {this.since.ElapsedMilliseconds} ms{(result.Audible ? "" : ", silent")}"
                    + (result.Latency > 0 ? $"; every block waits the {result.Latency} samples its sound is late." : "."));
                if (!result.Audible)
                    this.owner.news.Enqueue(("silent", this.Name));
            }

            private void OnWindow(int unit, bool open)
            {
                if (this.windowOpen && !open)
                    this.Host!.Save(Unit, this.Preset);   // closed after the player chose what they wanted
                this.windowOpen = open;
            }

            private void OnSaved(int unit, bool ok, string error)
            {
                this.owner.log(ok ? $"Kept {this.Name}'s patch." : $"Couldn't keep {this.Name}'s patch: {error}");
                // it was silent: only loading it with this patch tells whether it plays now
                if (ok && !this.playing)
                    this.owner.stale = this;
            }

            /// <returns>False if it isn't there to play the note: the SoundFont does.</returns>
            public bool NoteOn(long sample, long group, long token, int key, int velocity, in ChannelParams p)
            {
                if (this != this.owner.current || this.State != PluginState.Playing || this.Host!.Busy && this.asked.ElapsedMilliseconds > AbsentMs)
                    return false;
                // one instrument has one volume: a block's own volume and its distance become how hard it strikes
                int v = Math.Clamp((int)Math.Round(velocity * (p.Volume / 100.0) * (p.Expression / 127.0)), 1, 127);
                if (p.Volume > 0)
                {
                    if (this.held.Exists(n => n.Key == key))    // another block has the key down: it has to come up first
                        this.Send(sample, 0x80, key, 0);
                    this.Send(sample, 0x90, key, v);
                    this.owner.strip.Strike(v, p.Pan / 63.5 - 1, p.Reverb / 127.0);
                }
                this.held.Add((group, token, key));
                return true;
            }

            /// <returns>False if it doesn't hold the note.</returns>
            public bool NoteOff(long sample, long token)
            {
                int index = this.held.FindIndex(n => n.Token == token);
                if (index < 0)
                    return false;
                this.LetGo(sample, index);
                return true;
            }

            public void Release(long sample, long group)
            {
                for (int i = this.held.Count - 1; i >= 0; i--)
                {
                    if (this.held[i].Group == group)
                        this.LetGo(sample, i);
                }
            }

            public void ReleaseAll(long sample)
            {
                this.held.Clear();
                this.Send(sample, 0xB0, 123, 0);
            }

            private void LetGo(long sample, int index)
            {
                int key = this.held[index].Key;
                this.held.RemoveAt(index);
                if (!this.held.Exists(n => n.Key == key))   // another block may still hold the key
                    this.Send(sample, 0x80, key, 0);
            }

            private void Send(long sample, int status, int data1, int data2)
            {
                Span<byte> bytes = stackalloc byte[] { (byte)status, (byte)data1, (byte)data2 };
                this.Host?.Midi(Unit, sample, bytes);
            }

            public bool Begin(long start, int frames)
            {
                this.Working = false;
                if (this.failure != null || this.Host is not VstHost host)
                    return false;
                if (!host.Alive)
                {
                    this.Fail("its process ended");
                    return false;
                }
                if (!this.loaded)
                {
                    if (this.since.ElapsedMilliseconds > LoadTimeoutMs)
                        this.Fail("it didn't finish loading");
                    return false;
                }
                bool late = host.Busy;
                if (late && host.Collect(0) == null)
                {
                    if (this.asked.ElapsedMilliseconds > (this.windowOpen ? HangInWindowMs : HangMs))
                        this.Fail("it stopped answering");
                    return false;
                }
                late &= this.asked.ElapsedMilliseconds < AbsentMs;   // a longer queue wouldn't get over more than that
                this.trouble = this.trouble * 0.999 + (late ? 1 : 0);
                if (this.trouble > 300 && !this.windowOpen)
                {
                    this.Fail("it can't keep up");
                    return false;
                }
                host.Ask(start, frames);
                this.asked.Restart();
                this.Working = true;
                return late;
            }

            public ReadOnlySpan<float> Collect(int patienceMs)
                => this.Host!.Collect(patienceMs) is byte[] reply ? MemoryMarshal.Cast<byte, float>(VstHost.CopyUnit(reply, Unit)) : default;

            private void Fail(string why) => this.failure ??= why;

            /// <summary>If it has failed, start it again or give it up (each game tick: the render thread, which tends to
            /// notice, has no time for it).</summary>
            public void SeeToFailure()
            {
                if (this.seenTo)
                    return;
                // the helper hasn't said a word: macOS holds a downloaded one back, with a message the game may cover
                if (!this.Blocked && this.Host is { Started: false } && (this.failure != null || this.since.ElapsedMilliseconds > StartMs)
                    && VstHost.Quarantined(this.owner.helper))
                {
                    this.Blocked = true;
                    this.owner.log($"macOS doesn't let {this.owner.helper} run, as it was downloaded and Apple hasn't notarized it. "
                        + "To allow it: System Settings > Privacy & Security > Allow Anyway (or Open Anyway); then try the instrument again.");
                    this.owner.news.Enqueue(("blocked", this.Name));
                }
                if (this.failure is not string why)
                    return;
                this.seenTo = true;
                this.Host?.Kill();
                if (this.Blocked)
                    return;
                if (this.loaded && this.owner.MayRestart())
                {
                    this.owner.log($"{this.Name} failed ({why}): starting it again. The {this.owner.Blocks} play the SoundFont meanwhile.");
                    this.owner.stale = this;
                    return;
                }
                this.owner.log($"{this.Name} can't be used ({why}): the {this.owner.Blocks} play the SoundFont.");
                this.owner.news.Enqueue((this.owner.role == PluginRole.Drums ? "failed-drums" : "failed", this.Name));
            }

            public void Close()
            {
                if (this.Host is not VstHost host)
                    return;
                if (this.windowOpen && host.Alive)
                    host.Save(Unit, this.Preset);   // the game is leaving with the window still open
                host.Dispose();
            }
        }
    }
}
