namespace KahootClone.Hubs;

// A.11 rule 8: typed server-side contract. Client → Server methods.
// Scaffold — GameHub will implement incrementally across Phase A.5 + later phases.
public interface IGameHub
{
    Task HostCreateSession(Guid quizId);
    Task HostJoin(string pin);
    Task StartGame(string pin);
    Task NextStep(string pin);
    Task JoinGame(string pin, string nickname);
    Task SubmitAnswer(string pin, int optionIndex);
}
