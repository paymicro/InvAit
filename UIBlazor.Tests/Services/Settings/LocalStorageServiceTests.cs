using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace UIBlazor.Tests.Services.Settings;

/// <summary>
/// Quota handling of <see cref="LocalStorageService"/>: on a quota failure the service must evict
/// the OLDEST other session ONE AT A TIME and stop at the first successful write. The old shape
/// wiped every other session before the first retry — destructive in the case it cannot fix
/// (a payload that alone exceeds the quota, e.g. a session with pasted screenshots).
/// </summary>
public class LocalStorageServiceTests
{
    private const string Key = "session_2026-01-02T00:00:00_bbb";
    private const string Oldest = "session_2026-01-01T00:00:00_aaa";
    private const string Newer = "session_2026-01-03T00:00:00_ccc";

    private readonly Mock<IJSRuntime> _js = new();
    private readonly LocalStorageService _service;

    public LocalStorageServiceTests()
    {
        _service = new LocalStorageService(_js.Object, new LoggerMock<LocalStorageService>());
    }

    private void SetupKeys(params string[] keys)
        => _js.Setup(j => j.InvokeAsync<List<string>>("eval", It.IsAny<object?[]?>()))
            .ReturnsAsync([.. keys]);

    /// <summary>
    /// Intercepts the JS void calls: <c>localStorage.setItem</c> fails on quota while
    /// <paramref name="failWrites"/> says so; <c>localStorage.removeItem</c> is recorded.
    /// </summary>
    private List<string> SetupJs(int failWrites)
    {
        var removed = new List<string>();
        var writes = 0;

        _js.Setup(j => j.InvokeAsync<IJSVoidResult>("localStorage.setItem", It.IsAny<object?[]?>()))
            .Returns((string _, object?[] _) =>
            {
                writes++;
                return writes <= failWrites
                    ? ValueTask.FromException<IJSVoidResult>(new JSException("QuotaExceededError: quota exceeded"))
                    : ValueTask.FromResult<IJSVoidResult>(null!);
            });

        _js.Setup(j => j.InvokeAsync<IJSVoidResult>("localStorage.removeItem", It.IsAny<object?[]?>()))
            .Returns((string _, object?[] args) =>
            {
                removed.Add((string)args[0]!);
                return ValueTask.FromResult<IJSVoidResult>(null!);
            });

        return removed;
    }

    [Fact]
    public async Task SetItemAsync_QuotaExceeded_EvictsOldestOnly_AndStopsAtFirstSuccess()
    {
        // Arrange: the first write fails on quota; after ONE eviction the retry succeeds.
        SetupKeys(Key, Oldest, Newer);
        var removed = SetupJs(failWrites: 1);

        // Act
        await _service.SetItemAsync(Key, new { x = 1 });

        // Assert: exactly ONE session was removed — the oldest — and the newer one survived.
        Assert.Equal([Oldest], removed);
    }

    [Fact]
    public async Task SetItemAsync_QuotaExceeded_EvictsOneByOne_UntilWriteFits()
    {
        // Arrange: two evictions are needed before the write fits.
        SetupKeys(Key, Oldest, Newer);
        var removed = SetupJs(failWrites: 2);

        // Act
        await _service.SetItemAsync(Key, new { x = 1 });

        // Assert: both other sessions were evicted, oldest first.
        Assert.Equal([Oldest, Newer], removed);
    }

    [Fact]
    public async Task SetItemAsync_QuotaExceeded_PayloadNeverFits_DoesNotThrow()
    {
        // Arrange: every write fails on quota — the payload alone exceeds the quota.
        SetupKeys(Key, Oldest, Newer);
        SetupJs(failWrites: int.MaxValue);

        // Act: must not throw (a failed write is logged, the app keeps running).
        var exception = await Record.ExceptionAsync(() => _service.SetItemAsync(Key, new { x = 1 }));

        // Assert
        Assert.Null(exception);
    }
}
