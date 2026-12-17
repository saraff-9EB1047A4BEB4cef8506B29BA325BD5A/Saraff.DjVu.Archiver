using System.Reflection;
using Saraff.DjVu.Archiver.Runtime;
using Xunit;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ProductVersionTests {

    [Fact]
    public void Current_MatchesAssemblyInformationalVersion() {
        string? expected = typeof(ProductVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        Assert.False(string.IsNullOrWhiteSpace(ProductVersion.Current));
        Assert.DoesNotContain("+", ProductVersion.Current, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(expected)) {
            Assert.Equal(expected, ProductVersion.Current);
        }
    }
}
