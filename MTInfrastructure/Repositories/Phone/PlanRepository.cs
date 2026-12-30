using MongoDB.Driver;
using MTCore.Entities.Phone.Plan;
using MTInfrastructure.Managers.Phone;

namespace MTInfrastructure.Repositories.Phone
{
    public class PlanRepository : IPlanStore
    {
        private readonly IMongoCollection<PlanData> _plansCollection;
        private readonly IMongoCollection<PlanLedgerEntry> _entriesCollection;

        public PlanRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _plansCollection = database.GetCollection<PlanData>("Plans");
            _entriesCollection = database.GetCollection<PlanLedgerEntry>("PlanHistory");
            CreateIndexes();
        }

        private async void CreateIndexes()
        {
            try
            {
                var keys = Builders<PlanLedgerEntry>.IndexKeys.Ascending(e => e.PhoneNumberId).Descending(e => e.At);
                await _entriesCollection.Indexes.CreateOneAsync(new CreateIndexModel<PlanLedgerEntry>(keys));
            }
            catch (Exception) { /* Ignore, queries still work without the index */ }
        }

        public async Task<List<PlanData>> GetPlans()
        {
            return await _plansCollection.Find(_ => true).ToListAsync();
        }

        public async Task<PlanData?> GetPlan(string phoneNumberId)
        {
            return await _plansCollection.Find(p => p.PhoneNumberId == phoneNumberId).FirstOrDefaultAsync();
        }

        public async Task SavePlan(PlanData plan)
        {
            await _plansCollection.ReplaceOneAsync(p => p.PhoneNumberId == plan.PhoneNumberId, plan, new ReplaceOptions { IsUpsert = true });
        }

        public async Task<bool> DeletePlan(string phoneNumberId)
        {
            var result = await _plansCollection.DeleteOneAsync(p => p.PhoneNumberId == phoneNumberId);
            return result.DeletedCount > 0;
        }

        public async Task AddEntries(List<PlanLedgerEntry> entries)
        {
            try
            {
                await _entriesCollection.InsertManyAsync(entries, new InsertManyOptions { IsOrdered = false });
            }
            catch (MongoBulkWriteException<PlanLedgerEntry> ex) when (ex.WriteConcernError == null && ex.WriteErrors.All(e => e.Category == ServerErrorCategory.DuplicateKey)) { /* Ignore, already stored */ }
        }

        public async Task<bool> HasEntry(string entryId)
        {
            return await _entriesCollection.Find(e => e.Id == entryId).AnyAsync();
        }

        public async Task<(List<PlanLedgerEntry> items, long total)> GetEntries(string phoneNumberId, List<PlanEntryTypeEnum> types, DateTime? from, DateTime? to, int page, int pageSize)
        {
            var builder = Builders<PlanLedgerEntry>.Filter;
            var filter = builder.Eq(e => e.PhoneNumberId, phoneNumberId);
            if (types.Count > 0) filter &= builder.In(e => e.Type, types);
            if (from.HasValue) filter &= builder.Gte(e => e.At, from.Value);
            if (to.HasValue) filter &= builder.Lt(e => e.At, to.Value);

            long total = await _entriesCollection.CountDocumentsAsync(filter);
            var items = await _entriesCollection.Find(filter)
                .Sort(Builders<PlanLedgerEntry>.Sort.Descending(e => e.At).Descending(e => e.Id))
                .Skip((page - 1) * pageSize)
                .Limit(pageSize)
                .ToListAsync();
            return (items, total);
        }
    }

    public class PlanNumbers : IPlanNumbers
    {
        private readonly PhoneNumberRepository _phoneNumberRepository;

        public PlanNumbers(PhoneNumberRepository phoneNumberRepository)
        {
            _phoneNumberRepository = phoneNumberRepository;
        }

        public async Task<PlanNumber?> GetNumber(string phoneNumberId)
        {
            var number = await _phoneNumberRepository.GetPhoneNumberById(phoneNumberId);
            return number == null ? null : Map(number);
        }

        public async Task<List<PlanNumber>> GetNumbers()
        {
            return (await _phoneNumberRepository.GetPhoneNumbers()).Select(Map).ToList();
        }

        private static PlanNumber Map(MTCore.Entities.PhoneNumber.PhoneNumberData number)
        {
            return new PlanNumber(number.Id, number.FriendlyName, Plans.PlanDestination.GetHomeCountry(number.CountryCode), string.IsNullOrWhiteSpace(number.ModemIMEI) ? null : number.ModemIMEI);
        }
    }
}
