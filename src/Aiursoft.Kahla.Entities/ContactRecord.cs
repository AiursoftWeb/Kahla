using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class ContactRecord
{
    [Key]
    public int Id { get; init; }

    [MaxLength(64)]
    public required string CreatorId { get; init; }

    [ForeignKey(nameof(CreatorId))]
    [NotNull]
    public User? Creator { get; init; }

    [MaxLength(64)]
    public required string TargetId { get; init; }

    [ForeignKey(nameof(TargetId))]
    [JsonIgnore]
    [NotNull]
    public User? Target { get; init; }

    public DateTime AddTime { get; init; } = DateTime.UtcNow;
}
