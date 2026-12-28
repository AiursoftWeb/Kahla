using System.Collections.Concurrent;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Push;

/// <summary>
/// In-memory index of users who have at least one registered Web Push device so hot message
/// sends skip synchronous SQL Devices queries for offline recipients without push subscriptions.
/// </summary>
public sealed class PushDeviceRegistryService : ISingletonDependency, IDisposable
{
    private readonly ConcurrentDictionary<string, byte> _usersWithDevices = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public async Task EnsureInitializedAsync(TemplateDbContext dbContext, CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            var ownerIds = await dbContext.Devices
                .AsNoTracking()
                .Select(d => d.OwnerId)
                .Distinct()
                .ToListAsync(cancellationToken);

            _usersWithDevices.Clear();
            foreach (var ownerId in ownerIds)
            {
                _usersWithDevices[ownerId] = 1;
            }

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public void MarkUserHasDevice(string userId)
    {
        _usersWithDevices[userId] = 1;
    }

    public async Task RefreshUserAsync(string userId, TemplateDbContext dbContext, CancellationToken cancellationToken = default)
    {
        var hasDevice = await dbContext.Devices
            .AsNoTracking()
            .AnyAsync(d => d.OwnerId == userId, cancellationToken);
        if (hasDevice)
        {
            _usersWithDevices[userId] = 1;
        }
        else
        {
            _usersWithDevices.TryRemove(userId, out _);
        }
    }

    public bool UserMayHaveDevices(string userId) => _usersWithDevices.ContainsKey(userId);

    public void Dispose()
    {
        _initLock.Dispose();
    }
}
