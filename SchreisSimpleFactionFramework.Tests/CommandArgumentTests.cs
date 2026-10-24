using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CommandArgumentTests
{
    [Fact]
    public void InstalledNativeWordParserDoesNotGroupQuotedArguments()
    {
        var args = new CmdArgs("\"New Haven\" PlayerOne");
        Assert.Equal("\"New", args.PopWord());
        Assert.Equal("Haven\"", args.PopWord());
        Assert.Equal("\" padded text \"", new CmdArgs("\"  padded  text  \"").PopAll());
    }

    [Fact]
    public void QuotesPreserveSpacesApostrophesUnicodeLiteralPipesAndEscapedCharacters()
    {
        Assert.True(FactionCommandArguments.TryParse("  town\t\"New  Haven\" \"Captain's Guard\" \"Résumé | Hall\" \"say \\\"hello\\\" at C:\\\\mods\" \"\" ", out var args, out var error), error);
        Assert.Equal(new[] { "town", "New  Haven", "Captain's Guard", "Résumé | Hall", "say \"hello\" at C:\\mods", "" }, args);
        foreach (string value in args)
        {
            Assert.True(FactionCommandArguments.TryParse(FactionCommandArguments.Quote(value), out var parsed, out error), error);
            Assert.Equal(value, Assert.Single(parsed));
        }
    }

    [Theory]
    [InlineData("\"Unclosed name")]
    [InlineData("\"Name\"suffix")]
    [InlineData("prefix\"Name\"")]
    [InlineData("Town | member")]
    [InlineData("Town|member")]
    public void MalformedOrLegacyArgumentsAreRejectedWithoutPartialValues(string input)
    {
        Assert.False(FactionCommandArguments.TryParse(input, out var args, out var error));
        Assert.Empty(args);
        Assert.NotEmpty(error);
    }
}
