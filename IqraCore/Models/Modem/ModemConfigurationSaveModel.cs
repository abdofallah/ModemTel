namespace IqraCore.Models.Modem
{
    public class ModemConfigurationSaveModel
    {
        public string FriendlyName { get; set; }
        public bool IsEnabled { get; set; }
        public ModemConfigurationSaveAssignedNumberModel AssignedNumber { get; set; }
    }

    public class ModemConfigurationSaveAssignedNumberModel
    {
        public string CountryCode { get; set; }
        public string Number { get; set; }
    }
}
