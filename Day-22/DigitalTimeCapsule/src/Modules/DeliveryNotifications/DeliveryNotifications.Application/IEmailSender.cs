namespace DeliveryNotifications.Application;

/// <summary>Sends an email. The real provider is chosen later, in Infrastructure.</summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken);
}
