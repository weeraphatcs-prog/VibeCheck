using System.ComponentModel.DataAnnotations;

namespace KahootClone.Data.Entities;

public class QuestionEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid QuizId { get; set; }
    public QuizEntity Quiz { get; set; } = null!;

    [MaxLength(500)]
    public string Text { get; set; } = "";

    public int TimeLimitSec { get; set; } = 20;
    public int Points { get; set; } = 1000;
    public int Order { get; set; }

    public List<OptionEntity> Options { get; set; } = new();
}
