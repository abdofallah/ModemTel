using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Mail;

namespace MTInfrastructure.Managers.App
{
    public class SmtpOptions
    {
        public bool Enabled { get; set; } = false;
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 587;
        public bool UseTls { get; set; } = true;
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
    }

    public class SmtpEmailService
    {
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(20);

        private readonly ILogger<SmtpEmailService> _logger;
        private readonly SmtpOptions _options;

        public SmtpEmailService(ILogger<SmtpEmailService> logger, SmtpOptions options)
        {
            _logger = logger;
            _options = options;
        }

        public bool IsAvailable => _options.Enabled && !string.IsNullOrWhiteSpace(_options.Host) && IsValidAddress(_options.From);

        public static bool IsValidAddress(string? address)
        {
            return !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address, out var parsed) && parsed.Address == address;
        }

        public async Task<bool> SendAsync(IEnumerable<string> recipients, string subject, string body)
        {
            if (!IsAvailable) return false;

            try
            {
                using var message = new MailMessage
                {
                    From = new MailAddress(_options.From),
                    Subject = subject.ReplaceLineEndings(" "),
                    Body = body
                };
                foreach (var recipient in recipients) message.Bcc.Add(recipient);

                using var client = new SmtpClient(_options.Host, _options.Port) { EnableSsl = _options.UseTls };
                if (!string.IsNullOrEmpty(_options.Username))
                {
                    client.Credentials = new NetworkCredential(_options.Username, _options.Password);
                }

                using var cts = new CancellationTokenSource(SendTimeout);
                await client.SendMailAsync(message, cts.Token);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not send the notification email: {ex.Message}");
                return false;
            }
        }
    }
}
