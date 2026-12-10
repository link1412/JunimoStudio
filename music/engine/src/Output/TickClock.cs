using System;

namespace Junimo.Engine.Output
{
    /// <summary>
    /// Places game ticks on the output's frames, so that blocks triggered so many ticks apart sound exactly that far
    /// apart, however unevenly the game's frames come. Each tick says which frame is the first that can still be filled
    /// (<see cref="Tick"/>). A tick's notes go to tick * frames per tick + an offset that nearly every recent tick would
    /// have been in time for: as little waiting as the game's unevenness allows.
    /// <para>The offset has to follow, since the two clocks drift and a hitch can cost the game time for good: at once
    /// while nothing is being played, otherwise too slowly to hear. When the game has fallen behind it and stays there, or
    /// the output stood still while the game went on, it moves in one go: one uneven step instead of a ragged bar. A tick
    /// that merely comes late (the game hitched and is catching up) has its notes played as soon as possible and moves
    /// nothing.</para>
    /// </summary>
    public sealed class TickClock
    {
        private const int Window = 240;         // the ticks it goes by (4 s)
        private const int MayBeLate = Window / 20;
        private const int Recent = 12;          // ticks in a row that need another offset altogether before it jumps
        private const int FarEarly = 4;         // ticks: waiting this much longer than needed isn't worth a smooth change
        private const double Slew = 0.01;       // how fast the offset moves while music plays: 10 ms a second

        private readonly int framesPerTick;
        private readonly long[] needs = new long[Window];   // the offset each of them needed to be in time
        private readonly long[] sorted = new long[Window];
        private readonly long[] recent = new long[Recent];
        private int count, next, recentCount;
        private double offset;

        public TickClock(int framesPerTick) => this.framesPerTick = framesPerTick;

        /// <summary>Times the two clocks had come apart and the offset moved in one go.</summary>
        public int Slips { get; private set; }

        /// <summary>How long before they're due a typical tick's notes are known, in frames: what evens the game out.</summary>
        public long Margin { get; private set; }

        /// <summary>A game tick begins.</summary>
        /// <param name="earliest">The first output frame that can still be filled.</param>
        /// <param name="idle">Nothing has been played for a while, so nobody hears the offset jump.</param>
        public void Tick(long tick, long earliest, bool idle)
        {
            long need = earliest - tick * framesPerTick;
            Array.Copy(recent, 1, recent, 0, Recent - 1);
            recent[Recent - 1] = need;
            recentCount = Math.Min(recentCount + 1, Recent);
            if (count > 0 && Lost())
            {
                Slips++;
                count = next = 0;
                foreach (long n in recent)
                    Add(n);
                offset = Wanted();
                return;
            }
            // a tick far behind the others is a hitch, and says nothing about the ticks to come
            if (count < Recent || need <= offset + 2 * framesPerTick)
                Add(need);
            double wanted = Wanted();
            offset = idle || count < Recent
                ? wanted
                : offset + Math.Clamp(wanted - offset, -Slew * framesPerTick, Slew * framesPerTick);
        }

        /// <summary>The frame a tick's notes start on, never before <paramref name="earliest"/>.</summary>
        public long FrameOf(long tick, long earliest) => Math.Max(earliest, tick * framesPerTick + (long)Math.Round(offset));

        private void Add(long need)
        {
            needs[next] = need;
            next = (next + 1) % Window;
            count = Math.Min(count + 1, Window);
        }

        /// <summary>The offset all but a few of the ticks would have been in time for.</summary>
        private double Wanted()
        {
            Array.Copy(needs, sorted, count);
            Array.Sort(sorted, 0, count);
            long wanted = sorted[count - 1 - count * MayBeLate / Window];
            Margin = wanted - sorted[count / 2];
            return wanted;
        }

        /// <summary>The last ticks all came far too early for the offset, or all too late and it isn't getting better (a
        /// game that's catching up runs its ticks at once, so each is less late than the one before).</summary>
        private bool Lost()
        {
            if (recentCount < Recent)
                return false;
            long least = long.MaxValue, early = long.MinValue, late = long.MinValue;
            for (int i = 0; i < Recent; i++)
            {
                least = Math.Min(least, recent[i]);
                if (i < Recent / 2)
                    early = Math.Max(early, recent[i]);
                else
                    late = Math.Max(late, recent[i]);
            }
            return Math.Max(early, late) < offset - FarEarly * framesPerTick
                || least > offset + framesPerTick / 4 && early - late < framesPerTick;
        }
    }
}
