using StudentSync.Contracts;
using StudentSync.Web.Services;

namespace StudentSync.UnitTests;

public class EnquiryFieldsTests
{
    [Fact]
    public void Enquiries_without_a_catalogue_keep_the_selected_class_and_subject()
    {
        Assert.Equal(Enumerable.Range(1, 12).Select(n => $"Class {n}"), EnquiryFields.StandardClasses);
        Assert.Equal("Free demo — Class 8 — English",
            EnquiryFields.Interest("Free demo", "Class 8", "English", null));
        Assert.Equal("Class 12 — Chemistry — After school",
            EnquiryFields.Interest(null, "Class 12", "Chemistry", "  After school  "));
    }

    [Fact]
    public void Configured_ids_and_unrecognised_class_names_stay_out_of_the_lead_message()
    {
        Assert.Equal("Fees — Physics", EnquiryFields.Interest("Fees", Guid.NewGuid().ToString(), "Physics", ""));
        Assert.Null(EnquiryFields.Interest(null, "Class 99", null, "  "));
        Assert.Equal("Original enquiry", EnquiryFields.Interest(null, null, null, "Original enquiry"));
    }

    [Fact]
    public void Even_long_subject_names_leave_space_for_the_message()
    {
        var subject = new string('A', 150);
        SiteOfferingDto[] offerings = [new("Class 12", "12", subject, "subject", [], [], [])];
        var message = new string('B', EnquiryFields.MessageLimit(offerings));
        var details = EnquiryFields.Interest("Admissions", "Class 12", subject, message);
        Assert.Equal(300, details!.Length);
        Assert.EndsWith(message, details);
    }

    [Fact]
    public void An_enquiry_from_a_blog_post_starts_with_the_post_and_still_fits_the_lead()
    {
        Assert.Equal("Blog: class-10-maths — Free demo — Class 8 — English", EnquiryFields.Interest("Free demo", "Class 8", "English", null, "class-10-maths"));
        // Anything that is not a post address is ignored, so the form cannot be used to put other text first.
        Assert.Equal("Fees", EnquiryFields.Interest("Fees", null, null, null, "Blog: <b>hello</b>"));
        Assert.Equal("Fees", EnquiryFields.Interest("Fees", null, null, null, new string('a', 91)));
        var longest = EnquiryFields.Interest("Free demo", "Class 12", "Mathematics", new string('m', 260), new string('a', 90));
        Assert.Equal(300, longest!.Length);
        Assert.StartsWith("Blog: " + new string('a', 90) + " — Free demo", longest);
    }

    [Fact]
    public void Blog_topics_gather_posts_and_related_posts_share_topics()
    {
        SitePostSummaryDto Post(string slug, int day, params string[] topics) => new(slug, slug, "s", new DateTime(2026, 1, day), null, null, topics, 1);
        var posts = new[] { Post("a", 5, "Class 10 Maths", "CBSE"), Post("b", 4, "cbse", "revision"), Post("c", 3, "class 10 maths"), Post("d", 2, "മലയാളം") };
        var topics = BlogTopics.Of(posts);
        Assert.Equal(["cbse", "class-10-maths", "revision"], topics.Select(t => t.Slug).Order());
        Assert.Equal(["a", "c"], BlogTopics.Find(posts, "CLASS-10-MATHS")!.Posts.Select(p => p.Slug));
        Assert.Null(BlogTopics.Find(posts, "nothing"));
        Assert.Equal(["c", "b", "d"], BlogTopics.Related(posts, "a", ["class 10 maths"]).Select(p => p.Slug));
        Assert.Equal((1, 1, 2), (BlogTopics.Pages(0), BlogTopics.Pages(12), BlogTopics.Pages(13)));
    }
}
