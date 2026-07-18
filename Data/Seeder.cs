using KahootClone.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace KahootClone.Data;

public static class Seeder
{
    public const string DemoQuizTitle = "Demo Quiz";

    public static async Task SeedAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (await db.Quizzes.AnyAsync(q => q.Title == DemoQuizTitle, ct)) return;

        var quiz = new QuizEntity { Title = DemoQuizTitle };
        quiz.Questions.Add(BuildQuestion(0, "What is 2 + 2?", 15, new[]
        {
            ("3", false), ("4", true), ("5", false), ("6", false),
        }));
        quiz.Questions.Add(BuildQuestion(1, "Capital of France?", 20, new[]
        {
            ("London", false), ("Berlin", false), ("Paris", true), ("Madrid", false),
        }));
        quiz.Questions.Add(BuildQuestion(2, "Which language runs natively in browsers?", 20, new[]
        {
            ("Python", false), ("Java", false), ("C#", false), ("JavaScript", true),
        }));

        db.Quizzes.Add(quiz);
        await db.SaveChangesAsync(ct);
    }

    private static QuestionEntity BuildQuestion(int order, string text, int timeSec, (string Text, bool IsCorrect)[] opts)
    {
        var q = new QuestionEntity { Text = text, TimeLimitSec = timeSec, Order = order };
        for (int i = 0; i < opts.Length; i++)
            q.Options.Add(new OptionEntity { Text = opts[i].Text, IsCorrect = opts[i].IsCorrect, Order = i });
        return q;
    }
}
