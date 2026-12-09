using System.Globalization;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using Microsoft.EntityFrameworkCore;

namespace CustomerImport.Infrastructure.Persistence;

public sealed class ImportJobRepository(AppDbContext db) : IImportJobRepository
{
    // EF reads a scalar query from a column named "Value". The sequence hands out each number once, also across
    // concurrent requests and Api instances, so two jobs never share a number.
    private const string NextJobNumberSql = $"SELECT nextval('{AppDbContext.JobNumberSequence}') AS \"Value\"";

    public async Task<string> NextJobNumberAsync(DateTimeOffset now, CancellationToken ct)
    {
        var next = await db.Database.SqlQueryRaw<long>(NextJobNumberSql).SingleAsync(ct);
        return string.Create(CultureInfo.InvariantCulture, $"IMP-{now.UtcDateTime:yyyyMMdd}-{next:D6}");
    }

    public async Task AddAsync(ImportJob job, CancellationToken ct)
    {
        db.ImportJobs.Add(job);
        await db.SaveChangesAsync(ct);
    }

    public Task<ImportJob?> FindAsync(Guid id, CancellationToken ct) =>
        db.ImportJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct);

    public async Task<PagedResult<ImportJob>> ListAsync(ImportListFilter filter, CancellationToken ct)
    {
        var query = db.ImportJobs.AsNoTracking();
        if (filter.Status is { } status)
        {
            query = query.Where(j => j.Status == status);
        }

        if (filter.UploadedBy is { } uploadedBy)
        {
            query = query.Where(j => j.UploadedBy == uploadedBy);
        }

        var totalCount = await query.LongCountAsync(ct);

        // Newest first, served by ix_import_jobs_uploaded (all jobs) or ix_import_jobs_owner (one user's jobs).
        // The id breaks ties between jobs with the same uploaded_at, so a job never shows up on two pages.
        var items = await query
            .OrderByDescending(j => j.UploadedAt)
            .ThenByDescending(j => j.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);

        return new PagedResult<ImportJob>(items, filter.Page, filter.PageSize, totalCount);
    }
}
