namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// Redis's object access clocks. LRU: a 24-bit clock of seconds (<c>LRU_CLOCK</c>, resolution 1000 ms) and
    /// idle time estimated with wrap-around (<c>estimateObjectIdleTime</c>). LFU: 16 bits of minutes since the
    /// epoch (the last decrement time) and an 8-bit logarithmic counter, starting at
    /// <see cref="LfuInitialValue"/>, incremented with probability 1 / ((counter - 5) * log-factor + 1)
    /// (<c>LFULogIncr</c>) and decremented by one per <c>lfu-decay-time</c> minutes elapsed
    /// (<c>LFUDecrAndReturn</c>).
    /// </summary>
    public static class MemoryAccessClock
    {
        #region Public-Members

        /// <summary>
        /// Largest LRU clock value (2^24 - 1).
        /// </summary>
        public static uint LruClockMax
        {
            get
            {
                return _LruClockMax;
            }
        }

        /// <summary>
        /// LRU clock resolution in milliseconds.
        /// </summary>
        public static long LruClockResolutionMs
        {
            get
            {
                return _LruClockResolutionMs;
            }
        }

        /// <summary>
        /// Initial LFU counter for a new key (Redis <c>LFU_INIT_VAL</c>).
        /// </summary>
        public static uint LfuInitialValue
        {
            get
            {
                return _LfuInitialValue;
            }
        }

        /// <summary>
        /// Default <c>lfu-log-factor</c>.
        /// </summary>
        public static int DefaultLfuLogFactor
        {
            get
            {
                return _DefaultLfuLogFactor;
            }
        }

        /// <summary>
        /// Default <c>lfu-decay-time</c>, in minutes.
        /// </summary>
        public static int DefaultLfuDecayMinutes
        {
            get
            {
                return _DefaultLfuDecayMinutes;
            }
        }

        #endregion

        #region Private-Members

        private static readonly uint _LruClockMax = (1u << 24) - 1;
        private static readonly long _LruClockResolutionMs = 1000;
        private static readonly uint _LfuInitialValue = 5;
        private static readonly int _DefaultLfuLogFactor = 10;
        private static readonly int _DefaultLfuDecayMinutes = 1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The LRU clock at a time.
        /// </summary>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <returns>Clock.</returns>
        public static uint LruClock(long nowMs)
        {
            return (uint)((nowMs / _LruClockResolutionMs) & _LruClockMax);
        }

        /// <summary>
        /// Estimated idle time of an object, in milliseconds, from its LRU clock (handles one wrap).
        /// </summary>
        /// <param name="objectClock">The object's LRU clock.</param>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <returns>Idle milliseconds.</returns>
        public static long EstimateIdleMs(uint objectClock, long nowMs)
        {
            uint clock = LruClock(nowMs);
            if (clock >= objectClock) return (clock - objectClock) * _LruClockResolutionMs;
            return ((_LruClockMax - objectClock) + clock) * _LruClockResolutionMs;
        }

        /// <summary>
        /// Minutes since the epoch, 16 bits (Redis <c>LFUGetTimeInMinutes</c>).
        /// </summary>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <returns>Minutes.</returns>
        public static uint LfuMinutes(long nowMs)
        {
            return (uint)((nowMs / 1000 / 60) & 65535);
        }

        /// <summary>
        /// Minutes elapsed since a stored 16-bit minute value, with wrap-around (Redis <c>LFUTimeElapsed</c>).
        /// </summary>
        /// <param name="lastMinutes">Stored minutes.</param>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <returns>Elapsed minutes.</returns>
        public static uint LfuTimeElapsed(uint lastMinutes, long nowMs)
        {
            uint now = LfuMinutes(nowMs);
            if (now >= lastMinutes) return now - lastMinutes;
            return 65535 - lastMinutes + now;
        }

        /// <summary>
        /// The packed LFU state of a new object.
        /// </summary>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <returns>State.</returns>
        public static uint LfuInitialState(long nowMs)
        {
            return Pack(LfuMinutes(nowMs), _LfuInitialValue);
        }

        /// <summary>
        /// The counter of a packed LFU state.
        /// </summary>
        /// <param name="state">State.</param>
        /// <returns>Counter.</returns>
        public static uint LfuCounter(uint state)
        {
            return state & 255;
        }

        /// <summary>
        /// The counter after decay (Redis <c>LFUDecrAndReturn</c>): decremented by the number of decay periods
        /// elapsed, never below zero. Does not change the stored state.
        /// </summary>
        /// <param name="state">State.</param>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <param name="decayMinutes">Decay period in minutes; 0 disables decay.</param>
        /// <returns>Decayed counter.</returns>
        public static uint LfuDecrAndReturn(uint state, long nowMs, int decayMinutes)
        {
            uint lastMinutes = state >> 8;
            uint counter = state & 255;
            uint periods = decayMinutes > 0 ? LfuTimeElapsed(lastMinutes, nowMs) / (uint)decayMinutes : 0;
            if (periods == 0) return counter;
            return periods > counter ? 0 : counter - periods;
        }

        /// <summary>
        /// Increment a counter logarithmically (Redis <c>LFULogIncr</c>).
        /// </summary>
        /// <param name="counter">Counter.</param>
        /// <param name="logFactor">Log factor.</param>
        /// <param name="random">Random source.</param>
        /// <returns>New counter.</returns>
        public static uint LfuLogIncr(uint counter, int logFactor, Random random)
        {
            if (counter == 255) return 255;
            double r = random.NextDouble();
            double baseval = counter < _LfuInitialValue ? 0 : counter - _LfuInitialValue;
            double p = 1.0 / ((baseval * logFactor) + 1);
            return r < p ? counter + 1 : counter;
        }

        /// <summary>
        /// The packed state after an access (Redis <c>updateLFU</c>): decay, then a logarithmic increment, stamped
        /// with the current minutes.
        /// </summary>
        /// <param name="state">State.</param>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <param name="logFactor">Log factor.</param>
        /// <param name="decayMinutes">Decay period in minutes.</param>
        /// <param name="random">Random source.</param>
        /// <returns>New state.</returns>
        public static uint LfuTouch(uint state, long nowMs, int logFactor, int decayMinutes, Random random)
        {
            uint counter = LfuDecrAndReturn(state, nowMs, decayMinutes);
            counter = LfuLogIncr(counter, logFactor, random);
            return Pack(LfuMinutes(nowMs), counter);
        }

        /// <summary>
        /// Pack minutes and a counter.
        /// </summary>
        /// <param name="minutes">Minutes (16 bits).</param>
        /// <param name="counter">Counter (8 bits).</param>
        /// <returns>State.</returns>
        public static uint Pack(uint minutes, uint counter)
        {
            return ((minutes & 65535) << 8) | (counter & 255);
        }

        #endregion
    }
}
