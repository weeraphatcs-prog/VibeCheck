using KahootClone.Data;
using KahootClone.Data.Entities;
using KahootClone.Models;
using Microsoft.EntityFrameworkCore;

namespace KahootClone.Services;

public class QuizRepository : IQuizRepository
{
    private readonly AppDbContext _db;

    public QuizRepository(AppDbContext db) => _db = db;

    public async Task<Quiz> CreateAsync(string title, IEnumerable<QuizQuestionDto> questions, CancellationToken ct = default)
    {
        var list = ValidateAndMaterialize(title, questions);

        var entity = new QuizEntity { Title = title };
        for (int qi = 0; qi < list.Count; qi++)
        {
            var qDto = list[qi];
            var q = new QuestionEntity
            {
                Text = qDto.Text,
                TimeLimitSec = qDto.TimeLimitSec,
                Points = qDto.Points,
                Order = qi,
            };
            for (int oi = 0; oi < qDto.Options.Count; oi++)
            {
                var oDto = qDto.Options[oi];
                q.Options.Add(new OptionEntity { Text = oDto.Text, IsCorrect = oDto.IsCorrect, Order = oi });
            }
            entity.Questions.Add(q);
        }

        _db.Quizzes.Add(entity);
        await _db.SaveChangesAsync(ct);
        return Map(entity);
    }

    public async Task<Quiz> UpdateAsync(Guid id, string title, IEnumerable<QuizQuestionDto> questions, CancellationToken ct = default)
    {
        var entity = await _db.Quizzes
            .Include(q => q.Questions).ThenInclude(q => q.Options)
            .FirstOrDefaultAsync(q => q.Id == id, ct)
            ?? throw new ArgumentException("Quiz not found");

        var list = ValidateAndMaterialize(title, questions);

        entity.Title = title;
        entity.UpdatedAt = DateTime.UtcNow;

        _db.Questions.RemoveRange(entity.Questions);
        entity.Questions.Clear();

        for (int qi = 0; qi < list.Count; qi++)
        {
            var qDto = list[qi];
            var q = new QuestionEntity
            {
                Text = qDto.Text,
                TimeLimitSec = qDto.TimeLimitSec,
                Points = qDto.Points,
                Order = qi,
            };
            for (int oi = 0; oi < qDto.Options.Count; oi++)
            {
                var oDto = qDto.Options[oi];
                q.Options.Add(new OptionEntity { Text = oDto.Text, IsCorrect = oDto.IsCorrect, Order = oi });
            }
            entity.Questions.Add(q);
        }

        await _db.SaveChangesAsync(ct);
        return Map(entity);
    }

    public async Task<Quiz?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.Quizzes
            .AsNoTracking()
            .Include(q => q.Questions.OrderBy(qq => qq.Order))
                .ThenInclude(q => q.Options.OrderBy(oo => oo.Order))
            .FirstOrDefaultAsync(q => q.Id == id, ct);
        return entity == null ? null : Map(entity);
    }

    public async Task<IReadOnlyList<Quiz>> ListAsync(CancellationToken ct = default)
    {
        var entities = await _db.Quizzes
            .AsNoTracking()
            .Include(q => q.Questions.OrderBy(qq => qq.Order))
                .ThenInclude(q => q.Options.OrderBy(oo => oo.Order))
            .OrderByDescending(q => q.CreatedAt)
            .ToListAsync(ct);
        return entities.Select(Map).ToList();
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.Quizzes.FindAsync(new object[] { id }, ct);
        if (entity == null) return false;
        _db.Quizzes.Remove(entity);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    private static List<QuizQuestionDto> ValidateAndMaterialize(string title, IEnumerable<QuizQuestionDto> questions)
    {
        if (title.Length > GameConstants.MaxQuizTitleLength)
            throw new ArgumentException($"Title max {GameConstants.MaxQuizTitleLength} chars");

        var list = questions.ToList();
        if (list.Count == 0)
            throw new ArgumentException("Quiz must have at least 1 question");

        foreach (var q in list)
        {
            if (q.Options.Count(o => o.IsCorrect) != 1)
                throw new ArgumentException($"Question '{q.Text}' must have exactly 1 correct answer");
            if (q.Options.Count < GameConstants.MinOptionsPerQuestion || q.Options.Count > GameConstants.MaxOptionsPerQuestion)
                throw new ArgumentException($"Question must have {GameConstants.MinOptionsPerQuestion}-{GameConstants.MaxOptionsPerQuestion} options");
        }
        return list;
    }

    private static Quiz Map(QuizEntity e) => new()
    {
        Id = e.Id,
        Title = e.Title,
        CreatedAt = e.CreatedAt,
        Questions = e.Questions
            .OrderBy(q => q.Order)
            .Select(q => new QuizQuestion
            {
                Text = q.Text,
                TimeLimitSec = q.TimeLimitSec,
                Points = q.Points,
                Options = q.Options.OrderBy(o => o.Order).Select(o => new QuizOption(o.Text, o.IsCorrect)).ToList(),
            })
            .ToList(),
    };
}
