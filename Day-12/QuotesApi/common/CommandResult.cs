namespace QuotesApi.Common;

/// <summary>
/// Outcome of a command (write) handler. Handlers never return HTTP types;
/// the endpoint maps the status to 2xx / 404 / 400 ProblemDetails.
/// </summary>
public enum CommandStatus
{
    Ok,
    NotFound,
    Invalid
}

/// <summary>
/// Result of a command that returns no value (add item, remove item, delete).
/// Title and Detail are filled for NotFound and Invalid so the endpoint can
/// build the ProblemDetails body without knowing why the command failed.
/// </summary>
public sealed record CommandResult(
    CommandStatus Status,
    string? Title = null,
    string? Detail = null)
{
    public bool IsSuccess => Status == CommandStatus.Ok;

    public static CommandResult Ok() => new(CommandStatus.Ok);

    public static CommandResult NotFound(string title, string detail) =>
        new(CommandStatus.NotFound, title, detail);

    public static CommandResult Invalid(string title, string detail) =>
        new(CommandStatus.Invalid, title, detail);
}

/// <summary>
/// Result of a command that returns a value on success (e.g. the new id).
/// </summary>
public sealed record CommandResult<T>(
    CommandStatus Status,
    T? Value = default,
    string? Title = null,
    string? Detail = null)
{
    public bool IsSuccess => Status == CommandStatus.Ok;

    public static CommandResult<T> Ok(T value) => new(CommandStatus.Ok, value);

    public static CommandResult<T> NotFound(string title, string detail) =>
        new(CommandStatus.NotFound, default, title, detail);

    public static CommandResult<T> Invalid(string title, string detail) =>
        new(CommandStatus.Invalid, default, title, detail);
}
