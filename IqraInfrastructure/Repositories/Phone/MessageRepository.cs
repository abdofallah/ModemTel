using IqraCore.Entities.Phone.Message;
using MongoDB.Driver;

namespace IqraInfrastructure.Repositories.Phone
{
    public class MessageRepository
    {
        private readonly string CollectionName = "Messages";
        private readonly IMongoCollection<MessageData> _messagesCollection;

        public MessageRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _messagesCollection = database.GetCollection<MessageData>(CollectionName);
        }

        public async Task<List<MessageData>> GetMessages(
            string phoneNumberId = null,
            MessageDirectionEnum? direction = null,
            int limit = 100)
        {
            var builder = Builders<MessageData>.Filter;
            var filter = builder.Empty;

            if (!string.IsNullOrEmpty(phoneNumberId))
            {
                filter = filter & builder.Eq(m => m.PhoneNumberId, phoneNumberId);
            }

            if (direction.HasValue)
            {
                filter = filter & builder.Eq(m => m.Direction, direction.Value);
            }

            return await _messagesCollection.Find(filter)
                .Sort(Builders<MessageData>.Sort.Descending(m => m.CreatedAt))
                .Limit(limit)
                .ToListAsync();
        }

        public async Task<MessageData> GetMessageById(string id)
        {
            return await _messagesCollection.Find(m => m.Id == id).FirstOrDefaultAsync();
        }

        public async Task<bool> InsertMessage(MessageData message)
        {
            try
            {
                await _messagesCollection.InsertOneAsync(message);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<bool> UpdateMessage(string id, UpdateDefinition<MessageData> update)
        {
            var result = await _messagesCollection.UpdateOneAsync(m => m.Id == id, update);
            return result.IsAcknowledged && result.ModifiedCount > 0;
        }
    }
}
