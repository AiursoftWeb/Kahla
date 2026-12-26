using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.Kahla.SDK.Models.ViewModels;

public class StorageUploadTokenResponse : AiurResponse
{
    public required string UploadUrl { get; init; }
    public required string Subfolder { get; init; }
    public bool IsVault { get; init; }
    public int MaxSizeInMb { get; init; }
    public DateTime ExpireTime { get; init; }
}

public class SignedAttachmentUrl
{
    public required string Path { get; init; }
    public required string Url { get; init; }
    public bool Expired { get; init; }
}

public class SignChatDownloadsResponse : AiurResponse
{
    public int ThreadId { get; init; }
    public DateTime ExpireTime { get; init; }
    public List<SignedAttachmentUrl> Items { get; init; } = [];
}

public class CopyChatAttachmentResponse : AiurResponse
{
    public int TargetThreadId { get; init; }
    public required string Path { get; init; }
}
