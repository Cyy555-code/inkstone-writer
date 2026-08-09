using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public interface IAuthService
{
    Task<UserSession?> GetCurrentSessionAsync(CancellationToken cancellationToken = default);
    Task<UserSession> StartLocalSessionAsync(string displayName, CancellationToken cancellationToken = default);
    Task SignOutAsync(CancellationToken cancellationToken = default);
}
