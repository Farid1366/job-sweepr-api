using JobSweepr.Domain;
using MediatR;
using FluentValidation;

namespace JobSweepr.Application;

public sealed record Link(string Id, string Url, DateTime? Modified = null);
public interface IJobSource
{
    string Name { get; }
    IAsyncEnumerable<Link> Discover(CancellationToken ct);
    Task<Job?> Read(Link link, CancellationToken ct);
}

public record Page(IReadOnlyList<Job> Items, int Total, int PageSize);
public record FindJobs(Filters Filters, int Page = 1, bool GroupDuplicates = false) : IRequest<Page>;
public record EditJob(long Id, bool Bookmark, bool Hidden, string Status, string Tags, string Notes) : IRequest<Job?>;

public interface IJobRepository
{
    Task<Page> List(FindJobs query, CancellationToken ct);
    Task<Job?> Get(long id, CancellationToken ct);
}
public interface IUnitOfWork { Task<int> SaveChangesAsync(CancellationToken ct); }

public sealed class FindHandler(IJobRepository jobs) : IRequestHandler<FindJobs, Page>
{
    public Task<Page> Handle(FindJobs query, CancellationToken ct) => jobs.List(query, ct);
}

public sealed class EditValidator : AbstractValidator<EditJob>
{
    public EditValidator()
    {
        RuleFor(x => x.Status).Must(s => s is "" or "applied" or "interview" or "offered" or "rejected");
        RuleFor(x => x.Notes).NotNull().MaximumLength(30000);
        RuleFor(x => x.Tags).NotNull().MaximumLength(500);
    }
}

public sealed class EditHandler(IJobRepository jobs, IUnitOfWork unit, IValidator<EditJob> validator) : IRequestHandler<EditJob, Job?>
{
    public async Task<Job?> Handle(EditJob edit, CancellationToken ct)
    {
        await validator.ValidateAndThrowAsync(edit, ct);
        var job = await jobs.Get(edit.Id, ct);
        if (job is null) return null;
        job.Bookmark = edit.Bookmark;
        job.Hidden = edit.Hidden;
        job.Status = edit.Status;
        job.Tags = edit.Tags.Trim();
        job.Notes = edit.Notes;
        await unit.SaveChangesAsync(ct);
        return job;
    }
}
