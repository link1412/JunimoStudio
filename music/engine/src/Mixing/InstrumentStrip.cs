using System;

namespace Junimo.Engine.Mixing
{
    /// <summary>
    /// Puts an instrument's whole stereo sound among the SoundFont's notes: panned as the SoundFont's own stereo samples
    /// are, with its share sent to the room. One instrument has one place, though the blocks playing it are in several:
    /// it's where the notes struck lately come from, the loudest counting most.
    /// </summary>
    public sealed class InstrumentStrip
    {
        private const double Memory = 1.0;      // seconds: a note struck that long ago counts for a third
        private const double Glide = 0.1;       // seconds to most of the way to another place, while it's sounding
        private const int Fade = 64;            // frames, where its sound breaks off or comes back
        private const float Quiet = 1e-4f;

        private readonly int rate;
        private readonly RoomReverb room;
        private float[] dryL = Array.Empty<float>(), dryR = Array.Empty<float>();
        private double weight, pan, send;       // of the notes struck lately
        private double panNow, sendNow;
        private float peak;                     // of the last stretch
        private float lastL, lastR;
        private bool missing;

        public InstrumentStrip(int rate)
        {
            this.rate = rate;
            room = new RoomReverb(rate);
        }

        /// <summary>As <see cref="MeltySynth.Synthesizer.SetReverbRoom"/>.</summary>
        public void SetRoom(float size, float damp, float wet) => room.SetRoom(size, damp, wet);

        /// <summary>A note is struck.</summary>
        /// <param name="pan">-1 left to 1 right, as a channel's pan (CC10).</param>
        /// <param name="send">How much of it goes to the room, as a channel's reverb send (CC91 / 127).</param>
        public void Strike(int velocity, double pan, double send)
        {
            weight += velocity;
            this.pan += (pan - this.pan) * velocity / weight;
            this.send += (send - this.send) * velocity / weight;
        }

        /// <summary>Add the instrument's next stretch to the mix.</summary>
        /// <param name="audio">Left and right in turn; empty if there is none (it didn't come in time).</param>
        public void Add(ReadOnlySpan<float> audio, float gain, float[] left, float[] right)
        {
            int n = left.Length;
            if (dryL.Length != n)
            {
                dryL = new float[n];
                dryR = new float[n];
            }
            Array.Clear(dryL, 0, n);
            Array.Clear(dryR, 0, n);

            var from = Pan(panNow);
            double passed = n / (double)rate, step = peak < Quiet ? 1 : 1 - Math.Exp(-passed / Glide);  // unheard, it jumps
            panNow += (pan - panNow) * step;
            sendNow += (send - sendNow) * step;
            weight *= Math.Exp(-passed / Memory);
            var to = Pan(panNow);
            if (step == 1)
                from = to;

            peak = 0;
            if (audio.Length < 2 * n)
            {
                for (int i = 0; i < Math.Min(Fade, n) && !missing; i++)
                {
                    dryL[i] = lastL * (1 - (i + 1f) / Fade);
                    dryR[i] = lastR * (1 - (i + 1f) / Fade);
                }
                missing = true;
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    float l = gain * audio[2 * i], r = gain * audio[2 * i + 1], t = (i + 1f) / n;
                    if (missing && i < Fade)
                    {
                        l *= (i + 1f) / Fade;
                        r *= (i + 1f) / Fade;
                    }
                    peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
                    dryL[i] = l * Between(from.LL, to.LL, t) + r * Between(from.RL, to.RL, t);
                    dryR[i] = r * Between(from.RR, to.RR, t) + l * Between(from.LR, to.LR, t);
                }
                missing = false;
                lastL = dryL[n - 1];
                lastR = dryR[n - 1];
            }
            for (int i = 0; i < n; i++)
            {
                left[i] += dryL[i];
                right[i] += dryR[i];
            }
            room.Add(dryL, dryR, (float)sendNow, left, right);
        }

        /// <summary>What a SoundFont's hard left and hard right samples get from a channel's pan: towards one side, the
        /// other side's moves over, to the middle at most.</summary>
        private static (float LL, float LR, float RR, float RL) Pan(double pan)
        {
            double angle = Math.Min(1, Math.Abs(pan)) * Math.PI / 4;
            float stays = (float)Math.Cos(angle), moves = (float)Math.Sin(angle);
            return pan >= 0 ? (stays, moves, 1, 0) : (1, 0, stays, moves);
        }

        private static float Between(float a, float b, float t) => a + (b - a) * t;
    }
}
