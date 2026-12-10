using System;

namespace Junimo.Engine.Output
{
    /// <summary>
    /// Where rendered sound goes. A few buffers of it are always queued ahead of what's being heard; one thread feeds it:
    /// <see cref="WaitForRoom"/>, <see cref="Lost"/>, then <see cref="Submit"/>.
    /// </summary>
    public interface IAudioOutput : IDisposable
    {
        /// <summary>Frames per buffer.</summary>
        int Frames { get; }

        /// <summary>How long from now until the next buffer handed over is heard.</summary>
        double DelayMs { get; }

        /// <summary>How long making the next buffer may take, from when there was room for it, before the output runs dry.</summary>
        double SlackMs { get; }

        /// <summary>Times it ran dry while there was something to hear.</summary>
        int RanDry { get; }

        /// <summary>Wait until there's room for another buffer; false if there still isn't after that long.</summary>
        /// <exception cref="AudioOutputException">The output can't be used any more.</exception>
        bool WaitForRoom(int timeoutMs);

        /// <summary>How much time has gone by unfilled since the last buffer, because the output ran dry: the next buffer
        /// comes that much after it, so it's to be the sound of then. Nearly always 0; a multiple of 64 frames.</summary>
        int Lost();

        /// <param name="samples"><see cref="Frames"/> frames, left and right in turn.</param>
        /// <param name="silent">There's nothing to hear in it.</param>
        /// <exception cref="AudioOutputException">The output can't be used any more.</exception>
        void Submit(float[] samples, bool silent);

        /// <summary>Queue more from now on, if it can: making a buffer took longer than there was time for.</summary>
        void Deepen();
    }

    public sealed class AudioOutputException : Exception
    {
        public AudioOutputException(string message) : base(message)
        {
        }
    }
}
