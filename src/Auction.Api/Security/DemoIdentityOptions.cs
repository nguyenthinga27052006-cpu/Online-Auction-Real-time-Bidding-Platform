namespace Auction.Api.Security;

public sealed class DemoIdentityOptions
{
    public const string SectionName = "DemoIdentity";

    public bool Enabled { get; init; }

    public string HeaderName { get; init; } = "X-Demo-User";

    public List<DemoUserOptions> Users { get; init; } = [];
}

public sealed class DemoUserOptions
{
    public string Key { get; init; } = string.Empty;

    public string Id { get; init; } = string.Empty;

    public string Role { get; init; } = string.Empty;
}

public sealed record DemoIdentity(string Id, string Role);
