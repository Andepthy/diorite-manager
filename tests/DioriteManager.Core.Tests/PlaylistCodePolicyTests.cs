using DioriteManager.Core.Playlists;

namespace DioriteManager.Core.Tests;

public sealed class PlaylistCodePolicyTests
{
    [Fact]
    public void ReassignAutoCodes_UsesTwoDigitSequenceAndShiftsAfterCustomNumericCode()
    {
        var items = new[]
        {
            new PlaylistItem { Position = 1, Code = "old" },
            new PlaylistItem { Position = 2, Code = "05", IsCodeCustom = true },
            new PlaylistItem { Position = 3, Code = "old" },
            new PlaylistItem { Position = 4, Code = "old" },
            new PlaylistItem { Position = 5, Code = "af", IsCodeCustom = true },
            new PlaylistItem { Position = 6, Code = "old" }
        };

        PlaylistCodePolicy.ReassignAutoCodes(items.OrderBy(item => item.Position).ToList());

        Assert.Equal(["01", "05", "06", "07", "af", "08"], items.Select(item => item.Code).ToArray());
        Assert.False(items[0].IsCodeCustom);
        Assert.True(items[1].IsCodeCustom);
    }

    [Fact]
    public void ReassignAutoCodes_SkipsAutoNumbersReservedByCustomCodes()
    {
        var items = new[]
        {
            new PlaylistItem { Position = 1, Code = "03", IsCodeCustom = true },
            new PlaylistItem { Position = 2, Code = "old" },
            new PlaylistItem { Position = 3, Code = "old" }
        };

        PlaylistCodePolicy.ReassignAutoCodes(items);

        Assert.Equal(["03", "04", "05"], items.Select(item => item.Code).ToArray());
    }

    [Fact]
    public void ValidateCustomCode_EnforcesTwoCharacterLimitAndRejectsWhitespace()
    {
        Assert.Null(PlaylistCodePolicy.ValidateCustomCode(null));
        Assert.Null(PlaylistCodePolicy.ValidateCustomCode("  "));
        Assert.Null(PlaylistCodePolicy.ValidateCustomCode("af"));
        Assert.NotNull(PlaylistCodePolicy.ValidateCustomCode("abc"));
        Assert.NotNull(PlaylistCodePolicy.ValidateCustomCode("a b"));
        Assert.NotNull(PlaylistCodePolicy.ValidateCustomCode("a/"));
        Assert.NotNull(PlaylistCodePolicy.ValidateCustomCode("a?"));
        Assert.Equal("ab", PlaylistCodePolicy.NormalizeCustomCode("  ab  "));
    }
}
