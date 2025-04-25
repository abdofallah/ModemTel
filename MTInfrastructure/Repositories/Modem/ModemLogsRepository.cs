using MTCore.Entities.Modem.Log;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.Modem
{
    public class ModemLogsRepository
    {
        private readonly string CollectionName = "ModemsLogs";
        private readonly IMongoCollection<ModemLogData> _modemLogsCollection;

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
        }

        public async Task<List<ModemLogData>> GetModemLogs(string imei, DateTime? since = null, DateTime? until = null, int maxLogs = 100)
        {
            var builder = Builders<ModemLogData>.Filter;
            var filter = builder.Eq(x => x.ModemIMEI, imei);
            var sort = Builders<ModemLogData>.Sort.Ascending(x => x.Timestamp);

            if (since.HasValue)
            {
                // Use Gt instead of Gte
                filter &= builder.Gt(x => x.Timestamp, since.Value);
            }

            if (until.HasValue)
            {
                filter &= builder.Lte(x => x.Timestamp, until.Value);
            }

            if (since.HasValue && !until.HasValue)
            {
                sort = Builders<ModemLogData>.Sort.Descending(x => x.Timestamp);
            }

            return await _modemLogsCollection.Find(filter)
                .Sort(sort)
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
