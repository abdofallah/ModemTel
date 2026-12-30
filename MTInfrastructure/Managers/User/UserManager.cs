using MTCore.Entities.Helpers;
using MTCore.Entities.User;
using MTCore.Models.App.Authentication;
using MTInfrastructure.Repositories.User;
using MongoDB.Driver;
using MTInfrastructure.Helpers;

namespace MTInfrastructure.Managers.User
{
    public class UserManager
    {
        private readonly UserSessionRepository _userSessionDatabase;
        private readonly UserRepository _userDatabase;

        private readonly int _sessionDurationHours = 24;

        public UserManager(UserSessionRepository userSessionRepository, UserRepository userRepository)
        {
            _userDatabase = userRepository;
            _userSessionDatabase = userSessionRepository;
        }

        public async Task<UserData?> GetUserByEmail(string email)
        {
            return await _userDatabase.GetUserByEmail(email);
        }

        public async Task<UserData?> RegisterUser(RegisterModel model)
        {
            UserData newUser = new UserData
            {
                Email = model.Email,
                FirstName = model.FirstName,
                LastName = model.LastName,
                PasswordSHA = PasswordHasher.Hash(model.Password)
            };

            bool insertResult = await _userDatabase.InsertUser(newUser);
            if (!insertResult) return null;

            return newUser;
        }

        public async Task<UserSession?> CreateUserSession(string userEmail)
        {
            string sessionId = Guid.NewGuid().ToString();
            string authKey = GenerateSessionAuthKey();

            UserSession userSession = new UserSession
            {
                Id = sessionId,
                Token = authKey
            };

            if (!(await _userSessionDatabase.CreateSession(userEmail, userSession.Id, userSession.Token, _sessionDurationHours)))
            {
                return null;
            }

            return userSession;
        }

        public async Task<bool> ValidateSession(string userEmail, string sessionId, string authKey)
        {
            return await _userSessionDatabase.ValidateSession(userEmail, sessionId, authKey);
        }

        public async Task<FunctionReturnResult<UserData>> ValidateDashboardSession(string? userEmail, string? sessionId, string? authKey)
        {
            var result = new FunctionReturnResult<UserData>();

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "Session:1";
                result.Message = "Please sign in";
                return result;
            }

            if (!await ValidateSession(userEmail, sessionId, authKey))
            {
                result.Code = "Session:2";
                result.Message = "Your session has expired. Please sign in again";
                return result;
            }

            UserData? user = await GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "Session:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "Session:4";
                result.Message = "User is not an admin";
                return result;
            }

            result.Success = true;
            result.Data = user;
            return result;
        }

        public async Task EndSession(string? userEmail, string? sessionId, string? authKey)
        {
            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail)) return;

            if (await ValidateSession(userEmail, sessionId, authKey))
            {
                await _userSessionDatabase.RemoveSession(userEmail, sessionId);
            }
        }

        public async Task<UserData?> SignIn(string email, string password)
        {
            UserData? user = await GetUserByEmail(email);
            if (user == null)
            {
                PasswordHasher.Hash(password);
                return null;
            }

            if (!PasswordHasher.Verify(user.PasswordSHA, password)) return null;

            if (PasswordHasher.NeedsUpgrade(user.PasswordSHA))
            {
                user.PasswordSHA = PasswordHasher.Hash(password);
                await _userDatabase.UpdateUserByDeinition(user.Email, Builders<UserData>.Update.Set(u => u.PasswordSHA, user.PasswordSHA));
            }

            return user;
        }

        public string GenerateSessionAuthKey()
        {
            return Guid.NewGuid().ToString();
        }

        public async Task<bool> SetUserAsAdmin(string email)
        {
            return await _userDatabase.SetUserAsAdmin(email);
        }
    }
}
