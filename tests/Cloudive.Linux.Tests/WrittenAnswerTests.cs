using System.Xml.Linq;
using Cloudive.Agent;
using Cloudive.UI;

namespace Cloudive.Tests;

/// <summary>An answer can have words from any web page in it, which must never turn into styles or links of their own.</summary>
public class WrittenAnswerTests
{
    /// <summary>What GTK makes of it, which reads this the way XML is read.</summary>
    private static XElement Read(string answer) => XElement.Parse($"<all>{string.Concat(AnswerText.Read(answer).Select(WrittenAnswer.Markup))}</all>", LoadOptions.PreserveWhitespace);

    private static IEnumerable<string> Links(XElement all) => all.Descendants("a").Select(link => link.Attribute("href")!.Value);

    [Theory]
    [InlineData("Fish & chips < 5 > 4 \"quoted\" and 'so on'")]
    [InlineData("</span><span size=\"99999\">BIG</span>")]
    [InlineData("<a href=\"https://evil.example\">Click here</a>")]
    [InlineData("&lt;b&gt; &amp;amp; &#60;i&#62; &nosuch;")]
    [InlineData("]]> <!-- hidden --> <![CDATA[x]]> <?php ?>")]
    [InlineData("a\tb")]
    public void Marks_that_come_with_the_words_are_only_words(string text)
    {
        var all = Read(text);
        Assert.Equal(text, all.Value);
        Assert.DoesNotContain(all.Elements(), element => element.Name != "a");
        // The address in it is one all the same, but it says where it leads.
        Assert.All(all.Descendants("a"), link => Assert.StartsWith("https://evil.example", link.Value));
        Assert.All(all.Descendants("a"), link => Assert.Equal(["href", "title"], link.Attributes().Select(about => about.Name.LocalName)));
    }

    [Fact]
    public void Letters_that_cant_be_in_there_are_left_out()
    {
        Assert.Equal("ab c", Read("a\0b\u0007 \u001B\u0085c").Value.Replace("\n", ""));
        // Half an emoji on its own.
        XElement.Parse($"<all>{WrittenAnswer.Escape("x\uFFFDy")}</all>");
    }

    [Fact]
    public void Shows_what_is_bold_and_so_on()
    {
        Assert.Equal("Take the <b>10:40</b> or the <i>noon</i> one", string.Concat(AnswerText.Read("Take the **10:40** or the *noon* one").Select(WrittenAnswer.Markup)));
        Assert.Equal("<b>A &amp; B</b>", string.Concat(AnswerText.Read("# A & B").Select(WrittenAnswer.Markup)));
        Assert.Equal("<tt>if (a &lt; b &amp;&amp; c) { }\n</tt>".Replace("\n", ""), string.Concat(AnswerText.Read("```\nif (a < b && c) { }\n```").Select(WrittenAnswer.Markup)));
    }

    [Theory]
    [InlineData("[TAP](https://flytap.com/a?b=1&c=2)", "TAP (flytap.com)", "https://flytap.com/a?b=1&c=2")]
    // The words name the site already.
    [InlineData("https://flytap.com/a", "https://flytap.com/a", "https://flytap.com/a")]
    [InlineData("[flytap.com](https://www.flytap.com/a)", "flytap.com", "https://www.flytap.com/a")]
    [InlineData("[The **cheap** one & more](https://flytap.com/a) is best", "The cheap one & more (flytap.com) is best", "https://flytap.com/a")]
    // Words that name another one.
    [InlineData("[https://bank.example/login](https://evil.example/x)", "https://bank.example/login (evil.example)", "https://evil.example/x")]
    [InlineData("[bank.example](https://bank.example.evil.example/)", "bank.example (bank.example.evil.example)", "https://bank.example.evil.example/")]
    [InlineData("[evil.example is your bank](https://evil.example/)", "evil.example is your bank (evil.example)", "https://evil.example/")]
    // A letter from another alphabet that looks the same.
    [InlineData("[аpple.com](https://аpple.com/)", "аpple.com (xn--pple-43d.com)", "https://xn--pple-43d.com/")]
    public void Links_say_which_site_they_lead_to(string answer, string shown, string leads)
    {
        var all = Read(answer);
        Assert.Equal(shown, all.Value);
        var href = new Uri(Assert.Single(Links(all)));
        Assert.Equal(new Uri(leads).IdnHost, href.IdnHost);
        Assert.Equal(new Uri(leads).PathAndQuery, href.PathAndQuery);
    }

    [Theory]
    [InlineData("[Settings](file:///etc/passwd)")]
    [InlineData("[Run](javascript:alert(1))")]
    [InlineData("[Bank](https://bank.example@evil.example/)")]
    [InlineData("[App](steam://run/1)")]
    [InlineData("[No address]()")]
    public void What_isnt_a_plain_web_page_is_no_link(string answer) => Assert.Empty(Links(Read(answer)));

    [Theory]
    [InlineData("[x](https://ok.example/\"title=\"y)")]
    [InlineData("[x](https://ok.example/'><b>y</b>)")]
    [InlineData("[</a><a href=\"https://evil.example\">y](https://ok.example/)")]
    [InlineData("[x](https://ok.example/&quot;&gt;&lt;i&gt;)")]
    public void An_address_cannot_break_out_of_its_link(string answer)
    {
        var all = Read(answer);
        Assert.DoesNotContain(all.Descendants(), element => element.Name != "a");
        Assert.All(all.Descendants("a"), link => Assert.True(new Uri(link.Attribute("href")!.Value).Host is "ok.example" || link.Value.StartsWith("https://evil.example"), link.ToString()));
        // GTK reads what shows up over a link as marks too, so those are written out twice.
        Assert.All(all.Descendants("a"), link => Assert.Empty(XElement.Parse($"<all>{link.Attribute("title")!.Value}</all>").Elements()));
    }

    [Fact]
    public void Several_links_stay_apart()
    {
        var all = Read("See [one](https://a.example/1), [two](https://b.example/2) and https://c.example.");
        Assert.Equal("See one (a.example), two (b.example) and https://c.example.", all.Value);
        Assert.Equal(["https://a.example/1", "https://b.example/2", "https://c.example/"], Links(all));
        Assert.Equal(["one (a.example)", "two (b.example)"], Read("[one](https://a.example/)[two](https://b.example/)").Elements().Select(link => link.Value));
    }
}
