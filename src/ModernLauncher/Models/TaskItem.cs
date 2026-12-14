namespace ModernLauncher.Models;

/// <summary>
/// A task may be independent or associated with one workspace.
/// ReminderAt represents an explicit notification request; no reminder is the default.
/// </summary>
public sealed class TaskItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Memo { get; set; } = "";
    public Guid? PageId { get; set; }
    public DateTime? ReminderAt { get; set; }
    public DateTime? NotifiedFor { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public bool Completed { get; set; }
}
