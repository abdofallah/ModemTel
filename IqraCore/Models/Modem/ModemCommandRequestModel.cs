namespace IqraCore.Models.Modem
{
    public class ModemCommandRequestModel
    {
        public string Type { get; set; } = string.Empty; // "at" or "ussd"
        public string Command { get; set; } = string.Empty;
    }
}