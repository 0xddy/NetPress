using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    private static IQueryable<IContentRow> OrderByNumber(NetPressDbContext database, IQueryable<IContentRow> rows, ContentNumericOrder order)
    {
        var values = database.Database.SqlQuery<NumberOrderValue>(order.Projection);
        var publicOnly = order.PublicOnly;
        var joined = rows.LeftJoin(values, row => row.Id, value => value.ContentId, (row, value) => new
        {
            Row = row,
            Number = (!publicOnly || row.Status == ContentStatus.Published && EF.Property<string?>(row, nameof(ContentRecord.Password)) == null)
                && (value!.ContentVersion == null || value.ContentVersion == EF.Property<int>(row, nameof(ContentRecord.Version)))
                ? value.Value : null,
        });
        var ranked = joined.OrderBy(static pair => pair.Number == null);
        ranked = order.Descending ? ranked.ThenByDescending(static pair => pair.Number) : ranked.ThenBy(static pair => pair.Number);
        return ranked.ThenByDescending(static pair => pair.Row.PublishedAt ?? pair.Row.CreatedAt).ThenByDescending(static pair => pair.Row.Id)
            .Select(static pair => pair.Row);
    }

    private sealed class NumberOrderValue
    {
        [Column("content_id")]
        public long ContentId { get; set; }

        [Column("content_version")]
        public int? ContentVersion { get; set; }

        [Column("sort_value")]
        public long? Value { get; set; }
    }
}
