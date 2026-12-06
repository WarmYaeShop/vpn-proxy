namespace EpicUA {
    sealed class ProxyTrafficCounter {
        long previous = -1;
        string generation;
        public long SessionBytes { get; private set; }
        public long Observe(long value, string currentGeneration) {
            if (value < 0) return 0;
            long delta = previous < 0 ? 0 : generation != currentGeneration || value < previous ? value : value - previous;
            generation = currentGeneration;
            previous = value;
            SessionBytes += delta;
            return delta;
        }
        public void ResetSession() { SessionBytes = 0; }
    }
}
