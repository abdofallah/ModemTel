using MongoDB.Bson;
using MongoDB.Driver;
using MTCore.Entities.Phone.Call;
using MTCore.Models.Phone.Call;

namespace MTInfrastructure.Repositories.Phone
{
    public class RecordingFilter
    {
        public IReadOnlyCollection<string>? AllowedNumberIds { get; init; }
        public string? PhoneNumberId { get; init; }
        public string? ModemIMEI { get; init; }
        public string? CallId { get; init; }
        public CallDirectionEnum? Direction { get; init; }
        public string? SearchPattern { get; init; }
        public DateTime? From { get; init; }
        public DateTime? To { get; init; }
    }

    public interface IRecordingStore
    {
        Task Insert(RecordingData recording);
        Task Update(RecordingData recording);
        Task<RecordingData?> Get(string id);
        Task<List<RecordingData>> GetByCalls(IReadOnlyCollection<string> callIds);
        Task<List<RecordingData>> GetOpen();
        Task<List<RecordingData>> GetEndedBefore(DateTime date);
        Task<List<RecordingData>> GetPage(RecordingFilter filter, int page, int pageSize);
        Task<RecordingTotalsModel> GetTotals(RecordingFilter filter);
    }

    public class RecordingRepository : IRecordingStore
    {
        private readonly string CollectionName = "Recordings";
        private readonly IMongoCollection<RecordingData> _recordingsCollection;

        public RecordingRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _recordingsCollection = database.GetCollection<RecordingData>(CollectionName);
        }

        public Task Insert(RecordingData recording)
        {
            return _recordingsCollection.InsertOneAsync(recording);
        }

        public Task Update(RecordingData recording)
        {
            return _recordingsCollection.ReplaceOneAsync(r => r.Id == recording.Id, recording);
        }

        public async Task<RecordingData?> Get(string id)
        {
            if (!ObjectId.TryParse(id, out _)) return null;
            return await _recordingsCollection.Find(r => r.Id == id).FirstOrDefaultAsync();
        }

        public Task<List<RecordingData>> GetByCalls(IReadOnlyCollection<string> callIds)
        {
            return _recordingsCollection.Find(Builders<RecordingData>.Filter.In(r => r.CallId, callIds)).ToListAsync();
        }

        public Task<List<RecordingData>> GetOpen()
        {
            return _recordingsCollection.Find(r => r.Status == RecordingStatusEnum.Recording).ToListAsync();
        }

        public Task<List<RecordingData>> GetEndedBefore(DateTime date)
        {
            var filter = Builders<RecordingData>.Filter.In(r => r.Status, new[] { RecordingStatusEnum.Ready, RecordingStatusEnum.Failed })
                & Builders<RecordingData>.Filter.Lt(r => r.EndedAt, date);
            return _recordingsCollection.Find(filter).ToListAsync();
        }

        public Task<List<RecordingData>> GetPage(RecordingFilter filter, int page, int pageSize)
        {
            return _recordingsCollection.Find(CreateFilter(filter))
                .Sort(Builders<RecordingData>.Sort.Descending(r => r.StartedAt).Descending(r => r.Id))
                .Skip((page - 1) * pageSize)
                .Limit(pageSize)
                .ToListAsync();
        }

        public async Task<RecordingTotalsModel> GetTotals(RecordingFilter filter)
        {
            var totals = await _recordingsCollection.Aggregate()
                .Match(CreateFilter(filter))
                .Group(r => 1, g => new RecordingTotalsModel { Count = g.LongCount(), DurationSeconds = g.Sum(r => (long)r.DurationSeconds), SizeBytes = g.Sum(r => r.SizeBytes) })
                .FirstOrDefaultAsync();
            return totals ?? new RecordingTotalsModel();
        }

        public static FilterDefinition<RecordingData> CreateFilter(RecordingFilter request)
        {
            var builder = Builders<RecordingData>.Filter;
            var filter = builder.Ne(r => r.Status, RecordingStatusEnum.Deleted);

            if (request.AllowedNumberIds != null) filter &= builder.In(r => r.PhoneNumberId, request.AllowedNumberIds);
            if (!string.IsNullOrEmpty(request.PhoneNumberId)) filter &= builder.Eq(r => r.PhoneNumberId, request.PhoneNumberId);
            if (!string.IsNullOrEmpty(request.ModemIMEI)) filter &= builder.Eq(r => r.ModemIMEI, request.ModemIMEI);
            if (!string.IsNullOrEmpty(request.CallId)) filter &= builder.Eq(r => r.CallId, request.CallId);
            if (request.Direction.HasValue) filter &= builder.Eq(r => r.Direction, request.Direction.Value);
            if (!string.IsNullOrEmpty(request.SearchPattern)) filter &= builder.Regex(r => r.RemoteNumber, new BsonRegularExpression(request.SearchPattern, "i"));
            if (request.From.HasValue) filter &= builder.Gte(r => r.StartedAt, request.From.Value);
            if (request.To.HasValue) filter &= builder.Lt(r => r.StartedAt, request.To.Value);
            return filter;
        }
    }
}
