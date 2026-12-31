namespace MTInfrastructure.Managers.Audio
{
    public class ClockDifference
    {
        private long _count;
        private double _averageTime;
        private double _averageLead;
        private double _timeSpread;
        private double _sharedSpread;

        public double Percent => _timeSpread > 0 ? _sharedSpread / _timeSpread * 100 : 0;

        public void Add(long time, long lead)
        {
            _count++;
            double timeOffset = time - _averageTime;
            _averageTime += timeOffset / _count;
            _averageLead += (lead - _averageLead) / _count;
            _timeSpread += timeOffset * (time - _averageTime);
            _sharedSpread += timeOffset * (lead - _averageLead);
        }
    }
}
