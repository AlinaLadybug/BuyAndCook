using BuyAndCook.Web.Components.Pages;

namespace BuyAndCook.Web.Tests;

public sealed class SourceNameTests
{
    [Theory]
    [InlineData("https://cookpad.com/ua/recipes/1", "Cookpad")]
    [InlineData("https://WWW.Cookpad.com/1", "Cookpad")]
    [InlineData("https://www.example.com/1", "example.com")]
    [InlineData("https://cookpad.com.evil.example/1", "cookpad.com.evil.example")]
    [InlineData("https://evilcookpad.com/1", "evilcookpad.com")]
    [InlineData("https://cookpad.com@evil.example/1", "evil.example")]
    [InlineData("https://c\u043e\u043ekpad.com/1", "xn--ckpad-jyea.com")]
    [InlineData("https://\u0301a.com/1", "сайті-джерелі")]
    [InlineData("https://xn--a\u043e.com/", "сайті-джерелі")]
    public void Names_the_real_site(string url, string name) => Assert.Equal(name, Home.SourceName(url));
}
