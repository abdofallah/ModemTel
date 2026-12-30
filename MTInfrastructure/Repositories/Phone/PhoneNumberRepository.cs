using MTCore.Entities.PhoneNumber;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.Phone
{
    public class PhoneNumberRepository
    {
        private readonly string CollectionName = "PhoneNumbers";
        private readonly IMongoCollection<PhoneNumberData> _phoneNumbersCollection;

        public PhoneNumberRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _phoneNumbersCollection = database.GetCollection<PhoneNumberData>(CollectionName);

            // Create compound index on country code and number for uniqueness
            var indexKeysDefinition = Builders<PhoneNumberData>.IndexKeys
                .Ascending(x => x.CountryCode)
                .Ascending(x => x.Number);
            var indexOptions = new CreateIndexOptions { Unique = true };
            var indexModel = new CreateIndexModel<PhoneNumberData>(indexKeysDefinition, indexOptions);
            _phoneNumbersCollection.Indexes.CreateOne(indexModel);
        }

        public async Task<List<PhoneNumberData>> GetPhoneNumbers(string? userId = null)
        {
            if (string.IsNullOrEmpty(userId))
            {
                return await _phoneNumbersCollection.Find(_ => true).ToListAsync();
            }
            else
            {
                return await _phoneNumbersCollection.Find(p => p.UserId == userId).ToListAsync();
            }
        }

        public async Task<PhoneNumberData> GetPhoneNumberById(string id)
        {
            if (!ObjectId.TryParse(id, out _)) return null!;
            return await _phoneNumbersCollection.Find(p => p.Id == id).FirstOrDefaultAsync();
        }

        public async Task<PhoneNumberData> GetPhoneNumberByNumber(string countryCode, string number)
        {
            var filter = Builders<PhoneNumberData>.Filter.And(
                Builders<PhoneNumberData>.Filter.Eq(p => p.CountryCode, countryCode),
                Builders<PhoneNumberData>.Filter.Eq(p => p.Number, number)
            );
            return await _phoneNumbersCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<PhoneNumberData> GetPhoneNumberByModemIMEI(string imei)
        {
            return await _phoneNumbersCollection.Find(p => p.ModemIMEI == imei).FirstOrDefaultAsync();
        }

        public async Task<bool> InsertPhoneNumber(PhoneNumberData phoneNumber)
        {
            try
            {
                await _phoneNumbersCollection.InsertOneAsync(phoneNumber);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<bool> UpdatePhoneNumber(string id, UpdateDefinition<PhoneNumberData> update)
        {
            var result = await _phoneNumbersCollection.UpdateOneAsync(p => p.Id == id, update);
            return result.IsAcknowledged && result.ModifiedCount > 0;
        }

        public async Task<bool> DeleteUnassignedPhoneNumber(string id)
        {
            var result = await _phoneNumbersCollection.DeleteOneAsync(p => p.Id == id && (p.ModemIMEI == null || p.ModemIMEI == ""));
            return result.IsAcknowledged && result.DeletedCount > 0;
        }

        public async Task<PhoneNumberData> GetPhoneNumberByCountryCodeAndNumber(string userId, string countryCode, string number)
        {
            var filter = Builders<PhoneNumberData>.Filter.And(
                Builders<PhoneNumberData>.Filter.Eq(p => p.UserId, userId),
                Builders<PhoneNumberData>.Filter.Eq(p => p.CountryCode, countryCode),
                Builders<PhoneNumberData>.Filter.Eq(p => p.Number, number)
            );
            return await _phoneNumbersCollection.Find(filter).FirstOrDefaultAsync();
        }
    }
}
