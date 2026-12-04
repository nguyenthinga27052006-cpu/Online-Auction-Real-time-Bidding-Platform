namespace Auction.Contracts.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string VirtualHost { get; set; } = "/";
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public int PollIntervalMilliseconds { get; set; } = 1000;
    public ushort ConsumerPrefetchCount { get; set; } = 1;
    public int MaximumRetryDelaySeconds { get; set; } = 60;
}
