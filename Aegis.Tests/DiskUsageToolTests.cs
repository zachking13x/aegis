using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

/// <summary>disk_usage's human formatting: GB above a gigabyte, MB below, and a safe percentage.</summary>
public class DiskUsageToolTests
{
    [Theory]
    [InlineData(0L, "0 MB")]
    [InlineData(500L * 1024 * 1024, "500 MB")]
    [InlineData(2L * 1024 * 1024 * 1024, "2.0 GB")]
    public void Size_formats_gb_and_mb(long bytes, string expected) =>
        Assert.Equal(expected, DiskUsageTool.Size(bytes));

    [Theory]
    [InlineData(50L, 100L, "50%")]
    [InlineData(1L, 0L, "n/a")]   // never divide by zero
    public void Pct_is_safe(long a, long b, string expected) =>
        Assert.Equal(expected, DiskUsageTool.Pct(a, b));
}
