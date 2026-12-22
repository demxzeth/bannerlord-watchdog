using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace Bannerlord.Watchdog.Shared.Utils;

public static class JsonHelper
{
    private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.None,
        Converters = { new StringEnumConverter() }
    };

    private static readonly JsonSerializerSettings IndentedSettings = new JsonSerializerSettings
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.Indented,
        Converters = { new StringEnumConverter() }
    };

    public static string Serialize<T>(T value, bool indented = false)
    {
        return JsonConvert.SerializeObject(value, indented ? IndentedSettings : Settings);
    }

    public static T? Deserialize<T>(string json)
    {
        if (string.IsNullOrEmpty(json)) return default;
        return JsonConvert.DeserializeObject<T>(json, Settings);
    }
}
