using MTInfrastructure.Helpers;
using System.Security.Cryptography;
using System.Text;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyLogin
    {
        private static readonly SemaphoreSlim SlowChecks = new SemaphoreSlim(2, 2);

        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
        private readonly string? _username;
        private readonly string? _passwordHash;
        private byte[]? _accepted = null;

        public ProxyLogin(string? username, string? passwordHash)
        {
            _username = string.IsNullOrEmpty(username) ? null : username;
            _passwordHash = passwordHash;
        }

        public bool IsRequired => _username != null;

        public async Task<bool> Verify(string username, string password, CancellationToken cancellationToken)
        {
            if (_username == null) return true;
            if (string.IsNullOrEmpty(_passwordHash)) return false;

            byte[] attempt = Digest($"{username.Length}:{username}{password}");
            byte[]? accepted = Volatile.Read(ref _accepted);
            if (accepted != null && CryptographicOperations.FixedTimeEquals(accepted, attempt)) return true;

            await SlowChecks.WaitAsync(cancellationToken);
            try
            {
                bool isPasswordRight = await Task.Run(() => PasswordHasher.Verify(_passwordHash, password), cancellationToken);
                bool isUsernameRight = CryptographicOperations.FixedTimeEquals(Digest(_username), Digest(username));
                if (!isPasswordRight || !isUsernameRight) return false;

                Volatile.Write(ref _accepted, attempt);
                return true;
            }
            finally
            {
                SlowChecks.Release();
            }
        }

        private byte[] Digest(string text)
        {
            return HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text));
        }
    }
}
