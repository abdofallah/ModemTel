namespace MTInfrastructure.Managers.Audio
{
    public class ClockDriftCorrector
    {
        private const int AverageMs = 10000;
        private const int StartMs = 40;
        private const int StopMs = 10;
        private const double MaxChange = 0.0025;

        private readonly int _samplesPerMs;
        private readonly bool _isOnlySlower;
        private readonly SoundStretcher _stretcher = new SoundStretcher();
        private double _averageLead;
        private double _usualLead;
        private long _measuredSamples;
        private bool _isCorrecting;

        public ClockDriftCorrector(int samplesPerMs, bool isOnlySlower)
        {
            _samplesPerMs = samplesPerMs;
            _isOnlySlower = isOnlySlower;
        }

        public long UsualLead => (long)(IsLearning ? _averageLead : _usualLead);

        private bool IsLearning => _measuredSamples < AverageMs * _samplesPerMs;

        public byte[] Correct(byte[] data, long lead)
        {
            int count = data.Length / 2;
            bool wasLearning = IsLearning;
            _measuredSamples += count;
            _averageLead += (lead - _averageLead) * count / Math.Max(count, Math.Min(_measuredSamples, AverageMs * _samplesPerMs));
            if (wasLearning) _usualLead = _averageLead;

            double error = _averageLead - _usualLead;
            if (_isOnlySlower) error = Math.Min(0, error);
            _isCorrecting = Math.Abs(error) > (_isCorrecting ? StopMs : StartMs) * _samplesPerMs;
            return _stretcher.Process(data, _isCorrecting ? 1 + Math.Sign(error) * MaxChange : 1);
        }

        public byte[] Flush()
        {
            return _stretcher.Flush();
        }

        public void Reset()
        {
            _stretcher.Reset();
            _averageLead = 0;
            _usualLead = 0;
            _measuredSamples = 0;
            _isCorrecting = false;
        }
    }
}
