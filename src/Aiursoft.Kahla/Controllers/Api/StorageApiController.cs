using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.Kahla.Controllers.Api;

/// <summary>
/// Issues scoped upload/download grants and vault-to-vault attachment copies.
/// All thread-scoped permission checks run through <see cref="ThreadMemberCacheService"/> for
/// a zero-SQL hot path consistent with message sending and download signing.
/// </summary>
[Authorize]
[LimitPerMin(180)]
[Route("api/storage")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public partial class StorageApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    StorageService storageService,
    UserUploadQuotaService uploadQuota,
    ThreadMemberCacheService memberCache,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    [GeneratedRegex(@"^(?:[0-9a-fA-F]{32}_)+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingGuidPrefixRegex();

    private const int AvatarMaxSizeInMb = 5;
    private const int ThreadIconMaxSizeInMb = 5;
    private const int ChatImageMaxSizeInMb = 20;
    private const int ChatAudioMaxSizeInMb = 20;
    private const int ChatVideoMaxSizeInMb = 20;
    private const int ChatFileMaxSizeInMb = 20;

    private const string AvatarAllowedExtensions = "jpg jpeg png webp";
    private const string ChatImageAllowedExtensions = "jpg jpeg png gif webp bmp";
    private const string ChatAudioAllowedExtensions = "mp3 ogg wav webm m4a";
    private const string ChatVideoAllowedExtensions = "mp4 webm mov";

    [HttpPost("avatar/upload-token")]
    public IActionResult GetAvatarUploadToken()
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (!uploadQuota.CanStartUpload(currentUserId))
        {
            return this.Protocol(Code.TooManyRequests, "Daily upload quota exceeded. Please try again later.");
        }

        var subfolder = $"avatar/{currentUserId}";
        var uploadUrl = storageService.GetUploadUrl(
            subfolder,
            isVault: false,
            maxSizeInMb: AvatarMaxSizeInMb,
            allowedExtensions: AvatarAllowedExtensions);

        return this.Protocol(new StorageUploadTokenResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully generated avatar upload grant.",
            UploadUrl = uploadUrl,
            Subfolder = subfolder,
            IsVault = false,
            MaxSizeInMb = AvatarMaxSizeInMb,
            ExpireTime = DateTime.UtcNow.AddMinutes(15)
        });
    }

    [HttpPost("threads/{threadId:int}/icon-upload-token")]
    public async Task<IActionResult> GetThreadIconUploadToken([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext, HttpContext.RequestAborted);
        if (snapshot == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (snapshot.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Direct message threads do not have a custom icon.");
        }

        if (!snapshot.MembersByUserId.TryGetValue(currentUserId, out var member) ||
            (member.Role != UserThreadRole.Admin && snapshot.OwnerUserId != currentUserId))
        {
            return this.Protocol(Code.Unauthorized, "Only thread administrators can upload a thread icon.");
        }

        if (!uploadQuota.CanStartUpload(currentUserId))
        {
            return this.Protocol(Code.TooManyRequests, "Daily upload quota exceeded. Please try again later.");
        }

        var subfolder = $"thread-icons/{threadId}";
        var uploadUrl = storageService.GetUploadUrl(
            subfolder,
            isVault: false,
            maxSizeInMb: ThreadIconMaxSizeInMb,
            allowedExtensions: AvatarAllowedExtensions);

        return this.Protocol(new StorageUploadTokenResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully generated thread icon upload grant.",
            UploadUrl = uploadUrl,
            Subfolder = subfolder,
            IsVault = false,
            MaxSizeInMb = ThreadIconMaxSizeInMb,
            ExpireTime = DateTime.UtcNow.AddMinutes(15)
        });
    }

    [HttpPost("threads/{threadId:int}/upload-token")]
    public async Task<IActionResult> GetChatAttachmentUploadToken(
        [FromRoute] int threadId,
        [FromQuery] string? kind = null)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var denied = await AuthorizeThreadAttachmentWriteAsync(
            threadId,
            currentUserId,
            threadLabel: "this thread",
            nonAdminMessage: "Only thread administrators can upload attachments in this thread.",
            blockedMessage: "Cannot upload attachments to a blocked user.");
        if (denied != null)
        {
            return denied;
        }

        int maxSizeInMb;
        string? allowedExtensions;
        switch (kind?.Trim().ToLowerInvariant())
        {
            case null or "" or "file":
                maxSizeInMb = ChatFileMaxSizeInMb;
                allowedExtensions = null;
                break;
            case "image":
                maxSizeInMb = ChatImageMaxSizeInMb;
                allowedExtensions = ChatImageAllowedExtensions;
                break;
            case "audio" or "voice":
                maxSizeInMb = ChatAudioMaxSizeInMb;
                allowedExtensions = ChatAudioAllowedExtensions;
                break;
            case "video":
                maxSizeInMb = ChatVideoMaxSizeInMb;
                allowedExtensions = ChatVideoAllowedExtensions;
                break;
            default:
                return this.Protocol(Code.InvalidInput, $"Unsupported attachment kind '{kind}'.");
        }

        if (!uploadQuota.CanStartUpload(currentUserId))
        {
            return this.Protocol(Code.TooManyRequests, "Daily upload quota exceeded. Please try again later.");
        }

        var configuredMax = await globalSettingsService.GetIntSettingAsync(SettingsMap.MaxChatAttachmentSizeMb);
        var effectiveCap = configuredMax > 0 ? Math.Clamp(configuredMax, 1, 500) : ChatFileMaxSizeInMb;
        maxSizeInMb = Math.Min(maxSizeInMb, effectiveCap);

        var subfolder = $"chat/{threadId}/{DateTime.UtcNow:yyyy/MM/dd}";
        var uploadUrl = storageService.GetUploadUrl(
            subfolder,
            isVault: true,
            maxSizeInMb: maxSizeInMb,
            allowedExtensions: allowedExtensions);

        return this.Protocol(new StorageUploadTokenResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully generated private chat attachment upload grant.",
            UploadUrl = uploadUrl,
            Subfolder = subfolder,
            IsVault = true,
            MaxSizeInMb = maxSizeInMb,
            ExpireTime = DateTime.UtcNow.AddMinutes(15)
        });
    }

    [HttpPost("threads/{threadId:int}/sign-download")]
    public async Task<IActionResult> SignChatDownloads(
        [FromRoute] int threadId,
        [FromBody] SignChatDownloadsRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext, HttpContext.RequestAborted);
        if (snapshot == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (!snapshot.MembersByUserId.ContainsKey(currentUserId))
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        var requiredPrefix = $"chat/{threadId}/";
        var items = new List<SignedAttachmentUrl>(request.Paths.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawPath in request.Paths)
        {
            var normalized = ChatStorageCleanupService.NormalizeScopedLogicalPath(rawPath);
            if (normalized == null)
            {
                return this.Protocol(Code.InvalidInput, "Attachment path contains invalid segments.");
            }

            if (!normalized.StartsWith(requiredPrefix, StringComparison.Ordinal))
            {
                return this.Protocol(Code.Unauthorized, "Attachment path does not belong to this thread.");
            }

            if (!seen.Add(normalized))
            {
                continue;
            }

            var physicalPath = storageService.GetFilePhysicalPath(normalized, isVault: true);
            if (!System.IO.File.Exists(physicalPath))
            {
                items.Add(new SignedAttachmentUrl
                {
                    Path = normalized,
                    Url = string.Empty,
                    Expired = true
                });
                continue;
            }

            var signedUrl = storageService.RelativePathToInternetUrl(normalized, HttpContext, isVault: true);
            if (string.IsNullOrEmpty(signedUrl))
            {
                return this.Protocol(Code.InvalidInput, "Could not sign the requested attachment path.");
            }

            items.Add(new SignedAttachmentUrl
            {
                Path = normalized,
                Url = signedUrl
            });
        }

        return this.Protocol(new SignChatDownloadsResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully signed private attachment download URLs.",
            ThreadId = threadId,
            ExpireTime = DateTime.UtcNow.AddMinutes(60),
            Items = items
        });
    }

    [HttpPost("threads/{threadId:int}/copy-from")]
    public async Task<IActionResult> CopyChatAttachment(
        [FromRoute] int threadId,
        [FromBody] CopyChatAttachmentRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;

        // 1. Validate source path and caller membership in source thread (0 SQL when cached)
        var normalizedSource = ChatStorageCleanupService.NormalizeScopedLogicalPath(request.SourcePath);
        if (normalizedSource == null)
        {
            return this.Protocol(Code.InvalidInput, "Source attachment path contains invalid segments.");
        }

        var requiredSourcePrefix = $"chat/{request.SourceThreadId}/";
        if (!normalizedSource.StartsWith(requiredSourcePrefix, StringComparison.Ordinal))
        {
            return this.Protocol(Code.Unauthorized, "Source attachment path does not belong to the specified source thread.");
        }

        var sourceSnapshot = await memberCache.GetAccessSnapshotAsync(request.SourceThreadId, dbContext, HttpContext.RequestAborted);
        if (sourceSnapshot == null)
        {
            return this.Protocol(Code.NotFound, "Source thread not found.");
        }

        if (!sourceSnapshot.MembersByUserId.ContainsKey(currentUserId))
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of the source thread.");
        }

        // 2. Validate caller permission to post attachments into target thread (0 SQL when cached)
        var denied = await AuthorizeThreadAttachmentWriteAsync(
            threadId,
            currentUserId,
            threadLabel: "the target thread",
            nonAdminMessage: "Only thread administrators can send attachments in the target thread.",
            blockedMessage: "Cannot forward attachments to a blocked user.",
            notFoundMessage: "Target thread not found.");
        if (denied != null)
        {
            return denied;
        }

        // 3. Verify physical file exists and fits target thread attachment cap
        var sourcePhysical = storageService.GetFilePhysicalPath(normalizedSource, isVault: true);
        if (!System.IO.File.Exists(sourcePhysical))
        {
            return this.Protocol(Code.NotFound, "Source attachment file was not found.");
        }

        var configuredMax = await globalSettingsService.GetIntSettingAsync(SettingsMap.MaxChatAttachmentSizeMb);
        var effectiveCapMb = configuredMax > 0 ? Math.Clamp(configuredMax, 1, 500) : ChatFileMaxSizeInMb;
        var fileLength = new FileInfo(sourcePhysical).Length;
        if (fileLength > effectiveCapMb * 1024L * 1024L)
        {
            return this.Protocol(Code.InvalidInput, $"Attachment exceeds the maximum allowed size of {effectiveCapMb} MB.");
        }

        if (!uploadQuota.TryConsumeUpload(currentUserId, fileLength))
        {
            return this.Protocol(Code.TooManyRequests, "Daily upload quota exceeded. Please try again later.");
        }

        // 4. Copy into target thread's isolated Vault namespace, stripping repeated forward GUID prefixes and capping length
        var rawFileName = Path.GetFileName(normalizedSource);
        var strippedName = LeadingGuidPrefixRegex().Replace(rawFileName, string.Empty);
        if (string.IsNullOrWhiteSpace(strippedName))
        {
            strippedName = "attachment" + Path.GetExtension(rawFileName);
        }

        var ext = Path.GetExtension(strippedName);
        if (ext.Length > 24)
        {
            ext = ext[..24];
        }

        var stem = Path.GetFileNameWithoutExtension(strippedName);
        if (stem.Length > 100)
        {
            stem = stem[..100];
        }

        var safeFileName = string.IsNullOrWhiteSpace(stem) ? "attachment" + ext : stem + ext;
        var destLogicalPath = $"chat/{threadId}/{DateTime.UtcNow:yyyy/MM/dd}/{Guid.NewGuid():N}_{safeFileName}";
        var destPhysical = storageService.GetFilePhysicalPath(destLogicalPath, isVault: true);
        var destDir = Path.GetDirectoryName(destPhysical);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        try
        {
            await using var sourceStream = new FileStream(
                sourcePhysical,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var destStream = new FileStream(
                destPhysical,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await sourceStream.CopyToAsync(destStream, 81920, HttpContext.RequestAborted);
        }
        catch
        {
            try
            {
                if (System.IO.File.Exists(destPhysical))
                {
                    System.IO.File.Delete(destPhysical);
                }
            }
            catch
            {
                // Ignore cleanup errors for partial copy.
            }

            throw;
        }

        return this.Protocol(new CopyChatAttachmentResponse
        {
            Code = Code.JobDone,
            Message = "Attachment copied to target thread vault.",
            TargetThreadId = threadId,
            Path = destLogicalPath
        });
    }

    private async Task<IActionResult?> AuthorizeThreadAttachmentWriteAsync(
        int threadId,
        string currentUserId,
        string threadLabel,
        string nonAdminMessage,
        string blockedMessage,
        string notFoundMessage = "Thread not found.")
    {
        var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext, HttpContext.RequestAborted);
        if (snapshot == null)
        {
            return this.Protocol(Code.NotFound, notFoundMessage);
        }

        if (!snapshot.MembersByUserId.TryGetValue(currentUserId, out var member))
        {
            return this.Protocol(Code.Unauthorized, $"You are not a member of {threadLabel}.");
        }

        if (member.Banned)
        {
            return this.Protocol(Code.Unauthorized, $"You are muted in {threadLabel}.");
        }

        var isAdminOrOwner = member.Role == UserThreadRole.Admin || snapshot.OwnerUserId == currentUserId;
        if (!snapshot.AllowMembersSendMessages && !isAdminOrOwner)
        {
            return this.Protocol(Code.Unauthorized, nonAdminMessage);
        }

        if (snapshot.IsDirectMessage && snapshot.HasDirectMessageBlock)
        {
            return this.Protocol(Code.Unauthorized, blockedMessage);
        }

        return null;
    }
}
