using QuotesApi;
using QuotesApi.Collections;
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseMiddleware<ExceptionMiddleware>();

await app.ApplyMigrationsAsync();

app.MapQuoteEndpoints();

app.MapCollectionEndpoints();
app.Run();