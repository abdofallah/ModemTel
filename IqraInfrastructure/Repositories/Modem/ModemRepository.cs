using IqraCore.Entities.Modem;
using MongoDB.Driver;

namespace IqraInfrastructure.Repositories.Modem
{
    public class ModemRepository
    {
        private readonly string CollectionName = "Modems";
        private readonly IMongoCollection<ModemData> _modemsCollection;

        public ModemRepository(string connectionString, string databaseName) 
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _modemsCollection = database.GetCollection<ModemData>(CollectionName);

            // Create unique index on IMEI
            var indexKeysDefinition = Builders<ModemData>.IndexKeys.Ascending(x => x.IMEI);
            var indexOptions = new CreateIndexOptions { Unique = true };
            var indexModel = new CreateIndexModel<ModemData>(indexKeysDefinition, indexOptions);
            _modemsCollection.Indexes.CreateOne(indexModel);
        }

        public async Task<bool> InsertModem(ModemData modem)
        {
            try
            {
                await _modemsCollection.InsertOneAsync(modem);
                return true;
            }
            catch (Exception ex)
            {
                // TODO LOG EXCEPTION
                return false;
            }
        }

        public Task<List<ModemData>> GetModems()
        {
            return _modemsCollection.Find(_ => true).ToListAsync();
        }

        public async Task<ModemData?> GetModemByIMEI(string imei)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            return await _modemsCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<ModemData?> GetModemByNumber(string countryCode, string number)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.AssignedNumber.CountryCode, countryCode) & Builders<ModemData>.Filter.Eq(b => b.AssignedNumber.Number, number);
            return await _modemsCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<bool> UpdateModemStatusOnline(string imei)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            var update = Builders<ModemData>.Update
                .Set(b => b.IsReady, true)
                .Set(b => b.LastSeenReady, DateTime.UtcNow);

            var result = await _modemsCollection.UpdateOneAsync(filter, update);
            return result.IsAcknowledged;
        }
        public async Task<bool> UpdateModemStatusOffline(string imei)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            var update = Builders<ModemData>.Update
                .Set(b => b.IsReady, false);

            var result = await _modemsCollection.UpdateOneAsync(filter, update);
            return result.IsAcknowledged;
        }

        public async Task<bool> UpdateModemByDefinition(string imei, UpdateDefinition<ModemData> updateDefinition)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            var result = await _modemsCollection.UpdateOneAsync(filter, updateDefinition);
            return result.IsAcknowledged;
        }

        public async Task<bool> UpdateModemStatusConnected(string imei)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            var update = Builders<ModemData>.Update
                .Set(b => b.IsConnected, true)
                .Set(b => b.LastSeenConnected, DateTime.UtcNow);

            var result = await _modemsCollection.UpdateOneAsync(filter, update);
            return result.IsAcknowledged;
        }

        public async Task<bool> UpdateModemStatusDisconnected(string imei)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            var update = Builders<ModemData>.Update
                .Set(b => b.IsConnected, false);

            var result = await _modemsCollection.UpdateOneAsync(filter, update);
            return result.IsAcknowledged;
        }  
    }
}
