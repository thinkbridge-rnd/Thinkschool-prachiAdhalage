using BuildingBlocks.Abstractions;
using CapsuleManagement.Domain;

namespace CapsuleManagement.Tests;

public class TimeCapsuleTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly OwnerId Owner = new(Guid.NewGuid());

    private static TimeCapsule NewCapsule() => TimeCapsule.Create(Owner, new CapsuleTitle("For 2030"), Now);

    private static TimeCapsule ScheduledCapsule()
    {
        var capsule = NewCapsule();
        capsule.Schedule(Owner, Now.AddDays(1), Now);
        return capsule;
    }

    [Fact]
    public void Owner_IsRequired()
    {
        Assert.Throws<DomainException>(() => new OwnerId(Guid.Empty));
    }

    [Fact]
    public void Create_StartsAsDraft()
    {
        var capsule = NewCapsule();

        Assert.Equal(CapsuleStatus.Draft, capsule.Status);
        Assert.Equal(Owner, capsule.OwnerId);
        Assert.Null(capsule.UnlockAt);
    }

    [Fact]
    public void Schedule_WithFutureDate_IsScheduled_AndRaisesCapsuleScheduled()
    {
        var capsule = ScheduledCapsule();

        Assert.Equal(CapsuleStatus.Scheduled, capsule.Status);
        Assert.IsType<CapsuleScheduled>(Assert.Single(capsule.DomainEvents));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Schedule_WithDateNotInFuture_Throws(int minutesFromNow)
    {
        var capsule = NewCapsule();

        Assert.Throws<DomainException>(() => capsule.Schedule(Owner, Now.AddMinutes(minutesFromNow), Now));
    }

    [Fact]
    public void OnlyOwner_CanModify()
    {
        var capsule = NewCapsule();
        var someoneElse = new OwnerId(Guid.NewGuid());

        Assert.Throws<DomainException>(() => capsule.Rename(someoneElse, new CapsuleTitle("Mine now")));
        Assert.Throws<DomainException>(() =>
            capsule.AddRecipient(someoneElse, new Recipient(new EmailAddress("a@example.com"))));
        Assert.Throws<DomainException>(() => capsule.Schedule(someoneElse, Now.AddDays(1), Now));
    }

    [Fact]
    public void ScheduledCapsule_CannotBeAccessed_BeforeUnlocking()
    {
        var capsule = ScheduledCapsule();

        Assert.Throws<DomainException>(capsule.EnsureContentAccessible);
    }

    [Fact]
    public void Unlock_BeforeUnlockDate_Throws()
    {
        var capsule = ScheduledCapsule();

        Assert.Throws<DomainException>(() => capsule.Unlock(Now.AddHours(1)));
    }

    [Fact]
    public void Unlock_IsSafeToRepeat_AndRaisesCapsuleUnlockedOnce()
    {
        var capsule = ScheduledCapsule();
        capsule.ClearDomainEvents();

        Assert.True(capsule.Unlock(Now.AddDays(1)));
        Assert.False(capsule.Unlock(Now.AddDays(2)));

        Assert.Equal(CapsuleStatus.Unlocked, capsule.Status);
        Assert.IsType<CapsuleUnlocked>(Assert.Single(capsule.DomainEvents));
        capsule.EnsureContentAccessible();
    }

    [Fact]
    public void UnlockedCapsule_CannotBeModified()
    {
        var capsule = ScheduledCapsule();
        capsule.Unlock(Now.AddDays(1));

        Assert.Throws<DomainException>(() => capsule.Rename(Owner, new CapsuleTitle("Too late")));
    }
}
