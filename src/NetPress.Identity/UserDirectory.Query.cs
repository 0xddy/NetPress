using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;

namespace NetPress.Identity;

public sealed partial class UserDirectory
{
    /// <inheritdoc />
    public async Task<UserPage> QueryAsync(UserQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, UserQuery.MaxPageSize);
        var filtered = BuildFilteredQuery(query);
        var ordered = query.OrderByNumber is { } numberOrder
            ? OrderByNumber(filtered, numberOrder)
            : ApplyOrder(filtered, query.Order);

        if (page == 1)
        {
            // 第 1 页未满页时总数即行数，免去一次多余的 COUNT(*) 往返。
            var firstRows = await ordered.Take(size).ToListAsync(cancellationToken);
            if (firstRows.Count == 0)
            {
                return new UserPage([], page, size, 0);
            }

            if (query.OrderByNumber is not null)
            {
                EnsureDistinctUsers(firstRows);
            }

            var firstTotal = firstRows.Count < size ? firstRows.Count : await filtered.CountAsync(cancellationToken);
            var firstRoles = await RolesForAsync([.. firstRows.Select(static r => r.Account.Id)], cancellationToken);
            return new UserPage([.. firstRows.Select(r => Map(r.Account, r.Profile, firstRoles.GetValueOrDefault(r.Account.Id) ?? []))], page, size, firstTotal);
        }

        var total = await filtered.CountAsync(cancellationToken);
        var skip = (long)(page - 1) * size;
        if (skip >= total)
        {
            return new UserPage([], page, size, total);
        }

        var rows = await ordered.Skip((int)skip).Take(size).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return new UserPage([], page, size, total);
        }

        if (query.OrderByNumber is not null)
        {
            EnsureDistinctUsers(rows);
        }

        var roles = await RolesForAsync([.. rows.Select(static r => r.Account.Id)], cancellationToken);
        return new UserPage([.. rows.Select(r => Map(r.Account, r.Profile, roles.GetValueOrDefault(r.Account.Id) ?? []))], page, size, total);
    }

    /// <inheritdoc />
    public Task<int> CountAsync(UserQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return BuildFilteredQuery(query).CountAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, int>> CountByRoleAsync(IReadOnlyList<Role> roles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if (roles.Count == 0)
        {
            return new Dictionary<long, int>();
        }

        var grouped = await (
            from membership in _db.UserRoles.AsNoTracking()
            join profile in _db.UserProfiles.AsNoTracking() on membership.UserId equals profile.UserId
            group membership by membership.RoleId into g
            select new { RoleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(static x => x.RoleId, static x => x.Count, cancellationToken);

        var result = new Dictionary<long, int>(roles.Count);
        foreach (var role in roles)
        {
            result[role.Id] = grouped.GetValueOrDefault(role.Id);
        }

        return result;
    }

    private IQueryable<UserQueryRow> BuildFilteredQuery(UserQuery query)
    {
        var source = _db.Users.AsNoTracking()
            .Join(_db.UserProfiles.AsNoTracking(), static u => u.Id, static p => p.UserId, static (u, p) => new UserQueryRow { Account = u, Profile = p });

        if (query.Ids.Count > 0)
        {
            var ids = query.Ids;
            source = source.Where(x => ids.Contains(x.Account.Id));
        }

        if (query.ExcludeIds.Count > 0)
        {
            var excluded = query.ExcludeIds;
            source = source.Where(x => !excluded.Contains(x.Account.Id));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var text = query.Search.Trim();
            var pattern = "%" + DatabaseDialect.EscapeLike(text.ToLowerInvariant()) + "%";
            if (text.All(char.IsAsciiDigit)
                && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var uid)
                && uid > 0)
            {
                source = source.Where(x => x.Account.Id == uid
                    || EF.Functions.Like(ContentSearchFunctions.Fold(x.Account.UserName)!, pattern, DatabaseDialect.LikeEscape)
                    || EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape)
                    || EF.Functions.Like(ContentSearchFunctions.Fold(x.Account.Email)!, pattern, DatabaseDialect.LikeEscape));
            }
            else
            {
                source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Account.UserName)!, pattern, DatabaseDialect.LikeEscape)
                    || EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape)
                    || EF.Functions.Like(ContentSearchFunctions.Fold(x.Account.Email)!, pattern, DatabaseDialect.LikeEscape));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.DisplayNameSearch))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.DisplayNameSearch.Trim().ToLowerInvariant()) + "%";
            source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (!string.IsNullOrWhiteSpace(query.PublicNameSearch))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.PublicNameSearch.Trim().ToLowerInvariant()) + "%";
            source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.Slug)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (query.Roles.Count > 0)
        {
            var names = query.Roles;
            var roleIds = _db.Roles.Where(r => names.Contains(r.Name!)).Select(static r => r.Id);
            source = source.Where(x => _db.UserRoles.Any(ur => ur.UserId == x.Account.Id && roleIds.Contains(ur.RoleId)));
        }

        if (query.Role is { } role)
        {
            var roleIds = _db.Roles.Where(r => r.Name == role).Select(static r => r.Id);
            source = source.Where(x => _db.UserRoles.Any(ur => ur.UserId == x.Account.Id && roleIds.Contains(ur.RoleId)));
        }

        foreach (var filter in query.RelationalFilters)
        {
            ArgumentNullException.ThrowIfNull(filter);
            ArgumentNullException.ThrowIfNull(filter.UserIdQuery);
            var matches = _db.Database.SqlQuery<UserFilterValue>(filter.UserIdQuery);
            source = filter.Exclude
                ? source.Where(x => !matches.Any(m => m.UserId == x.Account.Id))
                : source.Where(x => matches.Any(m => m.UserId == x.Account.Id));
        }

        return source;
    }

    private static IQueryable<UserQueryRow> ApplyOrder(IQueryable<UserQueryRow> source, UserOrder order) => order switch
    {
        UserOrder.UserName => source.OrderBy(static x => x.Account.UserName).ThenBy(static x => x.Account.Id),
        UserOrder.UserNameDescending => source.OrderByDescending(static x => x.Account.UserName).ThenByDescending(static x => x.Account.Id),
        UserOrder.IdAscending => source.OrderBy(static x => x.Account.Id),
        UserOrder.IdDescending => source.OrderByDescending(static x => x.Account.Id),
        UserOrder.CreatedAscending => source.OrderBy(static x => x.Profile.CreatedAt).ThenBy(static x => x.Account.Id),
        UserOrder.CreatedDescending => source.OrderByDescending(static x => x.Profile.CreatedAt).ThenByDescending(static x => x.Account.Id),
        UserOrder.LastLoginAscending => source
            .OrderBy(static x => x.Profile.LastLoginAt == null ? 1 : 0)
            .ThenBy(static x => x.Profile.LastLoginAt)
            .ThenBy(static x => x.Account.Id),
        UserOrder.LastLoginDescending => source
            .OrderBy(static x => x.Profile.LastLoginAt == null ? 1 : 0)
            .ThenByDescending(static x => x.Profile.LastLoginAt)
            .ThenByDescending(static x => x.Account.Id),
        _ => source.OrderBy(static x => x.Profile.DisplayName).ThenBy(static x => x.Account.Id),
    };

    private IQueryable<UserQueryRow> OrderByNumber(IQueryable<UserQueryRow> source, UserNumericOrder order)
    {
        ArgumentNullException.ThrowIfNull(order.Projection);
        var values = _db.Database.SqlQuery<UserNumberOrderValue>(order.Projection);
        var joined = source.LeftJoin(
            values,
            static row => row.Account.Id,
            static value => value.UserId,
            static (row, value) => new
            {
                Row = row,
                Number = value!.Value,
            });
        var ranked = joined.OrderBy(static pair => pair.Number == null ? 1 : 0);
        ranked = order.Descending
            ? ranked.ThenByDescending(static pair => pair.Number)
            : ranked.ThenBy(static pair => pair.Number);
        return ranked.ThenBy(static pair => pair.Row.Account.Id).Select(static pair => pair.Row);
    }

    private static void EnsureDistinctUsers(IReadOnlyList<UserQueryRow> rows)
    {
        if (rows.Count <= 1)
        {
            return;
        }

        var seen = new HashSet<long>(rows.Count);
        foreach (var row in rows)
        {
            if (!seen.Add(row.Account.Id))
            {
                throw new InvalidOperationException($"UserNumericOrder 投影必须为每个 user_id 返回最多一行，检测到重复用户 {row.Account.Id}。");
            }
        }
    }

    private sealed class UserQueryRow
    {
        public required UserRecord Account { get; init; }

        public required UserProfileRecord Profile { get; init; }
    }

    private sealed class UserFilterValue
    {
        [Column("user_id")]
        public long UserId { get; set; }
    }

    private sealed class UserNumberOrderValue
    {
        [Column("user_id")]
        public long UserId { get; set; }

        [Column("sort_value")]
        public long? Value { get; set; }
    }
}
