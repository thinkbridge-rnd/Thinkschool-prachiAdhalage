using CapsuleManagement.Infrastructure;
using ContentStorage.Infrastructure;
using DeliveryNotifications.Infrastructure;
using Identity.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// One deployable app: every module registers its own services here.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services
    .AddIdentityModule(builder.Configuration)
    .AddCapsuleManagementModule(builder.Configuration)
    .AddContentStorageModule(builder.Configuration)
    .AddDeliveryNotificationsModule(builder.Configuration);

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
