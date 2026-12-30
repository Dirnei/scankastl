using Akka.Actor;
using Akka.Reminders;

namespace Scankastl.Documents;

public interface IRemovalSchedule
{
    /// <summary>Sets or replaces the document's removal time.</summary>
    Task ScheduleAsync(Guid documentId, DateTimeOffset at);

    Task CancelAsync(Guid documentId);

    Task ConfirmAsync(ReminderEnvelope reminder);
}

public sealed class ReminderRemovalSchedule(ActorSystem system) : IRemovalSchedule
{
    public const string Region = "documents";
    private static readonly ReminderKey Key = new("remove");

    public async Task ScheduleAsync(Guid documentId, DateTimeOffset at)
    {
        var result = await Client(documentId).ScheduleSingleReminderAsync(Key, at, new RemoveExpired(documentId));
        if (result.ResponseCode != ReminderScheduleResponseCode.Success)
            throw new InvalidOperationException($"The removal of document {documentId} could not be scheduled: {result.ResponseCode}");
    }

    public Task CancelAsync(Guid documentId) => Client(documentId).CancelReminderAsync(Key);

    public Task ConfirmAsync(ReminderEnvelope reminder) => system.ReminderClient().AckAsync(reminder);

    private IReminderClient Client(Guid documentId) => system.ReminderClient().CreateClient(Region, documentId.ToString("D"));
}
