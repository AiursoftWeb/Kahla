using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Aiursoft.Kahla.SDK;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class ChatThread
{
    [Key]
    public int Id { get; init; }

    [MaxLength(128)]
    public string Name { get; set; } = KahlaConsts.DefaultThreadName;

    [MaxLength(256)]
    public string IconFilePath { get; set; } = KahlaConsts.DefaultAvatarPath;

    public bool IsDirectMessage { get; init; }

    /// <summary>
    /// Canonical sorted "userIdA:userIdB" key enforcing uniqueness for 1-on-1 direct message threads.
    /// Null for group threads.
    /// </summary>
    [MaxLength(160)]
    public string? DirectMessageKey { get; init; }

    [MaxLength(64)]
    public string? OwnerUserId { get; set; }

    [ForeignKey(nameof(OwnerUserId))]
    public User? OwnerUser { get; init; }

    public bool AllowDirectJoinWithoutInvitation { get; set; }

    public bool AllowSearchByName { get; set; }

    public bool AllowMemberSoftInvitation { get; set; }

    public bool AllowMembersSendMessages { get; set; } = true;

    public bool AllowMembersEnlistAllMembers { get; set; } = true;

    public DateTime CreateTime { get; init; } = DateTime.UtcNow;

    public int TotalMessageCount { get; set; }

    [MaxLength(128)]
    public string? LastMessagePreview { get; set; }

    public DateTime? LastMessageTime { get; set; }

    [MaxLength(64)]
    public string? LastMessageSenderId { get; set; }

    [InverseProperty(nameof(UserThreadRelation.Thread))]
    public ICollection<UserThreadRelation> Members { get; init; } = new List<UserThreadRelation>();
}
