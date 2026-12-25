using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Aiursoft.Kahla.SDK.Models;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class UserThreadRelation
{
    [Key]
    public int Id { get; init; }

    public DateTime JoinTime { get; init; } = DateTime.UtcNow;

    public UserThreadRole UserThreadRole { get; set; } = UserThreadRole.Member;

    public bool Muted { get; set; }

    public bool Banned { get; set; }

    public bool Pinned { get; set; }

    public int ReadMessageIndex { get; set; }

    [MaxLength(64)]
    public required string UserId { get; init; }

    [ForeignKey(nameof(UserId))]
    [NotNull]
    public User? User { get; init; }

    public required int ThreadId { get; init; }

    [JsonIgnore]
    [ForeignKey(nameof(ThreadId))]
    [NotNull]
    public ChatThread? Thread { get; init; }
}
