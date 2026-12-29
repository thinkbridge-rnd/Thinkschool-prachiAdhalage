namespace QuotesApi.Notifications;

/// <summary>
/// Logs and spans never carry a full email address: "prachi@gmail.com"
/// becomes "p***@gmail.com".
/// </summary>
public static class EmailAddressMask
{
    public static string Mask(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return "(none)";

        var at = address.IndexOf('@');
        if (at <= 0)
            return "***";

        return $"{address[0]}***{address[at..]}";
    }
}
