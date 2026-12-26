using StudentSync.Application.Website;
using StudentSync.Domain.Website;

namespace StudentSync.UnitTests;

/// <summary>The website's blog: addresses, topics, and above all that typed text can never become markup.</summary>
public class SitePostTests
{
    [Theory]
    [InlineData("Class 10 Maths: 5 tips!", "class-10-maths-5-tips")]
    [InlineData("  --Hello   World--  ", "hello-world")]
    [InlineData("../../etc/passwd", "etc-passwd")]
    [InlineData("മലയാളം", "")]
    [InlineData(null, "")]
    public void An_address_is_made_from_a_title(string? title, string expected) => Assert.Equal(expected, SitePost.SlugFrom(title));

    [Fact]
    public void An_address_is_never_longer_than_allowed() => Assert.True(SitePost.SlugFrom(new string('a', 300)).Length <= SitePost.MaxSlug);

    [Fact]
    public void Topics_are_trimmed_and_not_repeated() =>
        Assert.Equal(["cbse", "class 10 maths"], SitePost.Topics(" cbse , class 10 maths,, CBSE "));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(200, 1)]
    [InlineData(201, 2)]
    [InlineData(1000, 5)]
    public void Reading_time_is_about_200_words_a_minute(int words, int minutes) =>
        Assert.Equal(minutes, SitePost.ReadMinutes(string.Join(' ', Enumerable.Repeat("word", words))));

    [Fact]
    public void Headings_lists_bold_and_paragraphs_are_recognised()
    {
        var html = PostMarkup.ToHtml("Intro line\nsecond line\n\n## Big\n### Small\n- one\n- **two**\n\n1. first\n2. second\nAfter");
        Assert.Equal("<p>Intro line<br />second line</p><h2 id=\"s-big\">Big</h2><h3>Small</h3><ul><li>one</li><li><strong>two</strong></li></ul><ol><li>first</li><li>second</li></ol><p>After</p>", html);
    }

    [Fact]
    public void Typed_markup_is_shown_as_text_never_run()
    {
        var html = PostMarkup.ToHtml("<script>alert(1)</script>\n## <img src=x onerror=alert(1)>\n- <b>bold</b> & \"quotes\"");
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("&amp;", html);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JAVASCRIPT:alert)")]
    [InlineData("[x](data:text/html,hi)")]
    [InlineData("[x](http://plain.example)")]
    [InlineData("[x](//evil.example/a)")]
    [InlineData("[x](https://a.example/\"onmouseover=\"alert)")]
    public void Unsafe_addresses_never_become_links(string text)
    {
        var html = PostMarkup.ToHtml(text);
        Assert.DoesNotContain("href=\"javascript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"data", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"http:", html);
        Assert.DoesNotContain("href=\"//", html);
        Assert.DoesNotContain("\"onmouseover=\"", html);
    }

    [Fact]
    public void Links_to_this_website_and_to_https_pages_work()
    {
        Assert.Equal("<p>See <a href=\"/tuition/demo/classes\">our classes</a>.</p>", PostMarkup.ToHtml("See [our classes](/tuition/demo/classes)."));
        Assert.Equal("<p><a href=\"https://example.org/a?b=1&amp;c=2\" rel=\"noopener nofollow\" target=\"_blank\">out</a></p>", PostMarkup.ToHtml("[out](https://example.org/a?b=1&c=2)"));
    }

    [Fact]
    public void Quotes_are_recognised_and_end_at_a_blank_line() =>
        Assert.Equal("<blockquote><p>Practice <strong>daily</strong><br />Even a little</p></blockquote><p>After</p>", PostMarkup.ToHtml("> Practice **daily**\n> Even a little\n\nAfter"));

    [Fact]
    public void Headings_get_ids_that_are_safe_and_never_repeat()
    {
        var text = "## Week one\n## Week one\n## \"><script>x</script>\n## മലയാളം\n### Not listed";
        Assert.Equal([("s-week-one", "Week one"), ("s-week-one-2", "Week one"), ("s-script-x-script", "\"><script>x</script>"), ("s-section", "മലയാളം")], PostMarkup.Headings(text));
        var html = PostMarkup.ToHtml(text);
        Assert.Contains("<h2 id=\"s-week-one-2\">", html);
        Assert.Contains("<h2 id=\"s-script-x-script\">&quot;&gt;&lt;script&gt;", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void A_heading_cannot_take_an_id_the_page_uses() =>
        Assert.All(PostMarkup.Headings("## Site main\n## Post enquiry\n## Blog"), h => Assert.StartsWith("s-", h.Id));

    [Fact]
    public void A_list_goes_on_across_blank_lines_and_ends_at_other_text()
    {
        Assert.Equal("<ol><li>one</li><li>two</li><li>three</li></ol><p>After</p>", PostMarkup.ToHtml("1. one\n\n2. two\n\n\n3. three\n\nAfter"));
        Assert.Equal("<ul><li>a</li></ul><ol><li>b</li></ol><h2 id=\"s-c\">C</h2><ul><li>d</li></ul>", PostMarkup.ToHtml("- a\n\n1. b\n\n## C\n- d"));
    }

    [Theory]
    [InlineData("**[a](https://x.example/**y) tail")]
    [InlineData("**bold [a](/p) more** and **[b](/q)**")]
    [InlineData("[**a**](/p)** stray")]
    [InlineData("\u00010\u0001 [a](/p) \u00011\u0001")]
    public void Bold_and_links_together_always_give_well_formed_html(string text)
    {
        var html = PostMarkup.ToHtml(text);
        // Parsed as XML: every tag opened is closed, in order, and no tag sits inside an attribute.
        var parsed = System.Xml.Linq.XElement.Parse($"<x>{html.Replace("&nbsp;", " ")}</x>");
        Assert.All(parsed.Descendants("a"), a => Assert.DoesNotContain("<", a.Attribute("href")!.Value));
        Assert.DoesNotContain('\u0001', html);
    }

    [Fact]
    public void A_bold_link_keeps_both()
    {
        Assert.Equal("<p><strong><a href=\"/p\">here</a></strong> and <a href=\"/q\"><strong>there</strong></a></p>", PostMarkup.ToHtml("**[here](/p)** and [**there**](/q)"));
    }

    [Fact]
    public void A_backslash_address_is_not_a_link() => Assert.DoesNotContain("<a", PostMarkup.ToHtml("[x](/\\evil.example/p)"));

    [Fact]
    public void Plain_text_drops_the_marks() =>
        Assert.Equal("Title Some bold and a link. item", PostMarkup.ToPlainText("## Title\n\nSome **bold** and [a link](/x).\n- item"));

    [Fact]
    public void Starter_articles_are_valid_posts_with_working_links_and_no_claims()
    {
        var starters = StarterPosts.For("demo");
        Assert.Equal(8, starters.Count);
        Assert.Equal(starters.Count, starters.Select(s => s.Slug).Distinct().Count());
        Assert.All(starters, s =>
        {
            Assert.Equal(s.Slug, SitePost.SlugFrom(s.Slug));
            Assert.InRange(s.Title.Length, 20, SitePost.MaxTitle);
            Assert.InRange(s.Summary.Length, 100, SitePost.MaxSummary);
            Assert.InRange(s.Body.Length, 1200, SitePost.MaxBody);
            Assert.True(s.Keywords.Length <= SitePost.MaxKeywords);
            var html = PostMarkup.ToHtml(s.Body);
            Assert.True(PostMarkup.ToPlainText(s.Body).Split(' ').Length >= 300, $"{s.Slug} is shorter than the 300 words the editor recommends");
            Assert.Contains("<h2 id=", html);
            Assert.True(PostMarkup.Headings(s.Body).Count >= 3, $"{s.Slug} needs three headings for a contents list");
            Assert.Contains("href=\"/tuition/demo/", html);
            // Left-over formatting marks would mean a line the formatter did not understand.
            Assert.DoesNotContain("](", html);
            Assert.DoesNotContain("##", html);
            Assert.DoesNotContain("%", s.Body);
        });
    }
}
