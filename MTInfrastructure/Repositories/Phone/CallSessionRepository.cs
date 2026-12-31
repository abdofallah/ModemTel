using MTCore.Entities.Phone.Call;
using MongoDB.Bson;
using MongoDB.Driver;
using MTInfrastructure.Helpers;

namespace MTInfrastructure.Repositories.Phone
{
    public class CallSessionRepository
    {
        private readonly string CollectionName = "CallSessions";
        private readonly IMongoCollection<CallSessionData> _callSessionsCollection;

        public static readonly CallStatusEnum[] ActiveStatuses = new[] { CallStatusEnum.Queued, CallStatusEnum.RingingIncoming, CallStatusEnum.RingingOutgoing, CallStatusEnum.CallInProgress };

        public event Action<string>? OnChanged;

        public CallSessionRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _callSessionsCollection = database.GetCollection<CallSessionData>(CollectionName);

            ResetCallStatusOnAppLaunch().GetAwaiter().GetResult();
            CreateIndexes();
        }

        private async void CreateIndexes()
        {
            try
            {
                var keys = Builders<CallSessionData>.IndexKeys;
                await _callSessionsCollection.Indexes.CreateManyAsync(new[]
                {
                    new CreateIndexModel<CallSessionData>(keys.Descending(c => c.StartTime)),
                    new CreateIndexModel<CallSessionData>(keys.Ascending(c => c.PhoneNumberId).Descending(c => c.StartTime))
                });
            }
            catch (Exception) { /* Ignore, queries still work without the index */ }
        }

        public static FilterDefinition<CallSessionData> GetListFilter(IReadOnlyCollection<string>? allowedNumberIds, string? phoneNumberId, List<CallStatusEnum>? status)
        {
            var builder = Builders<CallSessionData>.Filter;
            var filter = allowedNumberIds == null ? builder.Empty : builder.In(c => c.PhoneNumberId, allowedNumberIds);

            if (!string.IsNullOrEmpty(phoneNumberId))
            {
                filter = filter & builder.Eq(c => c.PhoneNumberId, phoneNumberId);
            }

            if (status != null && status.Count > 0)
            {
                filter = filter & builder.In(c => c.Status, status);
            }
            return filter;
        }

        public async Task<List<CallSessionData>> GetCallSessions(IReadOnlyCollection<string>? allowedNumberIds, string? phoneNumberId = null, List<CallStatusEnum>? status = null, CursorQuery? query = null)
        {
            query ??= CursorQuery.Default;
            var newestFirst = Builders<CallSessionData>.Sort.Descending(c => c.StartTime);
            return await _callSessionsCollection.Find(GetListFilter(allowedNumberIds, phoneNumberId, status) & query.CreateFilter<CallSessionData>(c => c.StartTime, c => c.Id))
                .Sort(query.IsUsed ? newestFirst.Descending(c => c.Id) : newestFirst)
                .Limit(query.RowsToRead)
                .ToListAsync();
        }

        public async Task<CallSessionData> GetCallSessionById(string id)
        {
            if (!ObjectId.TryParse(id, out _)) return null!;
            return await _callSessionsCollection.Find(c => c.Id == id).FirstOrDefaultAsync();
        }

        public async Task<CallSessionData> GetActiveCallSessionByModemIMEI(string imei)
        {
            var filter = Builders<CallSessionData>.Filter.Eq(c => c.ModemIMEI, imei) &
                        Builders<CallSessionData>.Filter.In(c => c.Status, ActiveStatuses);

            return await _callSessionsCollection.Find(filter).Sort(Builders<CallSessionData>.Sort.Descending(c => c.StartTime)).FirstOrDefaultAsync();
        }

        public async Task<List<CallSessionData>> GetActiveCallSessions()
        {
            return await _callSessionsCollection.Find(Builders<CallSessionData>.Filter.In(c => c.Status, ActiveStatuses))
                .Sort(Builders<CallSessionData>.Sort.Descending(c => c.StartTime))
                .ToListAsync();
        }

        public async Task<bool> UpdateCallSessionInStatus(string id, IEnumerable<CallStatusEnum> currentStatuses, UpdateDefinition<CallSessionData> update)
        {
            var filter = Builders<CallSessionData>.Filter.Eq(c => c.Id, id) &
                        Builders<CallSessionData>.Filter.In(c => c.Status, currentStatuses);
            var result = await _callSessionsCollection.UpdateOneAsync(filter, update);
            if (!result.IsAcknowledged || result.MatchedCount == 0) return false;

            OnChanged?.Invoke(id);
            return true;
        }

        public async Task<(List<CallSessionData> items, List<(CallDirectionEnum direction, CallStatusEnum status, bool answered, long count, long seconds)> groups)> GetCallHistory(
            string? phoneNumberId, string? modemImei, CallDirectionEnum? direction, List<CallStatusEnum> statuses, bool? answered,
            string? searchPattern, DateTime? from, DateTime? to, int page, int pageSize)
        {
            var builder = Builders<CallSessionData>.Filter;
            var filter = builder.Empty;

            if (!string.IsNullOrEmpty(phoneNumberId)) filter &= builder.Eq(c => c.PhoneNumberId, phoneNumberId);
            if (!string.IsNullOrEmpty(modemImei)) filter &= builder.Eq(c => c.ModemIMEI, modemImei);
            if (direction.HasValue) filter &= builder.Eq(c => c.Direction, direction.Value);
            if (statuses.Count > 0) filter &= builder.In(c => c.Status, statuses);
            if (answered == true) filter &= builder.Ne(c => c.AnsweredTime, null);
            if (answered == false) filter &= builder.Eq(c => c.AnsweredTime, null);
            if (from.HasValue) filter &= builder.Gte(c => c.StartTime, from.Value);
            if (to.HasValue) filter &= builder.Lt(c => c.StartTime, to.Value);
            if (!string.IsNullOrEmpty(searchPattern))
            {
                var regex = new BsonRegularExpression(searchPattern, "i");
                filter &= builder.Or(builder.Regex(c => c.From, regex), builder.Regex(c => c.To, regex));
            }

            var items = await _callSessionsCollection.Find(filter)
                .Sort(Builders<CallSessionData>.Sort.Descending(c => c.StartTime).Descending(c => c.Id))
                .Skip((page - 1) * pageSize)
                .Limit(pageSize)
                .ToListAsync();

            var groupDocuments = await _callSessionsCollection.Aggregate()
                .Match(filter)
                .Group(new BsonDocument
                {
                    { "_id", new BsonDocument
                        {
                            { "direction", "$Direction" },
                            { "status", "$Status" },
                            { "answered", new BsonDocument("$gt", new BsonArray { "$AnsweredTime", BsonNull.Value }) }
                        }
                    },
                    { "count", new BsonDocument("$sum", 1) },
                    { "seconds", new BsonDocument("$sum", "$DurationSeconds") }
                })
                .ToListAsync();

            var groups = groupDocuments.Select(d => (
                (CallDirectionEnum)d["_id"]["direction"].ToInt32(),
                (CallStatusEnum)d["_id"]["status"].ToInt32(),
                d["_id"]["answered"].AsBoolean,
                d["count"].ToInt64(),
                d["seconds"].ToInt64()
            )).ToList();

            return (items, groups);
        }

        public async Task<List<CallSessionData>> GetAnsweredCallsSince(string phoneNumberId, List<CallDirectionEnum> directions, DateTime? since)
        {
            var builder = Builders<CallSessionData>.Filter;
            var filter = builder.Eq(c => c.PhoneNumberId, phoneNumberId) &
                        builder.In(c => c.Direction, directions) &
                        builder.Ne(c => c.AnsweredTime, null);
            if (since.HasValue) filter &= builder.Gte(c => c.AnsweredTime, since.Value);

            return await _callSessionsCollection.Find(filter)
                .Project<CallSessionData>(Builders<CallSessionData>.Projection.Include(c => c.Status).Include(c => c.AnsweredTime).Include(c => c.DurationSeconds))
                .ToListAsync();
        }

        public async Task<CallSessionData> GetCallSessionByStatusesAndModemImei(string imei, List<CallStatusEnum> statuses)
        {
            var filter = Builders<CallSessionData>.Filter.Eq(c => c.ModemIMEI, imei) &
                        Builders<CallSessionData>.Filter.In(c => c.Status, statuses);
            return await _callSessionsCollection.Find(filter).Sort(Builders<CallSessionData>.Sort.Descending(c => c.StartTime)).FirstOrDefaultAsync();
        }

        public async Task<bool> InsertCallSession(CallSessionData callSession)
        {
            try
            {
                await _callSessionsCollection.InsertOneAsync(callSession);
                OnChanged?.Invoke(callSession.Id);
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
            OnChanged?.Invoke(id);
            return result.IsAcknowledged && result.ModifiedCount > 0;
        }

        private async Task ResetCallStatusOnAppLaunch()
        {
            // Set all calls that were never dialed as failed
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.Queued), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.Failed));

            // Set all incoming calls as missedcalls
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.RingingIncoming), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.MissedCallIncoming));

            // Set all outgoing calls as no answer
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.RingingOutgoing), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.NoAnswerOutgoing));

            // Set all ongoing calls as completed
            await _callSessionsCollection.UpdateManyAsync(Builders<CallSessionData>.Filter.Eq(d => d.Status, CallStatusEnum.CallInProgress), Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.Unknown));
        }

        public async Task<bool> AddLogToCallSession(string id, string log)
        {
            var result = await _callSessionsCollection.UpdateOneAsync(c => c.Id == id, Builders<CallSessionData>.Update.Push(c => c.Logs, log));
            return result.IsAcknowledged;
        }

        public async Task<bool> SetFailedCallSessionStatus(string id, string? log)
        {
            var update = Builders<CallSessionData>.Update.Set(d => d.Status, CallStatusEnum.Failed).Set(d => d.EndTime, DateTime.UtcNow);
            if (!string.IsNullOrEmpty(log))
            {
                update = update.Push(d => d.Logs, log);
            }

            var result = await _callSessionsCollection.UpdateOneAsync(c => c.Id == id, update);
            OnChanged?.Invoke(id);
            return result.IsAcknowledged;
        }
    }
}
