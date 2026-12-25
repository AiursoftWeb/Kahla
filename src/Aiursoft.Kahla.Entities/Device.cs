using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class Device
{
    [Key]
    public long Id { get; init; }

    [MaxLength(200)]
    public required string Name { get; set; }

    [MaxLength(64)]
    public required string IpAddress { get; init; }

    [JsonIgnore]
    [MaxLength(64)]
    public required string OwnerId { get; init; }

    [JsonIgnore]
    [ForeignKey(nameof(OwnerId))]
    [NotNull]
    public User? Owner { get; init; }

    [JsonIgnore]
    [MaxLength(2048)]
    public required string PushEndpoint { get; set; }

    [JsonIgnore]
    [MaxLength(2048)]
    public required string PushP256Dh { get; set; }

    [JsonIgnore]
    [MaxLength(512)]
    public required string PushAuth { get; set; }

    public DateTime AddTime { get; init; } = DateTime.UtcNow;
}
