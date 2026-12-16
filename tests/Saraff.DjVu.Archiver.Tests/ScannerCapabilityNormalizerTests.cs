using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ScannerCapabilityNormalizerTests {

    [Fact]
    public void NormalizeDpiValues_SortsDeduplicatesAndFiltersNonIntegers() {
        IReadOnlyList<int> values = ScannerCapabilityNormalizer.NormalizeDpiValues(new[] {
            300.0,
            75.0,
            300.0001,
            200.5,
            double.NaN,
            -100.0,
            150.0,
        });

        Assert.Equal(new[] { 75, 150, 300 }, values);
    }

    [Fact]
    public void ExpandDpiRange_ExpandsAlignedValues() {
        IReadOnlyList<int> values = ScannerCapabilityNormalizer.ExpandDpiRange(75, 300, 75);

        Assert.Equal(new[] { 75, 150, 225, 300 }, values);
    }

    [Fact]
    public void ExpandDpiRange_IgnoresInvalidRange() {
        Assert.Empty(ScannerCapabilityNormalizer.ExpandDpiRange(300, 75, 1));
        Assert.Empty(ScannerCapabilityNormalizer.ExpandDpiRange(75, 300, 0));
        Assert.Empty(ScannerCapabilityNormalizer.ExpandDpiRange(75, 300, -1));
    }

    [Fact]
    public void ExpandDpiRange_DoesNotInventUnalignedMaximum() {
        IReadOnlyList<int> values = ScannerCapabilityNormalizer.ExpandDpiRange(75, 200, 50);

        Assert.Equal(new[] { 75, 125, 175 }, values);
    }

    [Fact]
    public void ExpandDpiRange_SingleValueRangeIsSupported() {
        IReadOnlyList<int> values = ScannerCapabilityNormalizer.ExpandDpiRange(300, 300, 0);

        Assert.Equal(new[] { 300 }, values);
    }

    [Fact]
    public void IntersectDpiValues_ReturnsSortedCommonValues() {
        IReadOnlyList<int> values = ScannerCapabilityNormalizer.IntersectDpiValues(
            new[] { 600, 300, 75 },
            new[] { 300, 600, 1200 });

        Assert.Equal(new[] { 300, 600 }, values);
        Assert.Empty(ScannerCapabilityNormalizer.IntersectDpiValues(new[] { 600 }, new[] { 300 }));
    }

    [Fact]
    public void TryMapPixelType_MapsKnownTwainValues() {
        Assert.True(ScannerCapabilityNormalizer.TryMapPixelType(0, out ScanPixelType bilevel));
        Assert.True(ScannerCapabilityNormalizer.TryMapPixelType(1, out ScanPixelType gray));
        Assert.True(ScannerCapabilityNormalizer.TryMapPixelType(2, out ScanPixelType color));
        Assert.False(ScannerCapabilityNormalizer.TryMapPixelType(3, out _));

        Assert.Equal(ScanPixelType.Bilevel, bilevel);
        Assert.Equal(ScanPixelType.Gray, gray);
        Assert.Equal(ScanPixelType.Color, color);
    }

    [Fact]
    public void NormalizePixelTypes_UsesCanonicalOrder() {
        IReadOnlyList<ScanPixelType> values = ScannerCapabilityNormalizer.NormalizePixelTypes(new[] {
            ScanPixelType.Bilevel,
            ScanPixelType.Color,
            ScanPixelType.Bilevel,
        });

        Assert.Equal(new[] { ScanPixelType.Color, ScanPixelType.Bilevel }, values);
    }

    [Fact]
    public async Task FakeProvider_ReportsConfiguredCapabilities() {
        var capabilities = new ScannerCapabilities {
            SupportedDpi = new[] { 200, 300 },
            SupportedPixelTypes = new[] { ScanPixelType.Gray },
            SupportsAdf = true,
        };
        var provider = new FakeScannerProvider(Array.Empty<byte[]>(), capabilities: capabilities);
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());

        ScannerCapabilities result = await provider.GetCapabilitiesAsync(device);

        Assert.Same(capabilities, result);
        Assert.True(result.SupportsDpi);
        Assert.Equal(new[] { 200, 300 }, result.SupportedDpi);
        Assert.Equal(new[] { ScanPixelType.Gray }, result.SupportedPixelTypes);
        Assert.True(result.SupportsAdf);
        Assert.False(result.SupportsDuplex);
        Assert.False(result.SupportsMaxPages);
        Assert.False(result.SupportsHideUi);
    }

    [Fact]
    public async Task FakeProvider_GetCapabilitiesHonorsCancellation() {
        var provider = new FakeScannerProvider(Array.Empty<byte[]>());
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetCapabilitiesAsync(device, cts.Token));
    }
}
