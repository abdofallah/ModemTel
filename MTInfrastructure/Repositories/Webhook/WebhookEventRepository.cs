using MongoDB.Driver;
using MTCore.Entities.Webhook;

namespace MTInfrastructure.Repositories.Webhook
{
    public interface IWebhookEventStore
    {
        Task<List<WebhookEventData>> GetAll();
        Task Save(WebhookEventData webhookEvent);
        Task Delete(IReadOnlyCollection<string> ids);
    }

    public class WebhookEventRepository : IWebhookEventStore
    {
        private readonly IMongoCollection<WebhookEventData> _collection;

        public WebhookEventRepository(string connectionString, string databaseName)
        {
            _collection = new MongoClient(connectionString).GetDatabase(databaseName).GetCollection<WebhookEventData>("WebhookEvents");
        }

        public Task<List<WebhookEventData>> GetAll() => _collection.Find(_ => true).ToListAsync();

        public Task Save(WebhookEventData webhookEvent)
        {
            return _collection.ReplaceOneAsync(e => e.Id == webhookEvent.Id, webhookEvent, new ReplaceOptions { IsUpsert = true });
        }

        public Task Delete(IReadOnlyCollection<string> ids)
        {
            return _collection.DeleteManyAsync(Builders<WebhookEventData>.Filter.In(e => e.Id, ids));
        }
    }
}
