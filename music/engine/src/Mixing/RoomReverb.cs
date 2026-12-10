using System;
using MeltySynth;

namespace Junimo.Engine.Mixing
{
    /// <summary>
    /// The room a SoundFont's notes play in (MeltySynth's Freeverb), for sound that comes from somewhere else. The reverb
    /// is linear, so two of them in the same room sound as one would with both sends in it.
    /// </summary>
    public sealed class RoomReverb
    {
        private readonly Reverb reverb;
        private readonly int tail;          // frames after which nothing is left of a sound, in the largest room
        private float[] input = Array.Empty<float>(), wetL = Array.Empty<float>(), wetR = Array.Empty<float>();
        private int quiet = int.MaxValue;   // frames since something was sent

        public RoomReverb(int rate)
        {
            reverb = new Reverb(rate);
            tail = rate * 20;
        }

        /// <summary>As <see cref="Synthesizer.SetReverbRoom"/>.</summary>
        public void SetRoom(float size, float damp, float wet)
        {
            reverb.RoomSize = size;
            reverb.Damp = damp;
            reverb.Wet = wet;
        }

        /// <summary>Send some of a stereo sound to the room, and add what comes back to the mix.</summary>
        /// <param name="send">How much of it, as a channel's reverb send (CC91 / 127).</param>
        public void Add(float[] dryL, float[] dryR, float send, float[] left, float[] right)
        {
            int n = left.Length;
            if (input.Length != n)
            {
                input = new float[n];
                wetL = new float[n];
                wetR = new float[n];
            }
            float gain = reverb.InputGain * send, peak = 0;
            for (int i = 0; i < n; i++)
            {
                input[i] = gain * (dryL[i] + dryR[i]);
                peak = Math.Max(peak, Math.Abs(input[i]));
            }
            if (peak > 1e-9f)
                quiet = 0;
            else if (quiet > tail)
                return;
            else
                quiet += n;
            reverb.Process(input, wetL, wetR);
            for (int i = 0; i < n; i++)
            {
                left[i] += wetL[i];
                right[i] += wetR[i];
            }
        }
    }
}
