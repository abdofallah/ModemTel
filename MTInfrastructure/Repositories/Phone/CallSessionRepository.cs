using MTCore.Entities.Phone.Call;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.Phone
{
    public class CallSessionRepository
    {
        private readonly string CollectionName = "CallSessions";
        private readonly IMongoCollection<CallSessionData> _callSessionsCollection;

        public CallSessionRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _callSessionsCollection = database.GetCollection<CallSessionData>(CollectionName);

            ResetCallStatusOnAppLaunch().GetAwaiter().GetResult();
        }

        public async Task<List<CallSessionData>> GetCallSessions(string? phoneNumberId = null, CallStatusEnum? status = null, int limit = 100)
        {
            var builder = Builders<CallSessionData>.Filter;
            var filter = builder.Empty;

            if (!string.IsNullOrEmpty(phoneNumberId))
            {
                filter = filter & builder.Eq(c => c.PhoneNumberId, phoneNumberId);
            }

            if (status.HasValue)
            {
                filter = filter & builder.Eq(c => c.Status, status.Value);
            }

            return await _callSessionsCollection.Find(filter)
                .Sort(Builders<CallSessionData>.Sort.Descending(c => c.StartTime))
                .Limit(limit)
                .ToListAsync();
        }

        public async Task<CallSessionData> GetCallSessionById(string id)
        {
            return await _callSessionsCollection.Find(c => c.Id == id).FirstOrDefaultAsync();
        }

        public async Task<CallSessionData> GetCallSessionMediaTokenDataById(string id)
        {
            var project = Builders<CallSessionData>.Projection
                .Include(d => d.Id)
                .Include(d => d.MediaAuthToken)
                .Include(d => d.MediaTokenExpiry)
                .Include(d => d.MediaSessionId);

            return await _callSessionsCollection.Find(c => c.Id == id).Project<CallSessionData>(project).FirstOrDefaultAsync();
        }

        public async Task<CallSessionData> GetActiveCallSessionByModemIMEI(string imei)
        {
            var statuses = new[] { CallStatusEnum.Queued, CallStatusEnum.RingingIncoming, CallStatusEnum.RingingOutgoing, CallStatusEnum.CallInProgress };
            var filter = Builders<CallSessionData>.Filter.Eq(c => c.ModemIMEI, imei) &
                        Builders<CallSessionData>.Filter.In(c => c.Status, statuses);

            return await _callSessionsCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<CallSessionData> GetCallSessionByStatusAndModemImei(string imei, CallStatusEnum status)
        {
            var filter = Builders<CallSessionData>.Filter.Eq(c => c.ModemIMEI, imei) &
                        Builders<CallSessionData>.Filter.Eq(c => c.Status, status);
            return await _callSessionsCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<bool> InsertCallSession(CallSessionData callSession)
        {
            try
            {
                await _callSessionsCollection.InsertOneAsync(callSession);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<bool> UpdateCallSession(string id, UpdateDefinition<CallSessionData> update)
        {
            var result = await _callSessionsCollection.UpdateOneAsync(c => c.Id == id, update);
            return result.IsAcknowledged && result.ModifiedCount > 0;
        }

        private async Task ResetCallStatusOnAppLaunch()
        {
            // Set all incoming calls as missedcalls
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.RingingIncoming), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.MissedCallIncoming));

            // Set all outgoing calls as no answer
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.RingingOutgoing), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.NoAnswerOutgoing));

            // Set all ongoing calls as completed
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.CallInProgress), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.Unknown));
        }
    }
}
