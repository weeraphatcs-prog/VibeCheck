namespace KahootClone.Hubs;

// A.11 rule 8: typed server → client push contract. Compile-time enforcement
// once GameHub inherits Hub<IGameHubClient> (deferred to A.5 refactor).
public interface IGameHubClient
{
    Task SessionCreated(string pin, string quizTitle, Guid quizId);
    Task GameStarted();
    Task QuestionStarted(QuestionPayload payload);
    Task QuestionEnded(int correctIndex, List<ScoreEntry> scores, int[] answerCounts);
    Task TimerTick(int secondsLeft);
    Task AnswerAccepted();
    Task AnswerCountUpdated(int answered);
    Task JoinedGame(string pin, string nickname);
    Task PlayerJoined(string nickname, int playerCount);
    Task PlayerLeft(string nickname, int playerCount);
    Task LeaderboardUpdate(List<LeaderEntry> leaderboard);
    Task GameFinished(List<LeaderEntry> leaderboard);
    Task HostRejoined(int phase = 0, int currentIndex = 0, int secondsLeft = 0);
    Task HostDisconnected();
    Task Error(string message);
}
