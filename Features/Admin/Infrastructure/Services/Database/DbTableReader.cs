using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Services.Database;

/// Search, sort and paging over a table only known at run time.
internal interface IDbTableReader
{
    Task<int> CountAsync();
    Task<IReadOnlyList<object>> AllAsync();
    Task<AdminPagedResponse<object>> PageAsync(string? search, string? sort, bool desc, int page, int pageSize);

    static IDbTableReader For(AppDbContext dbContext, DbTable table) =>
        (IDbTableReader)Activator.CreateInstance(typeof(DbTableReader<>).MakeGenericType(table.Entity.ClrType), dbContext, table)!;
}

internal sealed class DbTableReader<TEntity>(AppDbContext dbContext, DbTable table) : IDbTableReader where TEntity : class
{
    private static readonly string[] NewestFirst = ["CreatedAt", "SentAt", "ExpiresAt"];
    private readonly ParameterExpression _row = Expression.Parameter(typeof(TEntity), "row");

    public Task<int> CountAsync() => dbContext.Set<TEntity>().CountAsync();

    public async Task<IReadOnlyList<object>> AllAsync() => await dbContext.Set<TEntity>().ToListAsync();

    public Task<AdminPagedResponse<object>> PageAsync(string? search, string? sort, bool desc, int page, int pageSize)
    {
        var query = dbContext.Set<TEntity>().AsNoTracking();
        // Postgres text can't hold NUL, and errors on it rather than finding nothing.
        var term = search?.Replace("\0", string.Empty).Trim();
        if (!string.IsNullOrEmpty(term)) query = query.Where(Matches(term));

        return AdminPaging.ToPagedAsync(Order(query, sort, desc), page, pageSize, object (e) => e);
    }

    /// Text columns containing the term, enum columns whose value's name contains it, and, when
    /// the term is an id, any id column equal to it. Secret columns are never searched:
    /// matching on them would let their contents be guessed piece by piece.
    private Expression<Func<TEntity, bool>> Matches(string term)
    {
        var lowered = Expression.Constant(term.ToLower());
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        var toLower = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;
        var isId = Guid.TryParse(term, out var id);

        var conditions = new List<Expression>();
        foreach (var column in table.Columns.Where(c => !c.IsSecret))
        {
            var member = Member(column);
            if (column.Type == typeof(string))
            {
                var text = Expression.Coalesce(member, Expression.Constant(string.Empty));
                conditions.Add(Expression.Call(Expression.Call(text, toLower), contains, lowered));
            }
            else if (column.Type == typeof(Guid) && isId)
            {
                conditions.Add(Expression.Equal(member, Expression.Constant(id, member.Type)));
            }
            else if (column.Type.IsEnum)
            {
                conditions.AddRange(Enum.GetNames(column.Type)
                    .Where(n => n.Contains(term, StringComparison.OrdinalIgnoreCase))
                    .Select(n => Expression.Equal(member, Expression.Constant(Enum.Parse(column.Type, n), member.Type))));
            }
        }

        var body = conditions.Count == 0 ? Expression.Constant(false) : conditions.Aggregate(Expression.OrElse);
        return Expression.Lambda<Func<TEntity, bool>>(body, _row);
    }

    private IQueryable<TEntity> Order(IQueryable<TEntity> query, string? sort, bool desc)
    {
        var column = sort is null ? null : table.Find(sort);
        if (column is null || column.IsSecret || column.Kind == "list")
        {
            column = NewestFirst.Select(table.Find).FirstOrDefault(c => c is not null);
            desc = column is not null;
        }

        var columns = table.Columns.Where(c => c.IsKey && c != column).ToList(); // ties broken by key, so pages never overlap
        if (column is not null) columns.Insert(0, column);

        for (var i = 0; i < columns.Count; i++)
        {
            var method = (i, desc && columns[i] == column) switch
            {
                (0, true) => nameof(Queryable.OrderByDescending),
                (0, false) => nameof(Queryable.OrderBy),
                (_, true) => nameof(Queryable.ThenByDescending),
                _ => nameof(Queryable.ThenBy)
            };
            var member = Member(columns[i]);
            query = query.Provider.CreateQuery<TEntity>(Expression.Call(
                typeof(Queryable), method, [typeof(TEntity), member.Type],
                query.Expression, Expression.Quote(Expression.Lambda(member, _row))));
        }

        return query;
    }

    private MemberExpression Member(DbColumn column) =>
        Expression.Property(column.Owner is null ? _row : Expression.Property(_row, column.Owner), column.Property.PropertyInfo!);
}
