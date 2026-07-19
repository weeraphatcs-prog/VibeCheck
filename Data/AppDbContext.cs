using KahootClone.Data.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace KahootClone.Data;

public class AppDbContext : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>
{
    public AppDbContext(DbContextOptions<AppDbContext> opts) : base(opts) { }

    public DbSet<QuizEntity> Quizzes => Set<QuizEntity>();
    public DbSet<QuestionEntity> Questions => Set<QuestionEntity>();
    public DbSet<OptionEntity> Options => Set<OptionEntity>();
    public DbSet<GameHistoryEntity> GameHistories => Set<GameHistoryEntity>();
    public DbSet<PlayerResultEntity> PlayerResults => Set<PlayerResultEntity>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        base.OnModelCreating(mb);

        mb.Entity<QuizEntity>(b =>
        {
            b.HasIndex(q => q.OwnerId);
            b.HasMany(q => q.Questions)
                .WithOne(q => q.Quiz)
                .HasForeignKey(q => q.QuizId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        mb.Entity<QuestionEntity>(b =>
        {
            b.HasMany(q => q.Options)
                .WithOne(o => o.Question)
                .HasForeignKey(o => o.QuestionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        mb.Entity<GameHistoryEntity>(b =>
        {
            b.HasIndex(h => h.QuizId);
            b.Property(h => h.QuizSnapshotJson).HasColumnType("jsonb");
            b.HasMany(h => h.Results)
                .WithOne(r => r.GameHistory)
                .HasForeignKey(r => r.GameHistoryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        mb.Entity<PlayerResultEntity>(b =>
        {
            b.HasIndex(r => new { r.GameHistoryId, r.PlayerId });
        });
    }
}
