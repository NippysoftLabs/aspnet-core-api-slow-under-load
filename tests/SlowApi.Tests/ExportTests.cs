using System.Globalization;
using System.Text;
using SlowApi;

namespace SlowApi.Tests;

public sealed class ExportTests
{
    private static readonly List<ExportRow> Rows =
    [
        new(1, 0),
        new(2, 5),
        new(3, -1),
        new(int.MaxValue, int.MaxValue),
        new(int.MinValue, int.MinValue),
    ];

    [Fact]
    public void Formatting_a_row_into_a_span_matches_the_string_version_at_the_int_limits()
    {
        string expected = AllocationEndpoints.BuildWithStringBuilder(Rows)[AllocationEndpoints.Header.Length..];
        var actual = new StringBuilder();
        Span<byte> buffer = stackalloc byte[32];
        foreach (ExportRow row in Rows)
        {
            int written = AllocationEndpoints.FormatRow(row, buffer);
            actual.Append(Encoding.ASCII.GetString(buffer[..written]));
        }
        Assert.Equal(expected, actual.ToString());
        Assert.Contains("-2147483648,-21474836.48\n", expected);
    }

    [Fact]
    public async Task Pooled_writer_flushes_correctly_across_many_chunks()
    {
        List<ExportRow> many = [.. Enumerable.Range(1, 5_000).Select(i => new ExportRow(i, i * 37))];
        using var body = new MemoryStream();
        await AllocationEndpoints.WriteWithPooledBufferAsync(many, body, TestContext.Current.CancellationToken);
        Assert.Equal(AllocationEndpoints.BuildWithStringBuilder(many), Encoding.ASCII.GetString(body.ToArray()));
    }

    [Fact]
    public void Concatenation_follows_the_server_culture_and_the_builder_does_not()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("es-ES");
            List<ExportRow> rows = [new(7, 123456)];
            Assert.Equal("Id,Total\n7,1234,56\n", AllocationEndpoints.BuildWithConcatenation(rows));
            Assert.Equal("Id,Total\n7,1234.56\n", AllocationEndpoints.BuildWithStringBuilder(rows));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Empty_export_is_only_the_header()
    {
        Assert.Equal(AllocationEndpoints.Header, AllocationEndpoints.BuildWithConcatenation([]));
        Assert.Equal(AllocationEndpoints.Header, AllocationEndpoints.BuildWithStringBuilder([]));
    }
}
