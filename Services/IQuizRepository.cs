using KahootClone.Models;

namespace KahootClone.Services;

public interface IQuizRepository
{
    Task<Quiz> CreateAsync(string title, IEnumerable<QuizQuestionDto> questions, Guid ownerId, CancellationToken ct = default);
    Task<Quiz> UpdateAsync(Guid id, string title, IEnumerable<QuizQuestionDto> questions, Guid ownerId, CancellationToken ct = default);
    Task<Quiz?> GetAsync(Guid id, Guid? currentUserId, CancellationToken ct = default);
    Task<IReadOnlyList<Quiz>> ListAsync(Guid? currentUserId, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, Guid ownerId, CancellationToken ct = default);
}
