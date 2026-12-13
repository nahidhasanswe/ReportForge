using System.Data;
using System.Data.Common;
using AspNet.Core.ReportForge.Data;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class ExcelFixesTests
{
    // DataTableReader is sealed, so this wraps one and records when it is closed.
    private sealed class RecordingReader(DataTable table, List<string> log) : DbDataReader
    {
        private readonly DataTableReader _inner = table.CreateDataReader();
        public override void Close()
        {
            if (!_inner.IsClosed) log.Add("dispose");
            _inner.Close();
        }
        public override int Depth => _inner.Depth;
        public override int FieldCount => _inner.FieldCount;
        public override bool HasRows => _inner.HasRows;
        public override bool IsClosed => _inner.IsClosed;
        public override int RecordsAffected => _inner.RecordsAffected;
        public override object this[int ordinal] => _inner[ordinal];
        public override object this[string name] => _inner[name];
        public override bool GetBoolean(int ordinal) => _inner.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => _inner.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => _inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => _inner.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => _inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => _inner.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => _inner.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => _inner.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => _inner.GetDouble(ordinal);
        public override System.Collections.IEnumerator GetEnumerator() => ((System.Collections.IEnumerable)_inner).GetEnumerator();
        public override Type GetFieldType(int ordinal) => _inner.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => _inner.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => _inner.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => _inner.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => _inner.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => _inner.GetInt64(ordinal);
        public override string GetName(int ordinal) => _inner.GetName(ordinal);
        public override int GetOrdinal(string name) => _inner.GetOrdinal(name);
        public override string GetString(int ordinal) => _inner.GetString(ordinal);
        public override object GetValue(int ordinal) => _inner.GetValue(ordinal);
        public override int GetValues(object[] values) => _inner.GetValues(values);
        public override bool IsDBNull(int ordinal) => _inner.IsDBNull(ordinal);
        public override bool NextResult() => _inner.NextResult();
        public override bool Read() => _inner.Read();
    }

    private static DataTable Rows(int count)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        for (var i = 0; i < count; i++) table.Rows.Add(i);
        return table;
    }

    [Fact]
    public async Task The_command_is_cancelled_before_the_reader_is_disposed_when_the_row_limit_ends_the_read()
    {
        var log = new List<string>();
        await using var reader = new RecordingReader(Rows(5), log);

        await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            EfStoredProcedureExecutor<Microsoft.EntityFrameworkCore.DbContext>.ReadAndDisposeAsync(
                reader, () => log.Add("cancel"), "dbo.p", [], 2, CancellationToken.None));

        Assert.Equal(["cancel", "dispose"], log);
    }

    [Fact]
    public async Task A_failing_cancel_does_not_hide_the_original_failure()
    {
        var log = new List<string>();
        await using var reader = new RecordingReader(Rows(5), log);

        await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            EfStoredProcedureExecutor<Microsoft.EntityFrameworkCore.DbContext>.ReadAndDisposeAsync(
                reader, () => throw new InvalidOperationException("cancel failed"), "dbo.p", [], 2, CancellationToken.None));

        Assert.Equal(["dispose"], log);
    }

    [Fact]
    public async Task A_read_that_completes_is_not_cancelled()
    {
        var log = new List<string>();
        await using var reader = new RecordingReader(Rows(2), log);

        var model = await EfStoredProcedureExecutor<Microsoft.EntityFrameworkCore.DbContext>.ReadAndDisposeAsync(
            reader, () => log.Add("cancel"), "dbo.p", [], 2, CancellationToken.None);

        Assert.Equal(2, ((IDictionary<string, object?>)model)["RowCount"]);
        Assert.Equal(["dispose"], log);
    }

    private sealed class Meta { public string Title => "t"; public string title => "T"; }
    private sealed class Throwing { public string Bad => throw new InvalidOperationException("boom"); }
    private sealed class Plain { public string Title => "Stock"; public int Count => 3; }

    [Fact]
    public void Header_reads_the_properties_of_an_object()
    {
        var header = ExcelReportExtensions.Header(new Plain()).ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("Stock", header["Title"]);
        Assert.Equal(3, header["Count"]);
    }

    [Fact]
    public void Header_rejects_keys_that_differ_only_by_case()
    {
        var dictionary = new Dictionary<string, object?> { ["Title"] = 1, ["title"] = 2 };
        var ex = Assert.Throws<ArgumentException>(() => ExcelReportExtensions.Header(dictionary).ToList());
        Assert.Contains("twice", ex.Message);
    }

    [Fact]
    public void Header_rejects_properties_that_differ_only_by_case()
    {
        Assert.Throws<ArgumentException>(() => ExcelReportExtensions.Header(new Meta()).ToList());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Header_rejects_empty_keys(string key)
    {
        var dictionary = new Dictionary<string, object?> { [key] = 1 };
        Assert.Throws<ArgumentException>(() => ExcelReportExtensions.Header(dictionary).ToList());
    }

    [Fact]
    public void Header_rejects_a_null_key()
    {
        var pairs = new List<KeyValuePair<string, object?>> { new(null!, 1) };
        Assert.Throws<ArgumentException>(() => ExcelReportExtensions.Header(pairs).ToList());
    }

    [Fact]
    public void A_property_getter_that_throws_is_reported_by_name_and_not_as_a_reflection_error()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ExcelReportExtensions.Header(new Throwing()).ToList());
        Assert.Contains("'Bad'", ex.Message);
        Assert.Contains("boom", ex.Message);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }
}
