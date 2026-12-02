using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Auction.Api.Security;

public sealed class DemoIdentityResolver(
    IOptions<DemoIdentityOptions> options,
    IHostEnvironment environment)
{
    public DemoIdentity? Resolve(HttpRequest request)
    {
        var settings = options.Value;
        if (!environment.IsDevelopment() ||
            !settings.Enabled ||
            !request.Headers.TryGetValue(settings.HeaderName, out var headerValue) ||
            headerValue.Count != 1)
        {
            return null;
        }

        var key = headerValue[0]?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var user = settings.Users.FirstOrDefault(candidate =>
            string.Equals(candidate.Key, key, StringComparison.Ordinal));

        return user is null ||
               string.IsNullOrWhiteSpace(user.Id) ||
               string.IsNullOrWhiteSpace(user.Role)
            ? null
            : new DemoIdentity(user.Id, user.Role);
    }
}
