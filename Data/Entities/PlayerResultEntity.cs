using System.ComponentModel.DataAnnotations;

namespace KahootClone.Data.Entities;

public class PlayerResultEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid GameHistoryId { get; set; }
    public GameHistoryEntity GameHistory { get; set; } = null!;

    // A.11 rule 1: stable Guid PK, not nickname string.
    public Guid PlayerId { get; set; }

    [MaxLength(40)]
    public string DisplayName { get; set; } = "";

    public int FinalScore { get; set; }
    public int Rank { get; set; }
}
