using System.ComponentModel.DataAnnotations;

namespace Aiursoft.Kahla.SDK.Models.AddressModels;

public class UpdateChatPreferencesRequest
{
    [MaxLength(200)]
    public string? Bio { get; set; }

    [StringLength(150)]
    public string? AvatarRelativePath { get; set; }

    public int? ThemeId { get; set; }
    public bool? AllowHardInvitation { get; set; }
    public bool? AllowSearchByName { get; set; }
    public bool? EnableEmailNotification { get; set; }
    public bool? EnableEnterToSendMessage { get; set; }
    public bool? EnableHideMyOnlineStatus { get; set; }
}

public class CreateGroupThreadRequest
{
    [Required]
    [StringLength(128, MinimumLength = 1)]
    public required string Name { get; set; }

    public bool AllowDirectJoinWithoutInvitation { get; set; }
    public bool AllowSearchByName { get; set; }
    public bool AllowMemberSoftInvitation { get; set; }
    public bool AllowMembersSendMessages { get; set; } = true;
    public bool AllowMembersEnlistAllMembers { get; set; } = true;
}

public class UpdateThreadRequest
{
    [StringLength(128, MinimumLength = 1)]
    public string? Name { get; set; }

    [StringLength(256)]
    public string? IconFilePath { get; set; }

    public bool? AllowDirectJoinWithoutInvitation { get; set; }
    public bool? AllowSearchByName { get; set; }
    public bool? AllowMemberSoftInvitation { get; set; }
    public bool? AllowMembersSendMessages { get; set; }
    public bool? AllowMembersEnlistAllMembers { get; set; }
}

public class UpdateMyThreadStateRequest
{
    public bool? Muted { get; set; }
    public bool? Pinned { get; set; }

    [Range(0, int.MaxValue)]
    public int? ReadMessageIndex { get; set; }
}

public class PromoteMemberRequest
{
    public UserThreadRole Role { get; set; }
}

public class CreateSoftInviteRequest
{
    [Required]
    [StringLength(64, MinimumLength = 1)]
    public required string InvitedUserId { get; set; }
}

public class SoftInviteTokenRequest
{
    [Required]
    [StringLength(4096, MinimumLength = 1)]
    public required string Token { get; set; }
}

public class RegisterDeviceRequest
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public required string Name { get; set; }

    [Required]
    [StringLength(2048, MinimumLength = 1)]
    public required string PushEndpoint { get; set; }

    [Required]
    [StringLength(2048, MinimumLength = 1)]
    public required string PushP256Dh { get; set; }

    [Required]
    [StringLength(512, MinimumLength = 1)]
    public required string PushAuth { get; set; }
}

public class CreateReportRequest
{
    [Required]
    [StringLength(64, MinimumLength = 1)]
    public required string TargetUserId { get; set; }

    public int? TargetThreadId { get; set; }

    [Range(0, int.MaxValue)]
    public int? TargetMessageOffset { get; set; }

    [StringLength(512)]
    public string? TargetAttachmentPath { get; set; }

    [Required]
    [StringLength(500, MinimumLength = 3)]
    public required string Reason { get; set; }
}

public class AcceptLegalTermsRequest
{
    [Required]
    [StringLength(32, MinimumLength = 1)]
    public required string Version { get; set; }

    public bool ConfirmedAge18AndTerms { get; set; }
}
