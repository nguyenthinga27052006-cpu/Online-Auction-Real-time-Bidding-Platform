using BidValidation.GrpcService.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
    options.ConfigureEndpointDefaults(endpoint =>
        endpoint.Protocols = HttpProtocols.Http2));
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<BidValidationGrpcService>();
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));

app.Run();
