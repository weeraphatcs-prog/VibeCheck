using System.Collections.Concurrent;
using System.Security.Cryptography;
using KahootClone.Models;

namespace KahootClone.Services;

public class GameService : IGameService
{
    private readonly ConcurrentDictionary<string, GameSession> _sessions = new();
    private readonly IServiceScopeFactory _scopeFactory;

    public GameService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public async Task<GameSession> CreateSessionAsync(Guid quizId, Guid? currentUserId, CancellationToken ct = default)
    {
        Quiz quiz;
        using (var scope = _scopeFactory.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IQuizRepository>();
            quiz = await repo.GetAsync(quizId, currentUserId, ct) ?? throw new ArgumentException("Quiz not found");
        }
        var session = new GameSession { Pin = GeneratePin(), Quiz = quiz };
        _sessions[session.Pin] = session;
        return session;
    }

    public GameSession? GetSession(string pin) => _sessions.GetValueOrDefault(pin);
    public bool RemoveSession(string pin) => _sessions.TryRemove(pin, out _);
    public IEnumerable<GameSession> GetAllSessions() => _sessions.Values;

    public bool IsQuizInActiveSession(Guid quizId) =>
        _sessions.Values.Any(s => s.Quiz.Id == quizId && s.Phase != GamePhase.Finished);

    public JoinResult JoinSession(string pin, string connectionId, string nickname)
    {
        var session = GetSession(pin);
        if (session == null) return new(false, "Game not found", null);
        if (session.Phase != GamePhase.Lobby) return new(false, "Game already in progress", null);

        var nick = nickname?.Trim() ?? "";
        if (nick.Length < GameConstants.MinNicknameLength || nick.Length > GameConstants.MaxNicknameLength)
            return new(false, "Nickname must be 1–20 characters", null);
        if (!nick.All(c => char.IsLetterOrDigit(c) || c == ' '))
            return new(false, "Nickname: letters and numbers only", null);
        if (session.Players.Values.Any(p => p.Nickname == nick))
            return new(false, "Nickname already taken", null);
        if (session.Players.Count >= GameConstants.MaxPlayersPerSession)
            return new(false, "Game is full", null);

        var player = new Player { ConnectionId = connectionId, Nickname = nick };
        session.Players[connectionId] = player;
        return new(true, null, player);
    }

    public void RemovePlayer(string connectionId, string pin)
    {
        var session = GetSession(pin);
        session?.Players.TryRemove(connectionId, out _);
    }

    public AnswerResult SubmitAnswer(string pin, string connectionId, int optionIndex)
    {
        var session = GetSession(pin);
        if (session == null) return new(false, "Game not found");
        if (session.Phase != GamePhase.ShowQuestion) return new(false, "Not accepting answers now");
        if (!session.Players.TryGetValue(connectionId, out var player)) return new(false, "Player not found");
        if (player.HasAnswered) return new(false, "Already answered");

        var currentQ = session.Quiz.Questions[session.CurrentIndex];
        if (optionIndex < 0 || optionIndex >= currentQ.Options.Count) return new(false, "Invalid option");

        player.HasAnswered = true;
        session.Answers[connectionId] = (session.CurrentIndex, optionIndex);
        return new(true, null);
    }

    public GameSession? StartGame(string pin)
    {
        var session = GetSession(pin);
        if (session == null || session.Phase != GamePhase.Lobby) return null;
        session.CurrentIndex = 0;
        session.Phase = GamePhase.ShowQuestion;
        session.QuestionStartedAt = DateTime.UtcNow;
        session.LastActivityAt = DateTime.UtcNow;
        return session;
    }

    public GameSession? NextStep(string pin)
    {
        var session = GetSession(pin);
        if (session == null) return null;

        session.LastActivityAt = DateTime.UtcNow;

        switch (session.Phase)
        {
            case GamePhase.ShowAnswers:
                session.Phase = GamePhase.Leaderboard;
                break;
            case GamePhase.Leaderboard:
                if (session.CurrentIndex + 1 >= session.Quiz.Questions.Count)
                {
                    session.Phase = GamePhase.Finished;
                }
                else
                {
                    session.CurrentIndex++;
                    session.Phase = GamePhase.ShowQuestion;
                    session.QuestionStartedAt = DateTime.UtcNow;
                    ResetAnswers(session);
                }
                break;
        }
        return session;
    }

    public GameSession? RegisterHost(string pin, string connectionId)
    {
        var session = GetSession(pin);
        if (session == null) return null;
        session.HostConnectionId = connectionId;
        return session;
    }

    public string? FindPinByConnection(string connectionId)
    {
        foreach (var session in _sessions.Values)
        {
            if (session.HostConnectionId == connectionId) return session.Pin;
            if (session.Players.ContainsKey(connectionId)) return session.Pin;
        }
        return null;
    }

    public bool AllPlayersAnswered(string pin)
    {
        var session = GetSession(pin);
        if (session == null || session.Players.Count == 0) return false;
        return session.Players.Values.All(p => p.HasAnswered);
    }

    public GameSession? EndQuestion(string pin)
    {
        var session = GetSession(pin);
        if (session == null) return null;
        lock (session)
        {
            if (session.Phase != GamePhase.ShowQuestion) return null;
            session.Phase = GamePhase.ShowAnswers;
        }
        var q = session.Quiz.Questions[session.CurrentIndex];
        foreach (var player in session.Players.Values)
            player.TotalScore += CalcScore(player, q, session);
        session.LastActivityAt = DateTime.UtcNow;
        return session;
    }

    public GameSession? EndGame(string pin)
    {
        var session = GetSession(pin);
        if (session == null) return null;
        session.Phase = GamePhase.Finished;
        session.LastActivityAt = DateTime.UtcNow;
        return session;
    }

    public int CalcScore(Player player, QuizQuestion q, GameSession session)
    {
        if (!session.Answers.TryGetValue(player.ConnectionId, out var ans)) return 0;
        if (ans.QuestionIndex != session.CurrentIndex) return 0;
        if (!q.Options[ans.OptionIndex].IsCorrect) return 0;
        double elapsed = (DateTime.UtcNow - session.QuestionStartedAt).TotalSeconds;
        double ratio = Math.Max(0, 1 - (elapsed / q.TimeLimitSec));
        return (int)(q.Points * (0.5 + 0.5 * ratio));
    }

    private void ResetAnswers(GameSession session)
    {
        session.Answers.Clear();
        foreach (var p in session.Players.Values)
            p.HasAnswered = false;
    }

    private string GeneratePin()
    {
        for (int i = 0; i < 20; i++)
        {
            var pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            if (!_sessions.ContainsKey(pin)) return pin;
        }
        throw new InvalidOperationException("Cannot generate unique PIN");
    }
}
