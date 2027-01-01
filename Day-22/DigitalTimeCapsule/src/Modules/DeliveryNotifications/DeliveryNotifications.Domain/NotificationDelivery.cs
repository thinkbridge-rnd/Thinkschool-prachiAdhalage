namespace DeliveryNotifications.Domain;

/// <summary>
/// Record of one email sent for one unlock event. (UnlockEventId, RecipientEmail)
/// is unique in the database, so a redelivered CapsuleUnlocked event never
/// emails the same recipient twice.
/// </summary>
public sealed class NotificationDelivery(Guid unlockEventId, string recipientEmail, DateTimeOffset sentAt)
{
    public Guid UnlockEventId { get; } = unlockEventId;
    public string RecipientEmail { get; } = recipientEmail;
    public DateTimeOffset SentAt { get; } = sentAt;
}
