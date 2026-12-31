using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Imprelia;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
    public static T Clone<T>(T value) => Read<T>(Write(value));
}

public static class AppPaths
{
    public const string PipeName = "Imprelia.Admin";
    public const string ServiceName = "Imprelia";

    /// <summary>Dossier de donnees du moteur. IMPRELIA_DATA permet un moteur de test isole.</summary>
    public static string Data => Environment.GetEnvironmentVariable("IMPRELIA_DATA") is { Length: > 0 } d
        ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Imprelia");

    public static string Pipe => Environment.GetEnvironmentVariable("IMPRELIA_PIPE") is { Length: > 0 } p ? p : PipeName;
}
