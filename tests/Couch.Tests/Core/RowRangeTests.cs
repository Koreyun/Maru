using Couch.Core.Browse;

namespace Couch.Tests.Core;

public class RowRangeTests
{
    [Theory]
    [InlineData("A", "C", "A to C")]
    [InlineData("S", "S", "S")]
    [InlineData("2024", "2019", "2024 to 2019")]
    [InlineData(null, "C", null)]
    [InlineData("A", "", null)]
    public void A_row_says_where_it_starts_and_ends(string? first, string? last, string? says) => Assert.Equal(says, RowRange.Of(first, last));

    [Theory]
    [InlineData("Élan", "E")]
    [InlineData("  'night", "N")]
    [InlineData("007 First Light", "0")]
    [InlineData("…", null)]
    [InlineData(null, null)]
    public void A_name_is_found_under_its_first_letter_or_digit(string? name, string? initial) => Assert.Equal(initial, RowRange.Initial(name));
}
