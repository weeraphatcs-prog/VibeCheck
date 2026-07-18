using KahootClone.Models;

namespace KahootClone.Services;

public interface IQuizRepository
{
    Task<Quiz> CreateAsync(string title, IEnumerable<QuizQuestionDto> questions, CancellationToken ct = default);
    Task<Quiz> UpdateAsync(Guid id, string title, IEnumerable<QuizQuestionDto> questions, CancellationToken ct = default);
    Task<Quiz?> GetAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Quiz>> ListAsync(CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);
}
