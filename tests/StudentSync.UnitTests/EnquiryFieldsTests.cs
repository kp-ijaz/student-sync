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
}
