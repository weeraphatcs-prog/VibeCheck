using System.ComponentModel.DataAnnotations;

namespace KahootClone.Data.Entities;

public class OptionEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid QuestionId { get; set; }
    public QuestionEntity Question { get; set; } = null!;

    [MaxLength(200)]
    public string Text { get; set; } = "";

    public bool IsCorrect { get; set; }
    public int Order { get; set; }
}
