using System;
using System.Threading;
using Junimo.Engine.Output;
using Microsoft.Xna.Framework.Audio;

namespace JunimoOrchestra.Audio
{
    /// <summary>The game's own audio (MonoGame's, over OpenAL). It's there on every system, but it gives a buffer back only
    /// once per game frame, so it takes a long queue to get over an uneven one. Opened and closed on the game thread.</summary>
    internal sealed class GameOutput : IAudioOutput
    {
        public const int BufferFrames = 512;   // ~11.6 ms
        public const int Depth = 8;            // ~93 ms

        private readonly DynamicSoundEffectInstance instance;
        private readonly int rate;
        private readonly byte[] bytes = new byte[BufferFrames * 4];
        private bool started;

        public GameOutput(int rate)
        {
            this.rate = rate;
            this.instance = new DynamicSoundEffectInstance(rate, AudioChannels.Stereo);
        }

        public int Frames => BufferFrames;

        public double DelayMs => this.instance.PendingBufferCount * BufferFrames * 1000.0 / this.rate;

        public double SlackMs => Math.Max(0, this.instance.PendingBufferCount - 1) * BufferFrames * 1000.0 / this.rate;

        public int RanDry { get; private set; }

        public bool WaitForRoom(int timeoutMs)
        {
            for (int waited = 0; this.instance.PendingBufferCount >= Depth; waited++)
            {
                if (waited >= timeoutMs)
                    return false;
                Thread.Sleep(1);
            }
            return true;
        }

        public int Lost() => 0;   // when it runs dry it stops, and goes on with the next buffer

        public void Submit(float[] samples, bool silent)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                short x = (short)(samples[i] * 32767f);
                this.bytes[2 * i] = (byte)x;
                this.bytes[2 * i + 1] = (byte)(x >> 8);
            }
            if (this.started && !silent && this.instance.PendingBufferCount == 0)
                this.RanDry++;
            this.instance.SubmitBuffer(this.bytes);
            if (!this.started)
            {
                this.instance.Play();
                this.started = true;
            }
        }

        public void Deepen()
        {
            // it's as long as it gets
        }

        public override string ToString() => $"the game's output {Depth} x {BufferFrames} frames, ran dry {this.RanDry}x";

        public void Dispose()
        {
            this.instance.Stop();
            this.instance.Dispose();
        }
    }
}
