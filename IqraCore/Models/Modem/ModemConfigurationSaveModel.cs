namespace IqraCore.Models.Modem
{
    public class ModemConfigurationSaveModel
    {
        public string FriendlyName { get; set; }
        public bool IsEnabled { get; set; }
        public string? AssignedPhoneNumberId { get; set; }
    }
}
