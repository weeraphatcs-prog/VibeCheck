using KahootClone.Models;

namespace KahootClone.Services;

public record JoinResult(bool Success, string? Error, Player? Player);
public record AnswerResult(bool Success, string? Error);

public record QuizQuestionDto(
    string Text,
    List<QuizOption> Options,
    int TimeLimitSec = 20,
    int Points = 1000);

public interface IGameService
{
    Task<GameSession> CreateSessionAsync(Guid quizId, Guid? currentUserId, CancellationToken ct = default);
    GameSession? GetSession(string pin);
    bool RemoveSession(string pin);
    IEnumerable<GameSession> GetAllSessions();

    GameSession? RegisterHost(string pin, string connectionId);
    string? FindPinByConnection(string connectionId);

    JoinResult JoinSession(string pin, string connectionId, string nickname);
    void RemovePlayer(string connectionId, string pin);
    AnswerResult SubmitAnswer(string pin, string connectionId, int optionIndex);
    bool AllPlayersAnswered(string pin);

    GameSession? StartGame(string pin);
    GameSession? EndQuestion(string pin);
    GameSession? NextStep(string pin);
    GameSession? EndGame(string pin);

    bool IsQuizInActiveSession(Guid quizId);
}
