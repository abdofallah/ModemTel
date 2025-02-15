using System.ComponentModel.DataAnnotations;

namespace IqraCore.Models.App
{
    public class InstallModel
    {
        [Required]
        [MinLength(1)]
        public string FirstName { get; set; } = string.Empty;

        [Required]
        [MinLength(1)]
        public string LastName { get; set; } = string.Empty;

        [Required]
        [EmailAddress]
        public string Email { get; set; } = string.Empty;

        [Required]
        [MinLength(8)]
        public string Password { get; set; } = string.Empty;

        public bool ShareTelemetry { get; set; } = true;
    }
}
