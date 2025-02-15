using IqraCore.Entities.User;
using IqraCore.Models.App.Authentication;
using IqraInfrastructure.Repositories.User;
using System.Security.Cryptography;
using System.Text;

namespace IqraInfrastructure.Managers.User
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
                PasswordSHA = HashPassword(model.Password)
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

        public bool ValidatePassword(UserData user, string password)
        {
            string hashedPassword = HashPassword(password);
            return user.PasswordSHA == hashedPassword;
        }

        public string HashPassword(string password)
        {
            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] hashedBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password));
                return Convert.ToBase64String(hashedBytes);
            }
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
