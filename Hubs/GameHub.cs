using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using KahootClone.Auth;
using KahootClone.Models;
using KahootClone.Services;

namespace KahootClone.Hubs;

public class GameHub : Hub
{
    private readonly IGameService _gameService;
    private readonly TimerService _timerService;
    private readonly IHubContext<GameHub> _hubContext;

    private static readonly bool RateLimitDisabled = string.Equals(
        Environment.GetEnvironmentVariable("RATE_LIMIT_DISABLED"), "true",
        StringComparison.OrdinalIgnoreCase);
    private static readonly ConnectionRateLimiter JoinLimiter =
        new(limit: 5, window: TimeSpan.FromSeconds(10));
    private static readonly ConnectionRateLimiter SubmitLimiter =
        new(limit: 30, window: TimeSpan.FromSeconds(10));

    public GameHub(IGameService gameService, TimerService timerService, IHubContext<GameHub> hubContext)
    {
        _gameService = gameService;
        _timerService = timerService;
        _hubContext = hubContext;
    }

    // Host: create session for an existing quiz
    [Authorize]
    public async Task HostCreateSession(Guid quizId)
    {
        GameSession session;
        try { session = await _gameService.CreateSessionAsync(quizId, Context.User.GetUserId()); }
        catch (ArgumentException ex) { await SendError(ex.Message); return; }

        _gameService.RegisterHost(session.Pin, Context.ConnectionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, session.Pin);
        await Clients.Caller.SendAsync("SessionCreated", session.Pin, session.Quiz.Title, session.Quiz.Id);
    }

    // Host: start the game (moves from Lobby → first question)
    [Authorize]
    public async Task StartGame(string pin)
    {
        if (!IsHost(pin)) { await SendError("Not authorized"); return; }
        var session = _gameService.StartGame(pin);
        if (session == null) { await SendError("Cannot start game"); return; }

        await _hubContext.Clients.Group(pin).SendAsync("GameStarted");
        await SendQuestionToGroup(pin, session);
    }

    // Host: advance game state (ShowAnswers→Leaderboard, Leaderboard→next question or Finished)
    [Authorize]
    public async Task NextStep(string pin)
    {
        if (!IsHost(pin)) { await SendError("Not authorized"); return; }
        var current = _gameService.GetSession(pin);
        if (current?.Phase == GamePhase.ShowQuestion)
        {
            await SendError("Question in progress, wait for timer");
            return;
        }
        var session = _gameService.NextStep(pin);
        if (session == null) return;

        switch (session.Phase)
        {
            case GamePhase.ShowQuestion:
                await SendQuestionToGroup(pin, session);
                break;
            case GamePhase.Leaderboard:
                await BroadcastLeaderboard(pin, session, finished: false);
                break;
            case GamePhase.Finished:
                _timerService.Cancel(pin);
                await BroadcastLeaderboard(pin, session, finished: true);
                break;
        }
    }

    // Player: join a session in lobby
    [AllowAnonymous]
    public async Task JoinGame(string pin, string nickname)
    {
        if (!RateLimitDisabled && !JoinLimiter.TryAcquire(Context.ConnectionId))
        { await SendError("Too many attempts, slow down"); return; }

        var result = _gameService.JoinSession(pin, Context.ConnectionId, nickname);
        if (!result.Success) { await SendError(result.Error!); return; }

        await Groups.AddToGroupAsync(Context.ConnectionId, pin);
        var session = _gameService.GetSession(pin)!;
        await Clients.Caller.SendAsync("JoinedGame", pin, nickname);
        await _hubContext.Clients.Group(pin).SendAsync("PlayerJoined", nickname, session.Players.Count);
    }

    // Player: submit answer
    [AllowAnonymous]
    public async Task SubmitAnswer(string pin, int optionIndex)
    {
        if (!RateLimitDisabled && !SubmitLimiter.TryAcquire(Context.ConnectionId))
        { await SendError("Too many attempts, slow down"); return; }

        var result = _gameService.SubmitAnswer(pin, Context.ConnectionId, optionIndex);
        if (!result.Success) { await SendError(result.Error!); return; }

        await Clients.Caller.SendAsync("AnswerAccepted");

        var ansSession = _gameService.GetSession(pin);
        if (ansSession != null)
        {
            int answered = ansSession.Players.Values.Count(p => p.HasAnswered);
            await _hubContext.Clients.Group(pin).SendAsync("AnswerCountUpdated", answered);
        }

        if (_gameService.AllPlayersAnswered(pin))
        {
            _timerService.Cancel(pin);
            await EndQuestionAndBroadcast(pin);
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        JoinLimiter.Forget(Context.ConnectionId);
        SubmitLimiter.Forget(Context.ConnectionId);

        var pin = _gameService.FindPinByConnection(Context.ConnectionId);
        if (pin != null)
        {
            var session = _gameService.GetSession(pin);
            if (session?.HostConnectionId == Context.ConnectionId)
            {
                session.HostConnectionId = null;
                await _hubContext.Clients.Group(pin).SendAsync("HostDisconnected");
            }
            else if (session != null && session.Players.TryGetValue(Context.ConnectionId, out var player))
            {
                _gameService.RemovePlayer(Context.ConnectionId, pin);
                await _hubContext.Clients.Group(pin).SendAsync("PlayerLeft", player.Nickname, session.Players.Count);
            }
        }
        await base.OnDisconnectedAsync(exception);
    }

    [Authorize]
    public async Task HostJoin(string pin)
    {
        var session = _gameService.GetSession(pin);
        if (session == null) { await SendError("Game not found"); return; }
        if (session.HostConnectionId != null && session.HostConnectionId != Context.ConnectionId)
        { await SendError("Game already has a host"); return; }

        session.HostConnectionId = Context.ConnectionId;
        await Groups.AddToGroupAsync(Context.ConnectionId, pin);
        await Clients.Caller.SendAsync("HostRejoined", (int)session.Phase, session.CurrentIndex, session.SecondsLeft);
        if (session.Phase == GamePhase.ShowQuestion)
            await ResendCurrentQuestion(session);
        await _hubContext.Clients.Group(pin).SendAsync("HostRejoined");
    }

    // --- helpers ---

    private bool IsHost(string pin)
    {
        var session = _gameService.GetSession(pin);
        return session?.HostConnectionId == Context.ConnectionId;
    }

    private async Task SendQuestionToGroup(string pin, GameSession session)
    {
        var q = session.Quiz.Questions[session.CurrentIndex];
        var payload = new QuestionPayload(
            session.CurrentIndex,
            session.Quiz.Questions.Count,
            q.Text,
            q.Options.Select((o, i) => new OptionDto(i, o.Text)).ToList(),
            q.TimeLimitSec);
        await _hubContext.Clients.Group(pin).SendAsync("QuestionStarted", payload);

        _timerService.StartTimer(pin, q.TimeLimitSec,
            onTick: async secsLeft =>
            {
                session.SecondsLeft = secsLeft;
                await _hubContext.Clients.Group(pin).SendAsync("TimerTick", secsLeft);
            },
            onExpired: () => EndQuestionAndBroadcast(pin));
    }

    private async Task EndQuestionAndBroadcast(string pin)
    {
        var session = _gameService.EndQuestion(pin);
        if (session == null) return; // already transitioned (race guard)

        var q = session.Quiz.Questions[session.CurrentIndex];
        int correctIndex = q.Options.FindIndex(o => o.IsCorrect);
        var scores = session.Players.Values
            .OrderByDescending(p => p.TotalScore)
            .Select(p => new ScoreEntry(p.Nickname, p.TotalScore))
            .ToList();

        var answerCounts = Enumerable.Range(0, q.Options.Count)
            .Select(i => session.Answers.Values.Count(a => a.OptionIndex == i))
            .ToArray();
        await _hubContext.Clients.Group(pin).SendAsync("QuestionEnded", correctIndex, scores, answerCounts);
    }

    private async Task ResendCurrentQuestion(GameSession session)
    {
        var q = session.Quiz.Questions[session.CurrentIndex];
        var payload = new QuestionPayload(
            session.CurrentIndex,
            session.Quiz.Questions.Count,
            q.Text,
            q.Options.Select((o, i) => new OptionDto(i, o.Text)).ToList(),
            q.TimeLimitSec);
        await Clients.Caller.SendAsync("QuestionStarted", payload);
    }

    private async Task BroadcastLeaderboard(string pin, GameSession session, bool finished)
    {
        var leaderboard = session.Players.Values
            .OrderByDescending(p => p.TotalScore)
            .Select((p, i) => new LeaderEntry(i + 1, p.Nickname, p.TotalScore))
            .ToList();

        var ev = finished ? "GameFinished" : "LeaderboardUpdate";
        await _hubContext.Clients.Group(pin).SendAsync(ev, leaderboard);
    }

    private Task SendError(string message) =>
        Clients.Caller.SendAsync("Error", message);
}
