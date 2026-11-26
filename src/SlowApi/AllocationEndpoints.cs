using System.Buffers;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SlowApi.Data;

namespace SlowApi;

public readonly record struct ExportRow(int Id, int TotalCents);

/// <summary>Cause 6: allocations in a hot path. Exports the latest orders as CSV, three ways.</summary>
public static class AllocationEndpoints
{
    public const int ExportRows = 2_000;
    public const string Header = "Id,Total\n";

    public static Task<List<ExportRow>> LoadRowsAsync(ShopDb db) =>
        db.Orders.AsNoTracking()
            .OrderByDescending(o => o.Id)
            .Take(ExportRows)
            .Select(o => new ExportRow(o.Id, o.TotalCents))
            .ToListAsync();

    /// <summary>
    /// Bad: each += copies the whole text built so far into a new string, and string.Format boxes
    /// both numbers. The decimal also follows the server culture: "12,34" on a Spanish server.
    /// </summary>
    public static string BuildWithConcatenation(List<ExportRow> rows)
    {
        string csv = Header;
        foreach (ExportRow row in rows)
        {
            csv += string.Format("{0},{1}\n", row.Id, row.TotalCents / 100m);
        }
        return csv;
    }

    /// <summary>Good: one growing buffer, no boxing, and a fixed (invariant) number format.</summary>
    public static string BuildWithStringBuilder(List<ExportRow> rows)
    {
        var csv = new StringBuilder(Header, capacity: Header.Length + rows.Count * 16);
        foreach (ExportRow row in rows)
        {
            csv.Append(CultureInfo.InvariantCulture, $"{row.Id},{row.TotalCents / 100m}\n");
        }
        return csv.ToString();
    }

    /// <summary>
    /// Good, without the final string: numbers are formatted straight into a rented byte buffer
    /// (a Span over an ArrayPool array) and written to the response in chunks.
    /// </summary>
    public static async Task WriteWithPooledBufferAsync(List<ExportRow> rows, Stream body, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int used = Encoding.ASCII.GetBytes(Header, buffer);
            foreach (ExportRow row in rows)
            {
                // A row needs at most 11 + 1 + 12 + 1 bytes (int.MinValue for both numbers);
                // flush first if it may not fit.
                if (buffer.Length - used < 32)
                {
                    await body.WriteAsync(buffer.AsMemory(0, used), cancellationToken);
                    used = 0;
                }
                used += FormatRow(row, buffer.AsSpan(used));
            }
            await body.WriteAsync(buffer.AsMemory(0, used), cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Writes "id,total\n" as ASCII into the span and returns the bytes used.</summary>
    public static int FormatRow(ExportRow row, Span<byte> destination)
    {
        row.Id.TryFormat(destination, out int written, provider: CultureInfo.InvariantCulture);
        destination[written++] = (byte)',';
        (row.TotalCents / 100m).TryFormat(destination[written..], out int totalBytes, provider: CultureInfo.InvariantCulture);
        written += totalBytes;
        destination[written++] = (byte)'\n';
        return written;
    }

    public static void MapAllocationEndpoints(this WebApplication app)
    {
        app.MapGet("/bad/export", async (ShopDb db) =>
            Results.Text(BuildWithConcatenation(await LoadRowsAsync(db)), "text/csv"));

        app.MapGet("/good/export", async (ShopDb db) =>
            Results.Text(BuildWithStringBuilder(await LoadRowsAsync(db)), "text/csv"));

        app.MapGet("/good/export-pooled", async (HttpContext context, ShopDb db) =>
        {
            List<ExportRow> rows = await LoadRowsAsync(db);
            context.Response.ContentType = "text/csv";
            await WriteWithPooledBufferAsync(rows, context.Response.Body, context.RequestAborted);
        });
    }
}
