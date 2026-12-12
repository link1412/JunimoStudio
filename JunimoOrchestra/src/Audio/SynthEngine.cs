using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Junimo.Engine.Output;
using JunimoOrchestra.Data;
using MeltySynth;
using StardewModdingAPI.Utilities;

namespace JunimoOrchestra.Audio
{
    /// <summary>Per-note channel parameters (MIDI controller values, 0-127).</summary>
    internal readonly record struct ChannelParams(int Bank, int Program, int Volume, int Expression, int Reverb, int Chorus, int Vibrato, int Pan);

    /// <summary>A note ready for the synth: key/velocity plus start and length in audio frames relative to "now".</summary>
    internal readonly record struct ScheduledNote(int Key, int Velocity, long StartFrame, long LengthFrames);

    /// <summary>Why a SoundFont couldn't be loaded: the file, what went wrong ("missing", "sf3": compressed, which
    /// MeltySynth can't read, "invalid") and the details.</summary>
    internal sealed record FontProblem(string File, string Kind, string Detail)
    {
        public override string ToString() => $"{this.File}: {this.Kind} ({this.Detail})";
    }

    /// <summary>
    /// Plays the blocks in real time: MeltySynth renders the SoundFont on a thread of its own, a short buffer at a time,
    /// into the Mac's audio output or the game's, and the player's own instrument (<see cref="Plugin"/>) works on its part
    /// meanwhile. Notes are scheduled with sample accuracy, so a phrase keeps its rhythm even if the game stutters.
    /// </summary>
    internal sealed class SynthEngine : IDisposable
    {
        public const int SampleRate = 44100;
        private const int SynthBlock = 64;             // MeltySynth block size (1.45 ms scheduling grain)
        private const int ChannelCount = 16;

        /// <summary>The game updates at a fixed 60 Hz, so one game tick is exactly this many output frames.</summary>
        private const int FramesPerTick = SampleRate / 60;

        private static double latencyMs;

        /// <summary>How long after a block is triggered its first note is heard, used to line visuals up with the sound.</summary>
        public static double LatencyMs => latencyMs;

        private readonly Action<string> log;
        private readonly object gate = new();
        private readonly PriorityQueue<Event, (long, long)> queue = new();
        private readonly Dictionary<long, int> groupGeneration = new();
        private readonly ChannelState[] channels = Enumerable.Range(0, ChannelCount).Select(_ => new ChannelState()).ToArray();
        private readonly PerScreen<TickClock> clocks = new(() => new TickClock(FramesPerTick));   // each half of a split screen counts its own ticks

        private Synthesizer? synth;
        private volatile Synthesizer? nextSynth;     // a newly loaded font, for the render thread to switch to
        private Thread? thread;
        private volatile bool running;
        private long renderedFrames;
        private long settled;                        // the first frame whose notes aren't settled yet (gate)
        private long lastPhrase = long.MinValue / 2; // where the last phrase started
        private long sequence;
        private long noteToken;
        private readonly List<Phrase> gathered = new();     // triggered on this tick, until it has ended (game thread)
        private bool gathering;
        private volatile float gain = 1f;

        // the output: the render thread opens, feeds and closes the Mac's; the game's is opened and closed by the game thread
        private volatile IAudioOutput? output;
        private volatile bool wantsGameOutput;
        private IAudioOutput? discarded;             // a game output, for the game thread to close
        private const int MacAttempts = 3;           // failures in a row before the game's has to do
        private int macFailures;
        private readonly Stopwatch macOpened = new();
        private double delayMs;                      // how long until the next buffer is heard (gate)...
        private long delayAt;                        // ...as of this timestamp

        // render thread only
        private readonly List<(int Block, Event Event)> due = new(), ours = new();
        private readonly List<ActiveNote> active = new();

        /// <summary>Make-up gain: MeltySynth's master volume (0.5) plus GeneralUser GS's levels sit ~10 dB under vanilla sound effects.</summary>
        private const float OutputBoost = 3f;
        private Room pendingRoom = Room.Hall;
        private volatile bool roomDirty = true;
        private Task? loadTask;

        // optional capture of the output for diagnostics (render thread writes, game thread starts/stops)
        private volatile BinaryWriter? capture;
        private long captureFramesLeft;
        private string? capturePath;

        public bool IsReady => this.synth != null && this.running;

        /// <summary>Why no SoundFont could be loaded at all (the blocks are silent).</summary>
        public string? LoadError { get; private set; }

        /// <summary>Why the chosen SoundFont couldn't be loaded, when the built-in one plays instead (null when fine).</summary>
        public FontProblem? FontProblem { get; private set; }

        /// <summary>A SoundFont is being loaded (the one before keeps playing until it's ready).</summary>
        public bool IsLoading => this.loadTask is { IsCompleted: false };

        public IReadOnlyList<PresetInfo> Presets { get; private set; } = Array.Empty<PresetInfo>();

        /// <summary>The loaded SoundFont's own name (its INFO bank name).</summary>
        public string FontName { get; private set; } = "";

        /// <summary>The file it was loaded from.</summary>
        public string FontPath { get; private set; } = "";

        /// <summary>Counts the SoundFonts loaded, so whoever lists their presets knows when to look again.</summary>
        public int Generation => this.generation;
        private volatile int generation;

        /// <summary>The SoundFont, once loaded (song blocks' open source plays it too).</summary>
        public SoundFont? Font { get; private set; }

        /// <summary>The player's own instruments, for the keyboard blocks and for the drum kits.</summary>
        public IReadOnlyList<PluginInstrument> Plugins { get; set; } = Array.Empty<PluginInstrument>();

        /// <summary>Play through the game's own audio even where there's a faster way.</summary>
        public bool UseGameOutput
        {
            get => this.useGameOutput;
            set => this.useGameOutput = value;
        }
        private volatile bool useGameOutput;

        /// <summary>Make no sound on the Mac's output (an unattended test on a real device).</summary>
        public bool Muted { get; set; }

        /// <summary>The next audio frame that will be rendered.</summary>
        public long Now => Interlocked.Read(ref this.renderedFrames);

        public int ActiveVoices => this.synth?.ActiveVoiceCount ?? 0;

        /// <summary>How the output and the timing are doing (the debug bridge's "audio").</summary>
        public string Status => FormattableString.Invariant($"{this.output?.ToString() ?? "no output"}; a block sounds {LatencyMs:0.0} ms after it's triggered, ")
            + (this.Filming ? $"fixed for the film; re-anchored {this.reanchorCount}x"
                : FormattableString.Invariant($"{this.clocks.Value.Margin * 1000.0 / SampleRate:0.0} of them for uneven frames; clocks apart {this.clocks.Value.Slips}x"));

        public SynthEngine(Action<string> log)
        {
            this.log = log;
        }

        /****
        ** Lifecycle
        ****/
        /// <summary>Parse a SoundFont on a worker thread; call <see cref="TryStart"/> from the game thread afterwards. Also
        /// switches to another font while playing: the one before plays on until the new one is ready.</summary>
        /// <param name="soundFontPath">The font to play.</param>
        /// <param name="fallbackPath">The font to play instead if that one can't be loaded (the built-in one).</param>
        public void BeginLoad(string soundFontPath, string? fallbackPath = null)
        {
            Task? before = this.loadTask;
            this.loadTask = Task.Run(() =>
            {
                before?.Wait();   // one at a time, in order
                FontProblem? problem = null;
                foreach (string path in fallbackPath == null || fallbackPath == soundFontPath
                    ? new[] { soundFontPath } : new[] { soundFontPath, fallbackPath })
                {
                    try
                    {
                        this.Load(path);
                        this.FontProblem = problem;
                        this.LoadError = null;
                        return;
                    }
                    catch (Exception ex)
                    {
                        problem ??= Describe(path, ex);
                        this.log($"Couldn't load the SoundFont {path}: {ex}");
                    }
                }
                this.FontProblem = problem;
                if (this.synth == null)
                    this.LoadError = problem?.ToString();
            });
        }

        private void Load(string path)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            SoundFont soundFont;
            using (FileStream stream = File.OpenRead(path))
                soundFont = new SoundFont(stream);
            var settings = new SynthesizerSettings(SampleRate)
            {
                BlockSize = SynthBlock,
                MaximumPolyphony = 128,
                EnableReverbAndChorus = true
            };
            var synth = new Synthesizer(soundFont, settings);
            Rehearse(synth);
            this.Presets = soundFont.Presets
                .Select(p => new PresetInfo(p.BankNumber, p.PatchNumber, p.Name))
                .OrderBy(p => p.Program).ThenBy(p => p.Bank)
                .ToArray();
            this.Font = soundFont;
            this.FontName = soundFont.Info.BankName ?? "";
            this.FontPath = path;
            if (this.synth == null)
                this.synth = synth;
            else
                this.nextSynth = synth;
            this.generation++;
            this.log($"SoundFont '{this.FontName}' loaded in {watch.ElapsedMilliseconds} ms ({soundFont.Presets.Count} presets).");
        }

        /// <summary>Play a little for nobody, so the code has been compiled before the first note has to be in time.</summary>
        private static void Rehearse(Synthesizer synth)
        {
            float[] left = new float[SynthBlock], right = new float[SynthBlock];
            for (int block = 0; block < SampleRate / 2 / SynthBlock; block++)
            {
                if (block % 40 == 0)
                    synth.NoteOn(0, 60 + block / 40, 100);
                synth.Render(left, right);
            }
            synth.Reset();
        }

        /// <summary>Why a SoundFont couldn't be loaded, for the player.</summary>
        private static FontProblem Describe(string path, Exception ex) => new(Path.GetFileName(path), ex switch
        {
            FileNotFoundException or DirectoryNotFoundException => "missing",
            NotSupportedException when ex.Message.Contains("SoundFont3") => "sf3",
            _ => "invalid"
        }, ex.Message);

        /// <summary>Start playing once the SoundFont is parsed. Must run on the game thread.</summary>
        public bool TryStart()
        {
            if (this.running || this.synth == null)
                return this.running;
            this.running = true;
            if (this.useGameOutput || !MacOutput.Supported)
                this.OpenGameOutput();
            if (!this.running)
                return false;
            this.thread = new Thread(this.RenderLoop) { IsBackground = true, Name = "Junimo Orchestra synth" };
            this.thread.Start();
            return true;
        }

        private void OpenGameOutput()
        {
            this.wantsGameOutput = false;
            try
            {
                this.output = new GameOutput(SampleRate);
            }
            catch (Exception ex)
            {
                this.LoadError = ex.Message;
                this.log("Couldn't open the audio output: " + ex);
                this.running = false;
            }
        }

        public void Dispose()
        {
            this.running = false;
            this.thread?.Join(500);
            try
            {
                this.output?.Dispose();
            }
            catch
            {
                // shutting down anyway
            }
            this.StopCapture();
        }

        /****
        ** Game-thread API
        ****/
        /// <summary>A game tick begins (each screen's own, on a split one); its blocks are triggered after this.</summary>
        public void Tick(long tick)
        {
            this.EndTick();
            Interlocked.Exchange(ref this.discarded, null)?.Dispose();
            if (this.wantsGameOutput)
                this.OpenGameOutput();
            this.gathering = true;
            if (this.Filming)
            {
                if (this.anchorTick == long.MinValue)   // the first block hops before it's anchored
                    latencyMs = (FilmQueue + AnchorMargin) * 1000.0 / SampleRate + ExtraLatencyMs;
                return;
            }
            if (!this.IsReady)
                return;
            long earliest, next;
            double delay;
            lock (this.gate)
            {
                earliest = this.settled;
                next = this.Now;
                delay = this.delayMs - (Stopwatch.GetTimestamp() - this.delayAt) * 1000.0 / Stopwatch.Frequency;
            }
            TickClock clock = this.clocks.Value;
            clock.Tick(tick, earliest, idle: earliest > this.lastPhrase + SampleRate);
            double latency = delay + (clock.FrameOf(tick, earliest) + this.PluginLatency - next) * 1000.0 / SampleRate;
            // the picture follows the game's even clock, not when this tick happened to run
            latencyMs += (latency - latencyMs) * (latencyMs == 0 || Math.Abs(latency - latencyMs) > 50 ? 1 : 0.1);
        }

        /// <summary>This tick has triggered all the blocks it will: they start together, however long that took.</summary>
        public void EndTick()
        {
            this.gathering = false;
            if (this.gathered.Count == 0)
                return;
            lock (this.gate)
            {
                foreach (Phrase phrase in this.gathered)
                    this.ScheduleLocked(phrase);
            }
            this.gathered.Clear();
        }

        /// <summary>Overall output gain (already includes the player's volume settings).</summary>
        public void SetGain(float value) => this.gain = Math.Max(0f, value);

        public void SetRoom(Room room)
        {
            this.pendingRoom = room;
            this.roomDirty = true;
        }

        /// <summary>
        /// Play a phrase for a group (usually one block). Anything the group was still playing or
        /// waiting to play is cut off first, so re-triggering a block restarts it from the top.
        /// </summary>
        /// <param name="gameTick">The game tick the phrase was triggered on. Phrases triggered on game ticks are placed
        /// exactly <see cref="FramesPerTick"/> apart per tick, so rhythm comes from the game clock (what you see)
        /// instead of from when the render thread happened to run. Null plays as soon as possible (menu previews).</param>
        /// <param name="paced">Its speed follows the player's: <see cref="Stretch"/> re-times what's still to come.</param>
        public void PlayPhrase(long group, ChannelParams parameters, IReadOnlyList<ScheduledNote> notes, long? gameTick = null,
            bool paced = false)
        {
            if (!this.IsReady)
                return;
            PluginInstrument.Session? voice = null;
            foreach (PluginInstrument plugin in this.Plugins)
                voice ??= plugin.VoiceFor(parameters);
            var phrase = new Phrase(group, parameters, notes, gameTick, voice, paced);
            if (this.gathering && gameTick != null)
                this.gathered.Add(phrase);
            else
            {
                lock (this.gate)
                    this.ScheduleLocked(phrase);
            }
        }

        private void ScheduleLocked(in Phrase phrase)
        {
            int gen = this.RestartGroupLocked(phrase.Group);
            // an instrument whose sound comes late gets its notes that much sooner
            long start = this.StartFrameLocked(phrase.GameTick) - (phrase.Voice?.Latency ?? 0);
            foreach (ScheduledNote note in phrase.Notes)
            {
                long token = ++this.noteToken;
                long on = start + Math.Max(0, note.StartFrame);
                long off = on + Math.Max(SynthBlock, note.LengthFrames);
                this.Enqueue(new Event(EventType.NoteOn, phrase.Group, gen, token, note.Key, note.Velocity, phrase.Parameters, phrase.Voice, phrase.Paced), on);
                this.Enqueue(new Event(EventType.NoteOff, phrase.Group, gen, token, note.Key, 0, phrase.Parameters, phrase.Voice, phrase.Paced), off);
            }
        }

        /// <summary>The output frame a phrase triggered on a game tick should start at.</summary>
        private long StartFrameLocked(long? gameTick)
        {
            // every block waits for an instrument whose sound comes late, so they stay together
            long earliest = this.settled, late = this.PluginLatency;
            if (gameTick is not long tick)
                return earliest + late;
            long start = this.Filming ? this.FilmFrameLocked(tick, earliest + late) : this.clocks.Value.FrameOf(tick, earliest) + late;
            this.lastPhrase = start;
            return start;
        }

        private int PluginLatency
        {
            get
            {
                int most = 0;
                foreach (PluginInstrument plugin in this.Plugins)
                    most = Math.Max(most, plugin.Latency);
                return most;
            }
        }

        /// <summary>Change the speed of the paced phrases already playing, as a video does: from this game tick on, what's
        /// left of each takes `factor` times as long (the notes still to start, and the ends of those sounding).</summary>
        public void Stretch(double factor, long gameTick)
        {
            if (!this.IsReady)
                return;
            lock (this.gate)
            {
                // where a block set off on this tick would start, so old and new ones stay in step
                long from = this.StartFrameLocked(gameTick);
                var pending = this.queue.UnorderedItems.ToArray();
                this.queue.Clear();
                foreach ((Event ev, (long at, long order)) in pending)
                    this.queue.Enqueue(ev, (ev.Paced && at > from ? from + (long)Math.Round((at - from) * factor) : at, order));
            }
        }

        /// <summary>Release everything a group is playing and drop its pending notes.</summary>
        public void StopGroup(long group)
        {
            this.gathered.RemoveAll(p => p.Group == group);
            lock (this.gate)
                this.RestartGroupLocked(group);
        }

        /// <summary>Release every note and clear every pending event.</summary>
        public void StopAll()
        {
            this.gathered.Clear();
            lock (this.gate)
            {
                this.queue.Clear();
                this.groupGeneration.Clear();
                this.Enqueue(new Event(EventType.ReleaseAll, 0, 0, 0, 0, 0, default, null), 0);
            }
        }

        /// <summary>Write the next few seconds of output to a WAV file (diagnostics).</summary>
        public void StartCapture(string path, double seconds)
        {
            this.StopCapture();
            var writer = new BinaryWriter(File.Create(path));
            WavHeader(writer, 0);
            this.capturePath = path;
            this.captureFramesLeft = (long)(seconds * SampleRate);
            this.capture = writer;
        }

        /****
        ** Film sets: every block sounds a fixed time after it's triggered, through the game's own output. VoyageMV logs the
        ** phrases and renders the music again with that latency (PhraseLatencyMs in its director), and sets and reads the
        ** names here.
        ****/
        /// <summary>A film save is being played.</summary>
        public bool Filming
        {
            get => this.filming;
            set
            {
                if (value && !this.filming)
                    this.anchorTick = long.MinValue;   // another set, another start
                this.filming = value;
            }
        }
        private bool filming;

        /// <summary>Extra scheduling headroom (ms): a game hitch shorter than the headroom never shifts the music, at the
        /// cost of the blocks sounding this much later after they're triggered (their hops follow).</summary>
        public static int ExtraLatencyMs = 0;

        private const int FilmQueue = GameOutput.Depth * GameOutput.BufferFrames;
        private const int AnchorMargin = 2 * GameOutput.BufferFrames;   // so later ticks never land in the past
        private long anchorTick = long.MinValue;
        private long anchorFrame;
        private long reanchorCount;
        private readonly List<string> reanchorLog = new(); // "tick:shift ms" for each re-anchor

        private long FilmFrameLocked(long tick, long earliest)
        {
            long extra = (long)ExtraLatencyMs * SampleRate / 1000;
            long ideal = this.anchorFrame + (tick - this.anchorTick) * FramesPerTick;
            bool again = this.anchorTick != long.MinValue;
            if (again && ideal >= earliest && ideal <= earliest + 2 * (FilmQueue + AnchorMargin) + extra)
                return ideal;

            // the first one; or the game hitched or was paused and it would be late; or the clocks drifted apart. Anchor on
            // what's being heard right now plus a full output queue, not on how far the render thread happens to be ahead:
            // that lead swings by several buffers, and anchoring on a short queue would make a later full one look "late"
            // and shift everything after it
            long before = ideal;
            long heard = this.Now - (long)Math.Round((this.output?.DelayMs ?? 0) * SampleRate / 1000);
            this.anchorTick = tick;
            this.anchorFrame = ideal = Math.Max(earliest, heard + FilmQueue) + AnchorMargin + extra;
            latencyMs = (ideal - heard) * 1000.0 / SampleRate;
            if (again)
            {
                this.reanchorCount++;
                if (this.reanchorLog.Count < 50)
                    this.reanchorLog.Add($"{tick}:{(ideal - before) * 1000.0 / SampleRate:+0.0;-0.0}");
            }
            return ideal;
        }

        /****
        ** Render thread
        ****/
        private void RenderLoop()
        {
            AudioThread.Raise();
            float[] left = Array.Empty<float>(), right = left, samples = left;
            var making = new Stopwatch();

            while (this.running)
            {
                try
                {
                    if (this.OutputToUse() is not IAudioOutput output)
                    {
                        Thread.Sleep(2);   // the game thread is opening its own
                        continue;
                    }
                    if (left.Length != output.Frames)
                    {
                        left = new float[output.Frames];
                        right = new float[output.Frames];
                        samples = new float[2 * output.Frames];
                    }
                    if (!output.WaitForRoom(500))
                        continue;
                    making.Restart();
                    double slack = output.SlackMs;
                    int lost = output.Lost();
                    if (lost > 0)
                    {
                        // nothing was ready in time: leave out what should have been heard, so what follows is in time again
                        Interlocked.Add(ref this.renderedFrames, lost);
                        if (this.capture != null)
                            this.Capture(new float[2 * lost]);
                    }

                    if (this.nextSynth is Synthesizer next)
                    {
                        // another font: what was sounding stops, every channel is set up again on its next note
                        this.synth = next;
                        this.nextSynth = null;
                        this.active.Clear();
                        foreach (ChannelState ch in this.channels)
                        {
                            ch.Held.Clear();
                            ch.Initialised = false;
                        }
                        this.roomDirty = true;
                    }

                    if (this.roomDirty)
                    {
                        this.roomDirty = false;
                        this.ApplyRoom(this.pendingRoom);
                    }

                    if (this.StartChunk(left.Length, lost > 0))
                        output.Deepen();   // the instrument needed longer than the output could wait
                    this.RenderSynth(left, right);
                    foreach (PluginInstrument plugin in this.Plugins)
                        plugin.Add(left, right, (int)Math.Max(1, slack - making.Elapsed.TotalMilliseconds - 1));
                    bool silent = this.Finish(left, right, samples);
                    output.Submit(samples, silent);
                    lock (this.gate)
                    {
                        Interlocked.Add(ref this.renderedFrames, left.Length);
                        this.delayMs = output.DelayMs;
                        this.delayAt = Stopwatch.GetTimestamp();
                    }
                }
                catch (AudioOutputException ex)
                {
                    this.MacFailed(ex);
                    this.output?.Dispose();
                    this.output = null;
                }
                catch (Exception ex)
                {
                    this.log("Synth thread error: " + ex);
                    Thread.Sleep(50);
                }
            }
        }

        /// <summary>The output to feed: the Mac's own if it can be, otherwise the game's, once the game thread has opened it.</summary>
        private IAudioOutput? OutputToUse()
        {
            bool mac = MacOutput.Supported && !this.useGameOutput && this.macFailures < MacAttempts;
            IAudioOutput? output = this.output;
            if (output != null && output is MacOutput == mac)
                return output;
            if (output != null)
            {
                this.output = null;
                if (output is MacOutput)
                    output.Dispose();
                else
                    Interlocked.Exchange(ref this.discarded, output);
            }
            if (!mac)
            {
                this.wantsGameOutput = true;
                return null;
            }
            try
            {
                var opened = new MacOutput(SampleRate);
                if (this.Muted)
                    opened.Mute();
                this.macOpened.Restart();
                return this.output = opened;
            }
            catch (Exception ex)
            {
                this.MacFailed(ex);
                return null;
            }
        }

        private void MacFailed(Exception ex)
        {
            this.macFailures = this.macOpened.Elapsed.TotalMinutes > 1 ? 1 : this.macFailures + 1;
            this.log($"{ex.Message}: {(this.macFailures < MacAttempts ? "opening it again" : "playing through the game's")}.");
        }

        /// <summary>Settle the notes of the next stretch, and set the instrument to work on its part of them.</summary>
        /// <param name="afterGap">Time was left out before it.</param>
        /// <returns>Whether it had its last part ready only after it was needed.</returns>
        private bool StartChunk(int frames, bool afterGap)
        {
            long frame = this.Now;
            this.due.Clear();
            this.ours.Clear();
            lock (this.gate)
            {
                this.settled = frame + frames;
                // each takes effect in the first block at or after its time
                while (this.queue.TryPeek(out Event ev, out (long Time, long Seq) key) && key.Time <= this.settled - SynthBlock)
                {
                    this.queue.Dequeue();
                    // a restarted group's notes are stale
                    if (ev.Type is EventType.NoteOn or EventType.NoteOff
                        && (!this.groupGeneration.TryGetValue(ev.Group, out int gen) || gen != ev.Generation))
                        continue;
                    int block = (int)Math.Max(0, (key.Time - frame + SynthBlock - 1) / SynthBlock) * SynthBlock;
                    this.due.Add((block, ev));
                }
            }
            if (afterGap)
            {
                // a note that should have come and gone meanwhile doesn't come at all
                var gone = this.due.Where(d => d.Block == 0 && d.Event.Type == EventType.NoteOff).Select(d => d.Event.Token).ToHashSet();
                this.due.RemoveAll(d => d.Block == 0 && d.Event.Type == EventType.NoteOn && gone.Contains(d.Event.Token));
            }
            foreach ((int block, Event ev) in this.due)
            {
                long sample = frame + block;
                switch (ev.Type)
                {
                    case EventType.NoteOn when ev.Voice?.NoteOn(sample, ev.Group, ev.Token, ev.Key, ev.Velocity, ev.Params) == true:
                    case EventType.NoteOff when ev.Voice?.NoteOff(sample, ev.Token) == true:
                        continue;
                    case EventType.ReleaseGroup:
                        foreach (PluginInstrument plugin in this.Plugins)
                            plugin.Release(sample, ev.Group);
                        break;
                    case EventType.ReleaseAll:
                        foreach (PluginInstrument plugin in this.Plugins)
                            plugin.ReleaseAll(sample);
                        break;
                }
                this.ours.Add((block, ev));
            }
            bool late = false;
            foreach (PluginInstrument plugin in this.Plugins)
                late |= plugin.Begin(frame, frames);   // at work at the same time, each in its own process
            return late;
        }

        private void RenderSynth(float[] left, float[] right)
        {
            Synthesizer synth = this.synth!;
            int next = 0;
            for (int offset = 0; offset < left.Length; offset += SynthBlock)
            {
                for (; next < this.ours.Count && this.ours[next].Block <= offset; next++)
                    this.Process(synth, this.ours[next].Event);
                synth.Render(left.AsSpan(offset, SynthBlock), right.AsSpan(offset, SynthBlock));
            }
        }

        private void Process(Synthesizer synth, in Event ev)
        {
            switch (ev.Type)
            {
                case EventType.ReleaseAll:
                    synth.NoteOffAll(false);
                    this.active.Clear();
                    foreach (ChannelState ch in this.channels)
                        ch.Held.Clear();
                    break;

                case EventType.ReleaseGroup:
                    for (int i = this.active.Count - 1; i >= 0; i--)
                    {
                        if (this.active[i].Group == ev.Group)
                            this.ReleaseAt(synth, i);
                    }
                    break;

                case EventType.NoteOn:
                    int channel = this.AllocateChannel(synth, ev.Params, ev.Key);
                    synth.NoteOn(channel, ev.Key, ev.Velocity);
                    this.channels[channel].Held.Add(ev.Key);
                    this.active.Add(new ActiveNote(ev.Group, ev.Token, channel, ev.Key));
                    break;

                case EventType.NoteOff:
                    long token = ev.Token;
                    int index = this.active.FindIndex(a => a.Token == token);
                    if (index >= 0)
                        this.ReleaseAt(synth, index);
                    break;
            }
        }

        private void ReleaseAt(Synthesizer synth, int index)
        {
            ActiveNote note = this.active[index];
            this.active.RemoveAt(index);
            List<int> held = this.channels[note.Channel].Held;
            held.Remove(note.Key);
            // another block may still hold the same key on this channel; its own note-off will release both
            if (!held.Contains(note.Key))
                synth.NoteOff(note.Channel, note.Key);
        }

        /// <summary>Find a channel already configured for these parameters, or repurpose the least recently used one.</summary>
        private int AllocateChannel(Synthesizer synth, in ChannelParams p, int key)
        {
            long now = this.Now;
            int best = -1;
            for (int i = 0; i < ChannelCount; i++)
            {
                if (i == 9)
                    continue; // MeltySynth offsets the bank on channel 10; every other channel takes bank 128 for drums directly
                ChannelState ch = this.channels[i];
                if (ch.Initialised && ch.Params == p && !ch.Held.Contains(key))
                {
                    best = i;
                    break;
                }
            }
            if (best < 0)
            {
                long oldest = long.MaxValue;
                for (int pass = 0; pass < 2 && best < 0; pass++)
                {
                    for (int i = 0; i < ChannelCount; i++)
                    {
                        if (i == 9)
                            continue;
                        ChannelState ch = this.channels[i];
                        if (pass == 0 && ch.Held.Count > 0)
                            continue; // prefer silent channels so changing controllers can't touch other notes
                        if (ch.LastUsed < oldest)
                        {
                            oldest = ch.LastUsed;
                            best = i;
                        }
                    }
                }
                this.Configure(synth, best, p);
            }
            this.channels[best].LastUsed = now;
            return best;
        }

        private void Configure(Synthesizer synth, int channel, in ChannelParams p)
        {
            ChannelState ch = this.channels[channel];
            ChannelParams old = ch.Params;
            const int cc = 0xB0;
            if (old.Bank != p.Bank || old.Program != p.Program || !ch.Initialised)
            {
                synth.ProcessMidiMessage(channel, cc, 0, p.Bank);
                synth.ProcessMidiMessage(channel, 0xC0, p.Program, 0);
            }
            if (old.Volume != p.Volume || !ch.Initialised)
                synth.ProcessMidiMessage(channel, cc, 7, p.Volume);
            if (old.Expression != p.Expression || !ch.Initialised)
                synth.ProcessMidiMessage(channel, cc, 11, p.Expression);
            if (old.Reverb != p.Reverb || !ch.Initialised)
                synth.ProcessMidiMessage(channel, cc, 91, p.Reverb);
            if (old.Chorus != p.Chorus || !ch.Initialised)
                synth.ProcessMidiMessage(channel, cc, 93, p.Chorus);
            if (old.Vibrato != p.Vibrato || !ch.Initialised)
                synth.ProcessMidiMessage(channel, cc, 1, p.Vibrato);
            if (old.Pan != p.Pan || !ch.Initialised)
                synth.ProcessMidiMessage(channel, cc, 10, p.Pan);
            ch.Params = p;
            ch.Initialised = true;
        }

        /// <summary>The mix at its volume, for the output and the capture.</summary>
        /// <returns>Whether there's nothing to hear in it.</returns>
        private bool Finish(float[] left, float[] right, float[] samples)
        {
            float g = this.gain * OutputBoost, peak = 0;
            for (int i = 0; i < left.Length; i++)
            {
                float l = Limit(left[i] * g), r = Limit(right[i] * g);
                samples[2 * i] = l;
                samples[2 * i + 1] = r;
                peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
            }
            this.Capture(samples);
            return peak < 1e-4f;
        }

        /// <summary>Soft-knee limiter so stacked chords saturate gently instead of clipping.</summary>
        private static float Limit(float x)
        {
            float a = Math.Abs(x);
            if (a > 0.75f)
            {
                float over = (a - 0.75f) / 0.25f;
                a = 0.75f + 0.25f * over / (1f + over);
            }
            return Math.Sign(x) * Math.Min(a, 1f);
        }

        /****
        ** Helpers
        ****/
        private int RestartGroupLocked(long group)
        {
            int gen = this.groupGeneration.TryGetValue(group, out int g) ? g + 1 : 1;
            this.groupGeneration[group] = gen;
            this.Enqueue(new Event(EventType.ReleaseGroup, group, gen, 0, 0, 0, default, null), 0);
            return gen;
        }

        private void Enqueue(in Event ev, long time)
        {
            this.queue.Enqueue(ev, (time, ++this.sequence));
        }

        private void ApplyRoom(Room room)
        {
            (float size, float damp, float wet) = room switch
            {
                Room.Dry => (0.3f, 0.6f, 0f),
                Room.Cabin => (0.25f, 0.7f, 0.2f),
                Room.Room => (0.45f, 0.55f, 0.27f),
                Room.Hall => (0.7f, 0.4f, 0.33f),
                Room.Church => (0.88f, 0.25f, 0.4f),
                Room.Cave => (0.97f, 0.1f, 0.45f),
                _ => (0.5f, 0.5f, 1f / 3f)
            };
            this.synth!.SetReverbRoom(size, damp, wet);
            foreach (PluginInstrument plugin in this.Plugins)
                plugin.SetRoom(size, damp, wet);
        }

        private void Capture(float[] samples)
        {
            if (this.capture is not BinaryWriter cap)
                return;
            foreach (float x in samples)
                cap.Write((short)(x * 32767f));
            this.captureFramesLeft -= samples.Length / 2;
            if (this.captureFramesLeft <= 0)
                this.StopCapture();
        }

        private void StopCapture()
        {
            BinaryWriter? writer = this.capture;
            this.capture = null;
            if (writer == null)
                return;
            long dataBytes = writer.BaseStream.Length - 44;
            writer.Seek(0, SeekOrigin.Begin);
            WavHeader(writer, (int)dataBytes);
            writer.Dispose();
            this.log($"Captured audio to {this.capturePath}.");
        }

        private static void WavHeader(BinaryWriter w, int dataBytes)
        {
            w.Write("RIFF"u8);
            w.Write(36 + dataBytes);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);
            w.Write((short)1);
            w.Write((short)2);
            w.Write(SampleRate);
            w.Write(SampleRate * 4);
            w.Write((short)4);
            w.Write((short)16);
            w.Write("data"u8);
            w.Write(dataBytes);
        }

        private enum EventType
        {
            NoteOn,
            NoteOff,
            ReleaseGroup,
            ReleaseAll
        }

        /// <param name="Voice">The player's instrument, when the note is for it.</param>
        private readonly record struct Event(EventType Type, long Group, int Generation, long Token, int Key, int Velocity,
            ChannelParams Params, PluginInstrument.Session? Voice, bool Paced = false);

        private readonly record struct Phrase(long Group, ChannelParams Parameters, IReadOnlyList<ScheduledNote> Notes, long? GameTick,
            PluginInstrument.Session? Voice, bool Paced);

        private readonly record struct ActiveNote(long Group, long Token, int Channel, int Key);

        private sealed class ChannelState
        {
            public ChannelParams Params;
            public bool Initialised;
            public long LastUsed;
            public readonly List<int> Held = new();
        }
    }
}
