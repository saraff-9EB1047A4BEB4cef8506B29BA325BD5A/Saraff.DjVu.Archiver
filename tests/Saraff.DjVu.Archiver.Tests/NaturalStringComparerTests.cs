using System;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class NaturalStringComparerTests {

    [Theory]
    [InlineData("page-2.tif", "page-10.tif")]
    [InlineData("2", "10")]
    [InlineData("a2b", "a10b")]
    public void Compare_OrdersNumbersNaturally(string left, string right) {
        Assert.True(NaturalStringComparer.Instance.Compare(left, right) < 0);
    }

    [Fact]
    public void Compare_IsCaseInsensitiveForLetters() {
        Assert.Equal(0, NaturalStringComparer.Instance.Compare("Page-01.tif", "page-01.TIF"));
    }

    [Fact]
    public void Compare_HandlesLeadingZeros() {
        Assert.Equal(0, NaturalStringComparer.Instance.Compare("page-001", "page-1"));
    }
}
