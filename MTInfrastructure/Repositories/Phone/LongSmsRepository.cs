using MongoDB.Driver;
using MTCore.Entities.Phone.Message;

namespace MTInfrastructure.Repositories.Phone
{
    public interface ILongSmsStore
    {
        Task<List<LongSmsData>> GetSince(string modemImei, DateTime firstPartAfter);
        Task<List<LongSmsData>> GetNotStored();
        Task Save(LongSmsData message);
        Task DeleteStoredBefore(DateTime firstPartBefore);
    }

    public class LongSmsRepository : ILongSmsStore
    {
        private readonly IMongoCollection<LongSmsData> _collection;

        public LongSmsRepository(string connectionString, string databaseName)
        {
            _collection = new MongoClient(connectionString).GetDatabase(databaseName).GetCollection<LongSmsData>("LongSms");
        }

        public Task<List<LongSmsData>> GetSince(string modemImei, DateTime firstPartAfter)
        {
            return _collection.Find(m => m.ModemIMEI == modemImei && m.FirstPartAt > firstPartAfter).ToListAsync();
        }

        public Task<List<LongSmsData>> GetNotStored()
        {
            return _collection.Find(m => !m.IsStored).ToListAsync();
        }

        public Task Save(LongSmsData message)
        {
            return _collection.ReplaceOneAsync(m => m.Id == message.Id, message, new ReplaceOptions { IsUpsert = true });
        }

        public Task DeleteStoredBefore(DateTime firstPartBefore)
        {
            return _collection.DeleteManyAsync(m => m.IsStored && m.FirstPartAt <= firstPartBefore);
        }
    }
}