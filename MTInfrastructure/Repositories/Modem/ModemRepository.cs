using MTCore.Entities.Modem;
using MTInfrastructure.Managers.Modem;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.Modem
{
    public class ModemRepository : INetworkModeStore
    {
        private readonly string CollectionName = "Modems";
        private readonly IMongoCollection<ModemData> _modemsCollection;

        public ModemRepository(string connectionString, string databaseName) 
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _modemsCollection = database.GetCollection<ModemData>(CollectionName);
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

        public async Task<ModemData?> GetModemByNumberId(string phoneNumberId)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.AssignedPhoneNumberId, phoneNumberId);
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

        public async Task<bool> IsSwitchEnabled(string imei)
        {
            return (await GetModemByIMEI(imei))?.Is2GSwitchEnabled == true;
        }

        public async Task<bool> SetSwitchEnabled(string imei, bool isEnabled)
        {
            var update = isEnabled
                ? Builders<ModemData>.Update.Set(b => b.Is2GSwitchEnabled, true)
                : Builders<ModemData>.Update.Unset(b => b.Is2GSwitchEnabled);
            return (await _modemsCollection.UpdateOneAsync(b => b.IMEI == imei, update)).MatchedCount == 1;
        }

        public async Task<string?> GetRestoreMode(string imei)
        {
            return (await GetModemByIMEI(imei))?.NetworkRestoreMode;
        }

        public async Task<bool> SetRestoreMode(string imei, string? mode)
        {
            var update = mode == null
                ? Builders<ModemData>.Update.Unset(b => b.NetworkRestoreMode)
                : Builders<ModemData>.Update.Set(b => b.NetworkRestoreMode, mode);
            return (await _modemsCollection.UpdateOneAsync(b => b.IMEI == imei, update)).MatchedCount == 1;
        }

        public async Task<List<string>> GetPendingRestores()
        {
            return (await _modemsCollection.Find(b => b.NetworkRestoreMode != null).ToListAsync()).Select(b => b.IMEI).ToList();
        }

        public async Task UpdateModemPhoneNumberId(string imei, string? phoneNumberId = null)
        {
            var filter = Builders<ModemData>.Filter.Eq(b => b.IMEI, imei);
            var update = Builders<ModemData>.Update
                .Set(b => b.AssignedPhoneNumberId, phoneNumberId);
            await _modemsCollection.UpdateOneAsync(filter, update);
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
