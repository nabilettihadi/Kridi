using Kridi.Server.Domain;
using Kridi.Server.Parsing;

namespace Kridi.Server.Tests;

public class TextNormalizerTests
{
    [Theory]
    [InlineData("٥٠ درهم", "50 درهم")]
    [InlineData("۱۲۰", "120")]
    public void AsciiDigits(string input, string expected) => Assert.Equal(expected, TextNormalizer.AsciiDigits(input));

    [Theory]
    [InlineData("Mohamed", "محمد")]
    [InlineData("mo7amed", "محمد")]
    [InlineData("si Mohammed", "السي محمد")]
    [InlineData("Fatima", "فاطمة")]
    [InlineData("Youssef", "يوسف")]
    [InlineData("Khadija", "خديجة")]
    [InlineData("Aicha", "عائشة")]
    [InlineData("Brahim", "ابراهيم")]
    [InlineData("Alaoui", "العلوي")]
    [InlineData("Hassan", "حسن")]
    public void SameSkeletonInBothScripts(string latin, string arabic) =>
        Assert.Equal(TextNormalizer.Skeleton(latin), TextNormalizer.Skeleton(arabic));

    [Fact]
    public void DifferentNamesHaveDifferentSkeletons() =>
        Assert.NotEqual(TextNormalizer.Skeleton("Hassan"), TextNormalizer.Skeleton("Hussein Alami"));
}

public class DarijaRuleParserTests
{
    private readonly DarijaRuleParser _p = new();

    [Theory]
    [InlineData("zid 50 dh l mohamed", "mohamed", 50)]
    [InlineData("Zid 50 l si Mohamed khda zit o sukkar", "si mohamed", 50)]
    [InlineData("kteb 120 3la fatima", "fatima", 120)]
    [InlineData("زيد 50 درهم لمحمد", "محمد", 50)]
    [InlineData("زيد ٥٠ درهم ل محمد خدا زيت وسكر", "محمد", 50)]
    [InlineData("سجل 35.5 على خديجة", "خديجة", 35.5)]
    [InlineData("youssef khda 30dh", "youssef", 30)]
    [InlineData("kridi 1000 ryal l brahim", "brahim", 50)]
    public void Credit(string text, string customer, double amount)
    {
        var c = _p.Parse(text);
        Assert.Equal(CommandKind.Credit, c.Kind);
        Assert.Equal(customer, c.Customer);
        Assert.Equal((decimal)amount, c.Amount);
        Assert.True(c.IsComplete);
    }

    [Fact]
    public void CreditKeepsItemsAsNote()
    {
        var c = _p.Parse("zid 50 l mohamed khda zit o sukkar");
        Assert.Equal("zit o sukkar", c.Note);
        Assert.Equal("زيت وسكر", _p.Parse("زيد 50 درهم لمحمد خدا زيت وسكر").Note);
    }

    [Theory]
    [InlineData("mohamed khlles 100", "mohamed", 100)]
    [InlineData("khlless fatima 200 dh", "fatima", 200)]
    [InlineData("محمد خلص 100", "محمد", 100)]
    [InlineData("دفع حسن 40 درهم", "حسن", 40)]
    public void Payment(string text, string customer, double amount)
    {
        var c = _p.Parse(text);
        Assert.Equal(CommandKind.Payment, c.Kind);
        Assert.Equal(customer, c.Customer);
        Assert.Equal((decimal)amount, c.Amount);
    }

    [Theory]
    [InlineData("ch7al 3la mohamed", "mohamed")]
    [InlineData("chhal ba9i 3la fatima", "fatima")]
    [InlineData("شحال باقي على محمد", "محمد")]
    public void Balance(string text, string customer)
    {
        var c = _p.Parse(text);
        Assert.Equal(CommandKind.Balance, c.Kind);
        Assert.Equal(customer, c.Customer);
    }

    [Theory]
    [InlineData("fakker mohamed", CommandKind.Remind)]
    [InlineData("فكر محمد", CommandKind.Remind)]
    [InlineData("chkoun li 3lih", CommandKind.List)]
    [InlineData("شكون اللي عليه", CommandKind.List)]
    [InlineData("lghi", CommandKind.Undo)]
    [InlineData("الغي", CommandKind.Undo)]
    [InlineData("help", CommandKind.Help)]
    [InlineData("عاوني", CommandKind.Help)]
    public void OtherCommands(string text, CommandKind kind) => Assert.Equal(kind, _p.Parse(text).Kind);

    [Theory]
    [InlineData("salam labas")]
    [InlineData("السلام عليكم")]
    [InlineData("")]
    public void UnknownWhenNothingMatches(string text) => Assert.Equal(CommandKind.Unknown, _p.Parse(text).Kind);

    [Theory]
    [InlineData("zid l mohamed")] // pas de montant
    [InlineData("zid 50")] // pas de client
    public void IncompleteCommandsAreFlagged(string text) => Assert.False(_p.Parse(text).IsComplete);
}

public class NameMatcherTests
{
    private static readonly List<Customer> Customers =
    [
        new() { Id = 1, Name = "محمد العلوي" },
        new() { Id = 2, Name = "Fatima Zahra" },
        new() { Id = 3, Name = "Youssef" },
        new() { Id = 4, Name = "محمد بناني" },
        new() { Id = 5, Name = "Hassan" },
    ];

    [Theory]
    [InlineData("fatima", 2)]
    [InlineData("فاطمة", 2)]
    [InlineData("يوسف", 3)]
    [InlineData("youssef", 3)]
    [InlineData("si mohamed alaoui", 1)]
    [InlineData("Hasan", 5)]
    public void FindsSingleCustomer(string query, int id) => Assert.Equal(id, Assert.Single(NameMatcher.Find(Customers, query)).Id);

    [Fact]
    public void AmbiguousFirstNameReturnsAllCandidates() =>
        Assert.Equal([1, 4], NameMatcher.Find(Customers, "mohamed").Select(c => c.Id).Order());

    [Fact]
    public void UnknownName() => Assert.Empty(NameMatcher.Find(Customers, "karim"));
}

public class ClaudeParserTests
{
    [Fact]
    public void ReadsStructuredOutput()
    {
        var c = ClaudeCommandParser.FromJson("""{"action":"credit","customer":"محمد العلوي","amount":50,"note":"zit"}""");
        Assert.Equal(new ParsedCommand(CommandKind.Credit, "محمد العلوي", 50m, "zit"), c);
    }

    [Theory]
    [InlineData("""{"action":"list","customer":null,"amount":null,"note":null}""", CommandKind.List)]
    [InlineData("""{"action":"something","customer":null,"amount":null,"note":null}""", CommandKind.Unknown)]
    [InlineData("pas du json", CommandKind.Unknown)]
    public void Kinds(string json, CommandKind kind) => Assert.Equal(kind, ClaudeCommandParser.FromJson(json).Kind);

    [Fact]
    public void NegativeOrZeroAmountIsIgnored() =>
        Assert.Null(ClaudeCommandParser.FromJson("""{"action":"credit","customer":"x","amount":0,"note":""}""").Amount);

    private sealed class FakeParser(ParsedCommand result) : ICommandParser
    {
        public int Calls { get; private set; }

        public Task<ParsedCommand> ParseAsync(string text, IReadOnlyList<string> knownCustomers, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task CompositeUsesRulesFirst()
    {
        var fallback = new FakeParser(ParsedCommand.Unknown);
        var c = await new CompositeCommandParser(new DarijaRuleParser(), fallback).ParseAsync("zid 50 l mohamed", ["محمد"]);
        Assert.Equal(CommandKind.Credit, c.Kind);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task UnknownCustomerIsCheckedByClaudeButRulesWinIfClaudeFails()
    {
        var fallback = new FakeParser(ParsedCommand.Unknown);
        var c = await new CompositeCommandParser(new DarijaRuleParser(), fallback).ParseAsync("zid 50 l karim", ["محمد"]);
        Assert.Equal(1, fallback.Calls);
        Assert.Equal(new ParsedCommand(CommandKind.Credit, "karim", 50m), c);
    }

    [Fact]
    public async Task WithoutClaudeRulesAreUsedAsIs()
    {
        var c = await new CompositeCommandParser(new DarijaRuleParser(), null).ParseAsync("zid 50 l karim", []);
        Assert.Equal("karim", c.Customer);
    }

    [Fact]
    public async Task CompositeFallsBackWhenRulesAreIncomplete()
    {
        var fallback = new FakeParser(new ParsedCommand(CommandKind.Credit, "Mohamed", 20m));
        var c = await new CompositeCommandParser(new DarijaRuleParser(), fallback)
            .ParseAsync("ya3ni mohamed ra khda wa7d 20 dlflous l bare7", []);
        Assert.Equal(1, fallback.Calls);
        Assert.Equal(20m, c.Amount);
    }
}
