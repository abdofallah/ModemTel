using MTCore.Entities.Modem.Log;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.Modem
{
    public class ModemLogsRepository
    {
        private readonly string CollectionName = "ModemsLogs";
        private readonly IMongoCollection<ModemLogData> _modemLogsCollection;

        public event Action<ModemLogData>? OnInserted;

        public ModemLogsRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _modemLogsCollection = database.GetCollection<ModemLogData>(CollectionName);

            CreateIndexes();
        }

        private async void CreateIndexes()
        {
            var indexKeysDefinition = Builders<ModemLogData>.IndexKeys
                .Ascending(x => x.ModemIMEI)
                .Descending(x => x.Timestamp);

            await _modemLogsCollection.Indexes.CreateOneAsync(
                new CreateIndexModel<ModemLogData>(indexKeysDefinition));
        }

        public async Task InsertLog(ModemLogData log)
        {
            await _modemLogsCollection.InsertOneAsync(log);
            OnInserted?.Invoke(log);
        }

        public async Task<List<ModemLogData>> GetModemLogs(string imei, DateTime? since, DateTime? until, DateTime? cursorTimestamp, string? cursorId, int maxLogs)
        {
            var builder = Builders<ModemLogData>.Filter;
            var filter = builder.Eq(x => x.ModemIMEI, imei);

            if (since.HasValue)
            {
                filter &= builder.Gte(x => x.Timestamp, since.Value);
            }

            if (until.HasValue)
            {
                filter &= builder.Lte(x => x.Timestamp, until.Value);
            }

            if (cursorTimestamp.HasValue)
            {
                filter &= builder.Or(
                    builder.Lt(x => x.Timestamp, cursorTimestamp.Value),
                    builder.Eq(x => x.Timestamp, cursorTimestamp.Value) & builder.Lt(x => x.Id, cursorId)
                );
            }

            return await _modemLogsCollection.Find(filter)
                .Sort(Builders<ModemLogData>.Sort.Descending(x => x.Timestamp).Descending(x => x.Id))
                .Limit(maxLogs)
                .ToListAsync();
        }

        public async Task DeleteOldLogs(int daysToKeep)
        {
            var cutoffDate = DateTime.UtcNow.AddDays(-daysToKeep);
            await _modemLogsCollection.DeleteManyAsync(x => x.Timestamp < cutoffDate);
        }
    }
}
