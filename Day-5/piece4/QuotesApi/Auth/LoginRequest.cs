
namespace QuotesApi.Auth;

public record LoginRequest(
    string Email,
    string Password
);
