
namespace QuotesApi.Auth;

public static class AuthExtensions
{
    public static WebApplication MapAuthEndpoints(
        this WebApplication app)
    {
        // LOGIN
        app.MapPost("/api/auth/login", async (
            LoginRequest request,
            AuthService authService,
            JwtTokenService jwtTokenService,
            RefreshTokenService refreshTokenService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) ||
                string.IsNullOrWhiteSpace(request.Password))
                return Results.BadRequest();

            var user = await authService.AuthenticateAsync(
                request.Email,
                request.Password,
                cancellationToken);

            if (user is null)
                return Results.Unauthorized();

            var accessToken = jwtTokenService.GenerateToken(user);

            var refreshToken = await refreshTokenService.CreateAsync(
                user, cancellationToken);

            return Results.Ok(new
            {
                access_token = accessToken.Token,
                refresh_token = refreshToken,
                expires_in = accessToken.ExpiresIn
            });
        });

        // REFRESH AND ROTATE
        app.MapPost("/api/auth/refresh", async (
            RefreshRequest request,
            RefreshTokenService refreshTokenService,
            JwtTokenService jwtTokenService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return Results.BadRequest();

            var result = await refreshTokenService.RotateAsync(
                request.RefreshToken,
                cancellationToken);

            if (result.User is null || result.RefreshToken is null)
                return Results.Unauthorized();

            var accessToken = jwtTokenService.GenerateToken(result.User);

            return Results.Ok(new
            {
                access_token = accessToken.Token,
                refresh_token = result.RefreshToken,
                expires_in = accessToken.ExpiresIn
            });
        });

        // LOGOUT
        app.MapPost("/api/auth/logout", async (
            RefreshRequest request,
            RefreshTokenService refreshTokenService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return Results.BadRequest();

            var revoked = await refreshTokenService.RevokeAsync(
                request.RefreshToken,
                cancellationToken);

            return revoked
                ? Results.Ok(new { message = "Logged out successfully." })
                : Results.Unauthorized();
        });

        return app;
    }
}
