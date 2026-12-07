using System.Text;
using CasinoWeb.Data;
using Microsoft.AspNetCore.DataProtection;

namespace CasinoWeb.Tests.Data;

/// <summary>What <see cref="GameSaves"/> accepts when it reads a saved game back (AC11).</summary>
public sealed class GameSavesTests
{
    private readonly FakeWebCasinoStore _store = new(new FakeCasinoRepo());
    private readonly EphemeralDataProtectionProvider _protection = new();
    private readonly GameSaves _saves;

    public GameSavesTests() => _saves = new GameSaves(_store, _protection);

    private sealed record Sample(string Name, int Count);

    private byte[] Protected(string json) => _protection.CreateProtector(GameSaves.Purpose).Protect(Encoding.UTF8.GetBytes(json));

    [Fact]
    public async Task A_saved_state_reads_back_equal_with_the_save_time()
    {
        var at = DateTimeOffset.UtcNow;
        await _saves.SaveAsync("game:1", new Sample("one", 2), at);

        var saved = _store.Games["game:1"];
        Assert.Equal(at, saved.UpdatedAt);
        Assert.Equal(new Sample("one", 2), _saves.Read<Sample>(saved.State));
    }

    [Fact]
    public void A_format_version_this_code_does_not_know_is_refused()
    {
        var bytes = Protected($$$"""{"Version":{{{GameSaves.FormatVersion + 1}}},"State":{"Name":"one","Count":2}}""");

        var error = Assert.Throws<SavedGameException>(() => _saves.Read<Sample>(bytes));

        Assert.Contains($"format {GameSaves.FormatVersion + 1}", error.Message);
    }

    [Fact]
    public void An_empty_corrupt_or_unprotected_state_is_refused()
    {
        Assert.Throws<SavedGameException>(() => _saves.Read<Sample>([]));
        Assert.Throws<SavedGameException>(() => _saves.Read<Sample>(Encoding.UTF8.GetBytes("""{"Version":1,"State":{"Name":"one","Count":2}}""")));

        var damaged = Protected($$$"""{"Version":{{{GameSaves.FormatVersion}}},"State":{"Name":"one","Count":2}}""");
        damaged[damaged.Length / 2] ^= 0xFF;
        Assert.Throws<SavedGameException>(() => _saves.Read<Sample>(damaged));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("""{"Version":1}""")]
    [InlineData("""{"State":{"Name":"one","Count":2}}""")]
    [InlineData("""{"Version":1,"State":null}""")]
    [InlineData("""{"Version":1,"State":{"Name":"one","Count":"many"}}""")]
    public void A_protected_state_that_is_not_the_expected_shape_is_refused(string json)
    {
        Assert.Throws<SavedGameException>(() => _saves.Read<Sample>(Protected(json)));
    }
}
