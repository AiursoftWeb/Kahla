using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class ThreadBan
{
    [Key]
    public int Id { get; init; }

    public required int ThreadId { get; init; }

    [JsonIgnore]
    [ForeignKey(nameof(ThreadId))]
    [NotNull]
    public ChatThread? Thread { get; init; }

    [MaxLength(64)]
    public required string UserId { get; init; }

    [JsonIgnore]
    [ForeignKey(nameof(UserId))]
    [NotNull]
    public User? User { get; init; }

    /// <summary>
    /// Moderator or group admin who kicked/banned the user; null when system-enforced.
    /// </summary>
    [MaxLength(64)]
    public string? BannedByUserId { get; init; }

    public DateTime BanTime { get; init; } = DateTime.UtcNow;
}
