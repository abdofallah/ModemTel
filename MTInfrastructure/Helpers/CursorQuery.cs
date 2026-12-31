using MongoDB.Bson;
using MongoDB.Driver;
using System.Linq.Expressions;

namespace MTInfrastructure.Helpers
{
    public record CursorPage<T>(List<T> Items, string? NextCursor);

    public class CursorQuery
    {
        private const int MaxLimit = 1000;

        private readonly DateTime? _since;
        private readonly DateTime? _beforeTime;
        private readonly string? _beforeId;

        private CursorQuery(int limit, bool isUsed, DateTime? since, DateTime? beforeTime, string? beforeId)
        {
            Limit = limit;
            IsUsed = isUsed;
            _since = since;
            _beforeTime = beforeTime;
            _beforeId = beforeId;
        }

        public static CursorQuery Default { get; } = new CursorQuery(100, false, null, null, null);

        public int Limit { get; }
        public bool IsUsed { get; }
        public int RowsToRead => IsUsed ? Limit + 1 : Limit;

        public static (CursorQuery? Query, string? Code, string? Message) Create(string? since, string? cursor, int limit)
        {
            bool isUsed = !string.IsNullOrWhiteSpace(since) || !string.IsNullOrWhiteSpace(cursor);
            if (!isUsed) return (new CursorQuery(limit, false, null, null, null), null, null);

            if (limit is < 1 or > MaxLimit) return (null, "INVALID_LIMIT", $"With since or cursor, limit must be from 1 to {MaxLimit}");
            if (!HistoryFilters.TryParseDates(since, null, out var sinceUtc, out _)) return (null, "INVALID_SINCE", "Enter a valid date and time for since");
            if (!HistoryFilters.TryParseLogCursor(cursor?.Trim(), out var time, out var id) || (id != null && !ObjectId.TryParse(id, out _)))
            {
                return (null, "INVALID_CURSOR", "Use the nextCursor of the answer before");
            }
            return (new CursorQuery(limit, true, sinceUtc, time, id), null, null);
        }

        public FilterDefinition<T> CreateFilter<T>(Expression<Func<T, DateTime>> time, Expression<Func<T, string>> id)
        {
            var builder = Builders<T>.Filter;
            var filter = builder.Empty;
            if (_since is DateTime since) filter &= builder.Gte(time, since);
            if (_beforeTime is DateTime before) filter &= builder.Lt(time, before) | (builder.Eq(time, before) & builder.Lt(id, _beforeId!));
            return filter;
        }

        public CursorPage<TResult> CreatePage<T, TResult>(List<T> rows, Func<T, DateTime> time, Func<T, string> id, Func<T, TResult> map)
        {
            bool hasMore = IsUsed && rows.Count > Limit;
            var shown = hasMore ? rows.Take(Limit).ToList() : rows;
            return new CursorPage<TResult>(shown.Select(map).ToList(), hasMore ? HistoryFilters.CreateLogCursor(time(shown[^1]), id(shown[^1])) : null);
        }
    }
}
