using System.ComponentModel.DataAnnotations;

namespace KahootClone.Data.Entities;

public class QuizEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(120)]
    public string Title { get; set; } = "";

    public Guid? OwnerId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<QuestionEntity> Questions { get; set; } = new();
}
