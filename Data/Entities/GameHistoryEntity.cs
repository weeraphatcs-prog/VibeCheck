namespace KahootClone.Data.Entities;

public class GameHistoryEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid QuizId { get; set; }
    public Guid? HostId { get; set; }

    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public int PlayerCount { get; set; }

    // A.11 rule 7: immutable snapshot of quiz+questions+options at game-start.
    // Read path for history MUST use this, never live QuizEntity.
    public string QuizSnapshotJson { get; set; } = "{}";

    public List<PlayerResultEntity> Results { get; set; } = new();
}
