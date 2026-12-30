using System.Collections.Concurrent;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin]
[Route("api/devices")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class DevicesApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    VapidKeyService vapidKeyService,
    WebPushSenderService webPushSender,
    PushDeviceRegistryService pushDeviceRegistry) : ControllerBase
{
    public const int MaxDevicesPerUser = 20;

    [HttpGet("vapid-public-key")]
    public async Task<IActionResult> GetVapidPublicKey()
    {
        var publicKey = await vapidKeyService.GetPublicKeyAsync();
        return this.Protocol(new VapidPublicKeyResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved VAPID public key.",
            PublicKey = publicKey
        });
    }

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var currentUserId = userManager.GetUserId(User)!;
        var devices = await dbContext.Devices
            .AsNoTracking()
            .Where(d => d.OwnerId == currentUserId)
            .OrderByDescending(d => d.AddTime)
            .Select(d => new DeviceView
            {
                Id = d.Id,
                Name = d.Name,
                IpAddress = d.IpAddress,
                AddTime = d.AddTime
            })
            .ToListAsync();

        return this.Protocol(new AiurCollection<DeviceView>(devices)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved registered devices."
        });
    }

    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterDeviceRequest request)
    {
        if (!WebPushSenderService.IsAllowedEndpoint(request.PushEndpoint))
        {
            return this.Protocol(Code.InvalidInput, "Push endpoint must be a valid public HTTPS URL.");
        }

        var currentUserId = userManager.GetUserId(User)!;
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (ipAddress.Length > 64)
        {
            ipAddress = ipAddress[..64];
        }

        var existing = await dbContext.Devices
            .FirstOrDefaultAsync(d => d.OwnerId == currentUserId && d.PushEndpoint == request.PushEndpoint);

        if (existing != null)
        {
            existing.Name = request.Name.Trim();
            existing.PushP256Dh = request.PushP256Dh;
            existing.PushAuth = request.PushAuth;
            await dbContext.SaveChangesAsync();
            pushDeviceRegistry.MarkUserHasDevice(currentUserId);
            return this.Protocol(new AiurValue<long>(existing.Id)
            {
                Code = Code.JobDone,
                Message = "Device push subscription updated."
            });
        }

        var existingCount = await dbContext.Devices
            .AsNoTracking()
            .CountAsync(d => d.OwnerId == currentUserId);
        if (existingCount >= MaxDevicesPerUser)
        {
            return this.Protocol(
                Code.InvalidInput,
                $"You can register at most {MaxDevicesPerUser} push devices. Remove an unused device first.");
        }

        var device = new Device
        {
            Name = request.Name.Trim(),
            IpAddress = ipAddress,
            OwnerId = currentUserId,
            PushEndpoint = request.PushEndpoint,
            PushP256Dh = request.PushP256Dh,
            PushAuth = request.PushAuth
        };
        dbContext.Devices.Add(device);
        await dbContext.SaveChangesAsync();
        pushDeviceRegistry.MarkUserHasDevice(currentUserId);

        return this.Protocol(new AiurValue<long>(device.Id)
        {
            Code = Code.JobDone,
            Message = "Device registered."
        });
    }

    [HttpDelete("{deviceId:long}")]
    public async Task<IActionResult> Delete([FromRoute] long deviceId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var device = await dbContext.Devices
            .FirstOrDefaultAsync(d => d.Id == deviceId && d.OwnerId == currentUserId);
        if (device == null)
        {
            return this.Protocol(Code.NotFound, "Device not found.");
        }

        dbContext.Devices.Remove(device);
        await dbContext.SaveChangesAsync();
        await pushDeviceRegistry.RefreshUserAsync(currentUserId, dbContext, HttpContext.RequestAborted);
        return this.Protocol(Code.JobDone, "Device removed.");
    }

    [HttpPost("test-push")]
    public async Task<IActionResult> TestPush(CancellationToken cancellationToken)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var devices = await dbContext.Devices
            .Where(d => d.OwnerId == currentUserId)
            .ToListAsync(cancellationToken);

        if (devices.Count == 0)
        {
            return this.Protocol(new TestPushResponse
            {
                Code = Code.ResultShown,
                Message = "No registered push devices found.",
                Attempted = 0,
                Delivered = 0,
                Pruned = 0
            });
        }

        var (publicKey, privateKey) = await vapidKeyService.GetKeyPairAsync();
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            title = "Kahla",
            body = "Test Web Push notification delivered from server.",
            threadId = (int?)null
        });

        var delivered = 0;
        var deadDevices = new ConcurrentBag<Device>();
        await Parallel.ForEachAsync(
            devices,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (device, token) =>
            {
                var outcome = await webPushSender.SendAsync(device, payload, publicKey, privateKey, token);
                if (outcome == WebPushSendOutcome.Delivered)
                {
                    Interlocked.Increment(ref delivered);
                }
                else if (outcome == WebPushSendOutcome.Gone)
                {
                    deadDevices.Add(device);
                }
            });

        var deadList = deadDevices.ToList();
        if (deadList.Count > 0)
        {
            dbContext.Devices.RemoveRange(deadList);
            await dbContext.SaveChangesAsync(cancellationToken);
            await pushDeviceRegistry.RefreshUserAsync(currentUserId, dbContext, cancellationToken);
        }

        return this.Protocol(new TestPushResponse
        {
            Code = Code.JobDone,
            Message = $"Delivered {delivered} of {devices.Count} push notification(s).",
            Attempted = devices.Count,
            Delivered = delivered,
            Pruned = deadList.Count
        });
    }
}
