using MongoDB.Bson;
using MongoDB.Driver;
using MTCore.Entities.Notification;

namespace MTInfrastructure.Repositories.App
{
    public class NotificationRepository
    {
        private readonly string CollectionName = "Notifications";
        private readonly IMongoCollection<NotificationData> _notificationsCollection;

        public NotificationRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _notificationsCollection = database.GetCollection<NotificationData>(CollectionName);
        }

        public async Task InsertNotification(NotificationData notification)
        {
            await _notificationsCollection.InsertOneAsync(notification);
        }

        public async Task<(List<NotificationData> items, long total)> GetNotifications(bool unreadOnly, int page, int pageSize)
        {
            var filter = unreadOnly
                ? Builders<NotificationData>.Filter.Eq(n => n.IsRead, false)
                : Builders<NotificationData>.Filter.Empty;

            long total = await _notificationsCollection.CountDocumentsAsync(filter);
            var items = await _notificationsCollection.Find(filter)
                .Sort(Builders<NotificationData>.Sort.Descending(n => n.CreatedAt).Descending(n => n.Id))
                .Skip((page - 1) * pageSize)
                .Limit(pageSize)
                .ToListAsync();
            return (items, total);
        }

        public async Task<long> GetUnreadCount()
        {
            return await _notificationsCollection.CountDocumentsAsync(n => n.IsRead == false);
        }

        public async Task<bool> ExistsWithLink(string type, string link)
        {
            return await _notificationsCollection.Find(n => n.Type == type && n.Link == link).AnyAsync();
        }

        public async Task<NotificationData?> GetUnread(string type)
        {
            return await _notificationsCollection.Find(n => n.Type == type && n.IsRead == false).FirstOrDefaultAsync();
        }

        public async Task<bool> MarkRead(string id)
        {
            if (!ObjectId.TryParse(id, out _)) return false;
            var result = await _notificationsCollection.UpdateOneAsync(n => n.Id == id, Builders<NotificationData>.Update.Set(n => n.IsRead, true));
            return result.IsAcknowledged && result.MatchedCount > 0;
        }

        public async Task MarkAllRead()
        {
            await _notificationsCollection.UpdateManyAsync(n => n.IsRead == false, Builders<NotificationData>.Update.Set(n => n.IsRead, true));
        }

        public Task SetWebhookStatus(string id, string status)
        {
            return _notificationsCollection.UpdateOneAsync(n => n.Id == id, Builders<NotificationData>.Update.Set(n => n.WebhookStatus, status));
        }

        public Task SetEmailStatus(string id, string status)
        {
            return _notificationsCollection.UpdateOneAsync(n => n.Id == id, Builders<NotificationData>.Update.Set(n => n.EmailStatus, status));
        }
    }
}
