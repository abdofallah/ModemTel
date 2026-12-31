using MTCore.Entities.Phone.Message;
using MongoDB.Bson;
using MongoDB.Driver;
using MTInfrastructure.Helpers;

namespace MTInfrastructure.Repositories.Phone
{
    public class MessageRepository
    {
        private readonly string CollectionName = "Messages";
        private readonly IMongoCollection<MessageData> _messagesCollection;

        public event Action<string>? OnChanged;

        public MessageRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _messagesCollection = database.GetCollection<MessageData>(CollectionName);
            CreateIndexes();
        }

        private async void CreateIndexes()
        {
            try
            {
                var keys = Builders<MessageData>.IndexKeys;
                await _messagesCollection.Indexes.CreateManyAsync(new[]
                {
                    new CreateIndexModel<MessageData>(keys.Descending(m => m.CreatedAt)),
                    new CreateIndexModel<MessageData>(keys.Ascending(m => m.PhoneNumberId).Descending(m => m.CreatedAt))
                });
            }
            catch (Exception) { /* Ignore, queries still work without the index */ }
        }

        public async Task<(List<MessageData> items, List<(MessageDirectionEnum direction, MessageStatusEnum status, long count)> groups)> GetMessageHistory(
            string? phoneNumberId, string? modemImei, MessageDirectionEnum? direction, List<MessageStatusEnum> statuses,
            string? searchPattern, DateTime? from, DateTime? to, int page, int pageSize)
        {
            var builder = Builders<MessageData>.Filter;
            var filter = builder.Empty;

            if (!string.IsNullOrEmpty(phoneNumberId)) filter &= builder.Eq(m => m.PhoneNumberId, phoneNumberId);
            if (!string.IsNullOrEmpty(modemImei)) filter &= builder.Eq(m => m.ModemIMEI, modemImei);
            if (direction.HasValue) filter &= builder.Eq(m => m.Direction, direction.Value);
            if (statuses.Count > 0) filter &= builder.In(m => m.Status, statuses);
            if (from.HasValue) filter &= builder.Gte(m => m.CreatedAt, from.Value);
            if (to.HasValue) filter &= builder.Lt(m => m.CreatedAt, to.Value);
            if (!string.IsNullOrEmpty(searchPattern))
            {
                var regex = new BsonRegularExpression(searchPattern, "i");
                filter &= builder.Or(builder.Regex(m => m.From, regex), builder.Regex(m => m.To, regex), builder.Regex(m => m.Body, regex));
            }

            var items = await _messagesCollection.Find(filter)
                .Sort(Builders<MessageData>.Sort.Descending(m => m.CreatedAt).Descending(m => m.Id))
                .Skip((page - 1) * pageSize)
                .Limit(pageSize)
                .ToListAsync();

            var groupDocuments = await _messagesCollection.Aggregate()
                .Match(filter)
                .Group(new BsonDocument
                {
                    { "_id", new BsonDocument { { "direction", "$Direction" }, { "status", "$Status" } } },
                    { "count", new BsonDocument("$sum", 1) }
                })
                .ToListAsync();

            var groups = groupDocuments.Select(d => (
                (MessageDirectionEnum)d["_id"]["direction"].ToInt32(),
                (MessageStatusEnum)d["_id"]["status"].ToInt32(),
                d["count"].ToInt64()
            )).ToList();

            return (items, groups);
        }

        public static FilterDefinition<MessageData> GetListFilter(IReadOnlyCollection<string>? allowedNumberIds, string? phoneNumberId, MessageDirectionEnum? direction)
        {
            var builder = Builders<MessageData>.Filter;
            var filter = allowedNumberIds == null ? builder.Empty : builder.In(m => m.PhoneNumberId, allowedNumberIds);

            if (!string.IsNullOrEmpty(phoneNumberId))
            {
                filter = filter & builder.Eq(m => m.PhoneNumberId, phoneNumberId);
            }

            if (direction.HasValue)
            {
                filter = filter & builder.Eq(m => m.Direction, direction.Value);
            }
            return filter;
        }

        public async Task<List<MessageData>> GetMessages(
            IReadOnlyCollection<string>? allowedNumberIds,
            string? phoneNumberId = null,
            MessageDirectionEnum? direction = null,
            CursorQuery? query = null)
        {
            query ??= CursorQuery.Default;
            var newestFirst = Builders<MessageData>.Sort.Descending(m => m.CreatedAt);
            return await _messagesCollection.Find(GetListFilter(allowedNumberIds, phoneNumberId, direction) & query.CreateFilter<MessageData>(m => m.CreatedAt, m => m.Id))
                .Sort(query.IsUsed ? newestFirst.Descending(m => m.Id) : newestFirst)
                .Limit(query.RowsToRead)
                .ToListAsync();
        }

        public async Task<MessageData> GetMessageById(string id)
        {
            if (!ObjectId.TryParse(id, out _)) return null!;
            return await _messagesCollection.Find(m => m.Id == id).FirstOrDefaultAsync();
        }

        public async Task<bool> InsertMessage(MessageData message)
        {
            try
            {
                await _messagesCollection.InsertOneAsync(message);
                OnChanged?.Invoke(message.Id);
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
            OnChanged?.Invoke(id);
            return result.IsAcknowledged && result.ModifiedCount > 0;
        }
    }
}
