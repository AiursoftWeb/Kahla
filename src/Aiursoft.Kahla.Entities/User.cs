using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Identity;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class User : IdentityUser
{
    public const string DefaultAvatarPath = "avatar/default-avatar.jpg";
    public const string CurrentLegalTermsVersion = "2026-12-30-v1";

    [MaxLength(30)]
    [MinLength(2)]
    public required string DisplayName { get; set; }

    [MaxLength(150)] [MinLength(2)] public string AvatarRelativePath { get; set; } = DefaultAvatarPath;

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    [MaxLength(200)]
    public string? Bio { get; set; }

    public int ThemeId { get; set; }

    public bool AllowHardInvitation { get; set; } = true;

    public bool AllowSearchByName { get; set; } = true;

    public bool EnableEmailNotification { get; set; } = true;

    public bool EnableEnterToSendMessage { get; set; } = true;

    public bool EnableHideMyOnlineStatus { get; set; }

    public bool IsBanned { get; set; }

    [MaxLength(500)]
    public string? BanReason { get; set; }

    public DateTime? BannedUntilUtc { get; set; }

    public DateTime? AcceptedLegalTermsAtUtc { get; set; }

    [MaxLength(32)]
    public string? AcceptedLegalTermsVersion { get; set; }

    public bool IsCurrentlyBanned(DateTime utcNow) =>
        IsBanned && (!BannedUntilUtc.HasValue || BannedUntilUtc.Value > utcNow);

    [JsonIgnore]
    [InverseProperty(nameof(UserThreadRelation.User))]
    public IEnumerable<UserThreadRelation> ThreadsRelations { get; init; } = new List<UserThreadRelation>();

    [JsonIgnore]
    [InverseProperty(nameof(ContactRecord.Creator))]
    public IEnumerable<ContactRecord> KnownContacts { get; init; } = new List<ContactRecord>();

    [JsonIgnore]
    [InverseProperty(nameof(ContactRecord.Target))]
    public IEnumerable<ContactRecord> OfKnownContacts { get; init; } = new List<ContactRecord>();

    [JsonIgnore]
    [InverseProperty(nameof(BlockRecord.Creator))]
    public IEnumerable<BlockRecord> BlockList { get; init; } = new List<BlockRecord>();

    [JsonIgnore]
    [InverseProperty(nameof(BlockRecord.Target))]
    public IEnumerable<BlockRecord> BlockedBy { get; init; } = new List<BlockRecord>();

    [JsonIgnore]
    [InverseProperty(nameof(Report.Trigger))]
    public IEnumerable<Report> Reported { get; init; } = new List<Report>();

    [JsonIgnore]
    [InverseProperty(nameof(Report.Target))]
    public IEnumerable<Report> ByReported { get; init; } = new List<Report>();

    [JsonIgnore]
    [InverseProperty(nameof(Device.Owner))]
    public IEnumerable<Device> Devices { get; init; } = new List<Device>();
}
