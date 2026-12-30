namespace StudentSync.Web.Services;

public record PublicSitePage(string Slug, string Label, string Eyebrow, string Heading, string Description);

/// <summary>Shared public routes, navigation and search metadata.</summary>
public static class PublicSitePages
{
    public static readonly IReadOnlyList<PublicSitePage> All =
    [
        new("classes", "Find a class", "Find your starting point", "A subject. A goal. A new possibility.", "Explore available online tuition by class, subject and syllabus. Find the support that fits your learning goals."),
        new("teachers", "Our teachers", "The people behind your progress", "Good learning begins with a connection.", "Explore the centre's published teacher profiles, teaching subjects and qualifications before discussing your lesson plan."),
        new("study-planner", "Study planner", "Make room for progress", "A little structure. A clearer week.", "Build a simple weekly study routine around your subjects and available time. Print your plan and adapt it with your teacher."),
        new("about", "About us", "A more personal education", "Learning starts with understanding.", "Get to know our approach to personal online tuition, explore our teachers and find the right support for your child."),
        new("how-it-works", "How it works", "From questions to a clear plan", "Your next step, made simple.", "Learn how to enquire about online tuition, discuss your learning goals and prepare for your first one-to-one lesson."),
        new("parents", "Parent guide", "Together, every step", "Support their learning. See their progress.", "A practical parent guide to choosing online tuition, preparing for lessons and discussing progress with your child's teacher."),
        new("trust", "Trust & transparency", "Make an informed choice", "Confidence comes from clarity.", "Review published teacher profiles, course information and contact details, and learn what to ask before enrolling in online tuition."),
        new("resources", "Learning resources", "Small habits, lasting understanding", "Make more of every lesson.", "Practical study guides for online lessons, revision and exam preparation, plus links to available classes and subjects."),
        new("faq", "FAQs", "Good questions welcome", "A little clarity goes a long way.", "Find answers about online tuition, subject availability, lesson preparation, fees and getting started."),
        new("contact", "Contact", "Let's talk about learning", "Every learning journey starts with a conversation.", "Contact the tuition centre to discuss subjects, teacher availability, lesson schedules and enrolment.")
    ];
    public static PublicSitePage? Find(string? slug) => All.FirstOrDefault(p => p.Slug == slug);

    /// <summary>The pages worth linking to for this site: a list page with nothing on it (no classes or no teachers
    /// published yet) is left out of menus and the sitemap. The address itself still opens.</summary>
    public static IEnumerable<PublicSitePage> For(StudentSync.Contracts.PublicSiteDto site) => All.Where(p => p.Slug switch
    {
        "classes" => site.Offerings.Count > 0,
        "teachers" => site.Teachers.Count > 0,
        _ => true,
    });
}
