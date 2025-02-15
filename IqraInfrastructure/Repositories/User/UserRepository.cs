using IqraCore.Entities.User;
using MongoDB.Driver;

namespace IqraInfrastructure.Repositories.User
{
    public class UserRepository
    {
        private readonly string CollectionName = "Users";

        private readonly IMongoCollection<UserData> _usersCollection;

        public UserRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _usersCollection = database.GetCollection<UserData>(CollectionName);
        }

        public UserRepository(IMongoDatabase database)
        {
            _usersCollection = database.GetCollection<UserData>(CollectionName);
        }

        public async Task<bool> InsertUser(UserData user)
        {
            try
            {
                await _usersCollection.InsertOneAsync(user);
            }
            catch (Exception ex)
            {
                // TODO LOG EXCEPTION
                return false;
            }
            return true;
        }

        public Task<List<UserData>> GetUsers()
        {
            return _usersCollection.Find(_ => true).ToListAsync();
        }

        public async Task<UserData?> GetUserByEmail(string email)
        {
            var filter = Builders<UserData>.Filter.Eq(b => b.Email, email);
            return await _usersCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<bool> UpdateUserByDeinition(string email, UpdateDefinition<UserData> updateDefinition)
        {
            var filter = Builders<UserData>.Filter.Eq(b => b.Email, email);
            var result = await _usersCollection.UpdateOneAsync(filter, updateDefinition);
            return result.IsAcknowledged;
        }

        public async Task<bool> SetUserAsAdmin(string email)
        {
            var filter = Builders<UserData>.Filter.Eq(b => b.Email, email);
            var updateDefinition = Builders<UserData>.Update.Set(b => b.Permissions.IsAdmin, true);
            var result = await _usersCollection.UpdateOneAsync(filter, updateDefinition);
            return result.IsAcknowledged;
        }
    }
}
