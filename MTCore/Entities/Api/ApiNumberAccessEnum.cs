using System.Text.Json.Serialization;

namespace MTCore.Entities.Api
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ApiNumberAccessEnum
    {
        All,
        Selected
    }
}
