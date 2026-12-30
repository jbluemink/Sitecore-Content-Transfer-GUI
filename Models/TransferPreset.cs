using System.Text.Json.Serialization;

namespace SitecoreContentTransfer.Models;

public class TransferPreset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("config")]
    public TransferConfig Config { get; set; } = new();

    /// <summary>The name shown in the preset list and read by screen readers.</summary>
    public override string ToString() => Name;
}
