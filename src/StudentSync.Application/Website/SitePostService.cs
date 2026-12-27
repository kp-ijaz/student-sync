using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Contracts;
using StudentSync.Domain.Common;
using StudentSync.Domain.Content;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Scheduling;
using StudentSync.Domain.Tenancy;
using StudentSync.Domain.Website;

namespace StudentSync.Application.Website;

/// <summary>
/// The blog of the public website (owner request 2026-12-27): articles the admin writes so that families searching for
/// tuition find the institute. A post is a draft until published; visitors get a post only while it is published and
/// the website itself is published. The text is plain text with light formatting (<see cref="PostMarkup"/>), never HTML.
/// Like the rest of the website it accepts nothing from visitors: enquiries still go through the enquiry form.
/// </summary>
public sealed class SitePostService(IAppDbContext db, ICurrentUser user, ITenantContext tenant, AccessPolicy access, AuditService audit, IClock clock, PhotoUrls photos)
{
    // ---------- Admin ----------

    public async Task<IReadOnlyList<SitePostListItemDto>> ListAsync(CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        // Starter articles arrive together, so the title settles their order: the list, and the order drafts go out in, stay the same.
        var rows = await db.SitePosts.OrderByDescending(p => p.UpdatedAtUtc ?? p.CreatedAtUtc).ThenBy(p => p.Title)
            .Select(p => new { p.Id, p.Title, p.Slug, p.IsPublished, p.PublishedAtUtc, Changed = p.UpdatedAtUtc ?? p.CreatedAtUtc, p.WordCount }).ToListAsync(ct);

        // Enquiries sent from the form under each post (a count only; the leads themselves are the marketing team's).
        var enquiries = await db.Leads.Where(l => l.SitePostId != null).GroupBy(l => l.SitePostId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var now = clock.UtcNow;
        return rows.Select(p => new SitePostListItemDto(p.Id, p.Title, p.Slug, p.IsPublished, p.PublishedAtUtc, p.Changed, p.WordCount)
        {
            Scheduled = p.IsPublished && p.PublishedAtUtc > now,
            Enquiries = enquiries.GetValueOrDefault(p.Id),
            StarterOrder = StarterPosts.OrderOf(p.Slug),
        }).ToList();
    }

    public async Task<SitePostEditDto> GetAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        return Edit(await db.SitePosts.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Post"), await ZoneAsync(ct));
    }

    public async Task<SitePostEditDto> CreateAsync(SaveSitePostRequest r, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        if (await db.SitePosts.CountAsync(ct) >= SitePost.MaxPosts) throw new DomainException($"The blog can hold {SitePost.MaxPosts} posts. Delete an old one first.", "too_many_posts");
        var post = new SitePost();
        await ApplyAsync(post, r, ct);
        db.SitePosts.Add(post);
        audit.Record(post.IsPublished ? "website.post_published" : "website.post_created", "SitePost", post.Id, post.Slug);
        await db.SaveChangesAsync(ct);
        return Edit(post, await ZoneAsync(ct));
    }

    public async Task<SitePostEditDto> UpdateAsync(Guid id, SaveSitePostRequest r, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var post = await db.SitePosts.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Post");
        RowVersions.Apply(db, post, r.RowVersion);
        var (wasPublished, oldCover) = (post.IsPublished, post.CoverImageId);
        await ApplyAsync(post, r, ct);
        if (oldCover is { } cover && cover != post.CoverImageId) await RetireImageAsync(cover, ct);
        audit.Record(wasPublished == post.IsPublished ? "website.post_updated" : post.IsPublished ? "website.post_published" : "website.post_unpublished", "SitePost", post.Id, post.Slug);
        await db.SaveChangesAsync(ct);
        return Edit(post, await ZoneAsync(ct));
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var post = await db.SitePosts.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Post");
        if (post.CoverImageId is { } cover) await RetireImageAsync(cover, ct);
        db.SitePosts.Remove(post);
        audit.Record("website.post_deleted", "SitePost", post.Id, post.Slug);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Adds a few ready-written articles as drafts for the admin to edit and publish. Running it again adds only the
    /// ones that are not there yet (by address). Nothing is published by this.
    /// </summary>
    public async Task<int> AddStarterDraftsAsync(CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var t = await db.Tenants.FirstAsync(x => x.Id == user.TenantId, ct);
        var have = await db.SitePosts.Select(p => p.Slug).ToListAsync(ct);
        var added = 0;
        foreach (var s in StarterPosts.For(t.Slug).Where(s => !have.Contains(s.Slug)))
        {
            if (have.Count + added >= SitePost.MaxPosts) break;
            db.SitePosts.Add(new SitePost { Title = s.Title, Slug = s.Slug, Summary = s.Summary, Body = s.Body, Keywords = s.Keywords, WordCount = SitePost.Words(s.Body) });
            added++;
        }
        if (added > 0)
        {
            audit.Record("website.post_starters_added", "PublicSite", null, $"{added} draft(s)");
            await db.SaveChangesAsync(ct);
        }
        return added;
    }

    /// <summary>
    /// Publishes several drafts in one step, in the order given: all now, or one now and each next one a fixed number
    /// of days later (search engines favour a blog that keeps getting new posts). A draft that already carries a date
    /// keeps it and takes no place in the sequence. Each can still be edited, moved or unpublished afterwards.
    /// </summary>
    public async Task<PublishDraftsResult> PublishDraftsAsync(PublishDraftsRequest r, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var ids = (r.Ids ?? []).Distinct().ToList();
        if (ids.Count == 0) throw RequestValidationException.For("ids", "Choose at least one draft.");
        if (ids.Count > SitePost.MaxPosts) throw RequestValidationException.For("ids", $"Choose at most {SitePost.MaxPosts} drafts.");
        if (r.EveryDays is < 0 or > MaxDaysApart) throw RequestValidationException.For("everyDays", $"Choose between 0 and {MaxDaysApart} days.");
        // The same limit a single post has: nothing is scheduled more than two years ahead.
        if ((ids.Count - 1) * r.EveryDays > 730) throw RequestValidationException.For("everyDays", "That would run for more than two years. Choose fewer drafts or fewer days between them.");

        // All or nothing: the dates were shown for exactly these drafts, so a list that changed meanwhile is refused.
        var drafts = await db.SitePosts.Where(p => ids.Contains(p.Id) && !p.IsPublished).ToListAsync(ct);
        if (drafts.Count != ids.Count) throw new DomainException("The list of drafts has changed since you opened it. Open it again and choose.", "drafts_changed");

        var now = clock.UtcNow;
        var (place, later) = (0, 0);
        foreach (var post in ids.Select(id => drafts.First(p => p.Id == id)))
        {
            // A date the admin gave the draft (or the day it first came out, for a post taken down for a correction)
            // stays, as it does when a single post is published.
            post.PublishedAtUtc ??= now.AddDays(place++ * r.EveryDays);
            post.IsPublished = true;
            var waits = post.PublishedAtUtc > now;
            if (waits) later++;
            audit.Record("website.post_published", "SitePost", post.Id, waits ? $"{post.Slug} (scheduled)" : post.Slug);
        }
        await db.SaveChangesAsync(ct);
        return new PublishDraftsResult(ids.Count, later);
    }

    private const int MaxDaysApart = 30;

    // ---------- Anonymous visitors ----------

    /// <summary>
    /// Published posts whose date has come, newest first, without their text. The caller has already chosen the institute.
    /// </summary>
    public async Task<IReadOnlyList<SitePostSummaryDto>> SummariesAsync(Func<Guid?, string?> imageUrl, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var rows = await db.SitePosts.Where(p => p.IsPublished && p.PublishedAtUtc <= now)
            .OrderByDescending(p => p.PublishedAtUtc).ThenBy(p => p.Slug).Take(SitePost.MaxPosts)
            .Select(p => new { p.Slug, p.Title, p.Summary, p.PublishedAtUtc, p.UpdatedAtUtc, p.CoverImageId, p.Keywords, p.WordCount }).ToListAsync(ct);
        return rows.Select(p => new SitePostSummaryDto(p.Slug, p.Title, p.Summary, p.PublishedAtUtc!.Value, ChangedAfter(p.UpdatedAtUtc, p.PublishedAtUtc.Value), imageUrl(p.CoverImageId),
            SitePost.Topics(p.Keywords), SitePost.ReadMinutes(p.WordCount))).ToList();
    }

    /// <summary>One published post of a published website; anything else is "not found".</summary>
    public async Task<SitePostDto> PublicAsync(string code, string slug, CancellationToken ct)
    {
        code = (code ?? "").Trim().ToLowerInvariant();
        slug = (slug ?? "").Trim().ToLowerInvariant();
        var t = await db.Tenants.FirstOrDefaultAsync(x => x.Slug == code && x.Status == TenantStatus.Active, ct) ?? throw new NotFoundException("Post");
        using var _ = tenant.BeginScope(t.Id);
        if (!await db.PublicSites.AnyAsync(x => x.IsPublished, ct)) throw new NotFoundException("Post");
        var now = clock.UtcNow;
        var p = await db.SitePosts.FirstOrDefaultAsync(x => x.Slug == slug && x.IsPublished && x.PublishedAtUtc <= now, ct) ?? throw new NotFoundException("Post");
        return new SitePostDto(p.Slug, p.Title, p.Summary, p.Body, p.PublishedAtUtc!.Value, ChangedAfter(p.UpdatedAtUtc, p.PublishedAtUtc.Value),
            p.CoverImageId is { } f ? $"/api/v1/public/site/{t.Slug}/images/{f}" : null, SitePost.Topics(p.Keywords), SitePost.ReadMinutes(p.WordCount));
    }

    // A post written before the day it came out (scheduled) was not "updated" before it was published.
    private static DateTime? ChangedAfter(DateTime? updated, DateTime published) => updated > published ? updated : null;

    // ---------- Shared ----------

    private async Task ApplyAsync(SitePost post, SaveSitePostRequest r, CancellationToken ct)
    {
        post.Title = Text.Required(r.Title, "title", SitePost.MaxTitle);
        post.Summary = Text.Required(r.Summary, "summary", SitePost.MaxSummary);
        post.Body = Text.Required(r.Body, "body", SitePost.MaxBody);
        post.WordCount = SitePost.Words(post.Body);
        post.Keywords = Text.Optional(r.Keywords, "keywords", SitePost.MaxKeywords);

        // The address: the admin's own, or made from the title. A new post gets a free one; a typed one must be free.
        var typed = !string.IsNullOrWhiteSpace(r.Slug);
        var slug = SitePost.SlugFrom(typed ? r.Slug : post.Slug.Length > 0 ? post.Slug : post.Title);
        if (slug.Length == 0) slug = "post";
        if (slug != post.Slug)
        {
            var taken = await db.SitePosts.Where(p => p.Id != post.Id && p.Slug.StartsWith(slug)).Select(p => p.Slug).ToListAsync(ct);
            if (taken.Contains(slug))
            {
                if (typed) throw RequestValidationException.For("slug", "Another post already uses this address. Choose a different one.");
                // Room is kept for the number, so a long address stays within its limit.
                var stem = slug[..Math.Min(slug.Length, SitePost.MaxSlug - 4)].TrimEnd('-');
                taken = await db.SitePosts.Where(p => p.Id != post.Id && p.Slug.StartsWith(stem)).Select(p => p.Slug).ToListAsync(ct);
                var n = 2;
                while (taken.Contains($"{stem}-{n}")) n++;
                slug = $"{stem}-{n}";
            }
            post.Slug = slug;
        }

        // A fresh upload only: a picture already used by another post or by the website itself would be lost to both
        // when one of them drops it.
        if (r.CoverImageId is { } cover && cover != post.CoverImageId
            && (!await db.Files.AnyAsync(f => f.Id == cover && f.Purpose == FilePurpose.SiteImage && f.DeletedAtUtc == null, ct)
                || await db.SitePosts.AnyAsync(p => p.Id != post.Id && p.CoverImageId == cover, ct)
                || await db.PublicSites.AnyAsync(x => x.ContentJson.Contains(cover.ToString()), ct)))
            throw RequestValidationException.For("coverImageId", "Upload the picture again.");
        post.CoverImageId = r.CoverImageId;

        post.IsPublished = r.Published;
        if (r.PublishOn is { } on)
        {
            // A clock time at the institute. Later than now schedules the post; earlier back-dates it.
            var utc = ZonedTime.ToUtc(on, await ZoneAsync(ct)).Utc;
            if (utc.Year < 2000 || utc > clock.UtcNow.AddYears(2)) throw RequestValidationException.For("publishOn", "Choose a date between the year 2000 and two years from now.");
            post.PublishedAtUtc = utc;
        }
        else if (r.Published && (post.PublishedAtUtc is null || post.PublishedAtUtc > clock.UtcNow)) post.PublishedAtUtc = clock.UtcNow;
    }

    private async Task<string> ZoneAsync(CancellationToken ct)
    {
        var zone = await db.Tenants.Where(t => t.Id == user.TenantId).Select(t => t.DefaultTimeZoneId).FirstAsync(ct);
        return ZonedTime.TryFind(zone, out _) ? zone : "UTC";
    }

    /// <summary>A picture that is no longer used is retired, so its old link stops working.</summary>
    private async Task RetireImageAsync(Guid fileId, CancellationToken ct)
    {
        if (await db.Files.FirstOrDefaultAsync(f => f.Id == fileId && f.Purpose == FilePurpose.SiteImage && f.DeletedAtUtc == null, ct) is { } file)
            file.DeletedAtUtc = clock.UtcNow;
    }

    private SitePostEditDto Edit(SitePost p, string zone) => new(p.Id, p.Title, p.Slug, p.Summary, p.Body, p.Keywords, p.CoverImageId, photos.For(p.CoverImageId),
        p.IsPublished, p.PublishedAtUtc, p.UpdatedAtUtc ?? p.CreatedAtUtc, RowVersions.Encode(p.RowVersion))
    {
        PublishOn = p.PublishedAtUtc is { } at ? ZonedTime.ToLocal(at, zone) : null,
        TimeZoneId = zone,
        Scheduled = p.IsPublished && p.PublishedAtUtc > clock.UtcNow,
    };

}

/// <summary>
/// Ready-written articles offered to the admin as drafts. General study and tuition advice (including the boards and
/// places families search for: CBSE, Kerala State, ICSE, the Gulf), plus how this system works (one-to-one classes,
/// prepaid hours, notes after class): no results, prices or quotes, and no claim about where the institute is or which
/// languages it teaches in, which the admin adds in their own words before publishing. Sections open with a question
/// and a direct answer, the form search engines and AI assistants quote.
/// </summary>
public static class StarterPosts
{
    public sealed record Starter(string Slug, string Title, string Summary, string Keywords, string Body);

    /// <summary>
    /// The suggested order of publishing: exam preparation and the guides families search for most come first, general
    /// study advice after. The admin can change the order before publishing.
    /// </summary>
    public static readonly IReadOnlyList<string> PublishOrder =
    [
        "how-to-revise-for-board-exams-in-the-last-three-months", "cbse-class-10-maths-how-to-prepare", "online-tuition-for-indian-students-in-the-gulf",
        "kerala-syllabus-sslc-and-plus-two-study-guide", "online-tuition-questions-parents-ask", "cbse-class-10-science-how-to-study",
        "exam-stress-how-parents-can-help", "how-one-to-one-online-tuition-works", "icse-class-10-how-to-prepare", "cbse-icse-or-kerala-state-syllabus",
        "study-timetable-for-board-exams", "how-to-find-and-fix-learning-gaps", "questions-to-ask-before-choosing-a-tutor", "class-12-and-plus-two-science-how-to-study",
        "tuition-in-malayalam-or-english", "how-many-hours-of-tuition-does-a-child-need", "online-tuition-or-home-tuition", "how-to-stay-focused-in-online-classes",
        "helping-your-child-with-maths-at-home", "jee-or-neet-with-school-how-to-balance", "how-school-students-can-improve-english", "how-to-make-notes-that-help-you-remember",
        "class-9-the-year-that-decides-class-10", "holiday-study-plan-for-school-students",
    ];

    public static int? OrderOf(string slug) => PublishOrder.Select((s, i) => (s, i)).Where(x => x.s == slug).Select(x => (int?)x.i).FirstOrDefault();

    public static IReadOnlyList<Starter> For(string code)
    {
        var home = $"/tuition/{code}";
        return
        [
            new("how-one-to-one-online-tuition-works", "How one-to-one online tuition works, and who it helps most",
                "What happens in a one-to-one online class, how it differs from a group class, and how to tell whether it suits your child.",
                "one-to-one tuition, online tuition, private tutor, home tuition",
                $"""
                Many families ask the same thing before they start: is one-to-one online tuition really different from a group class or a recorded course? This guide explains what happens in a class and which students gain the most.

                ## What a one-to-one class looks like

                One teacher and one student meet live at a fixed time. The teacher shares the screen, writes and explains, and the student answers, asks and solves problems while the teacher watches. Nothing is recorded in advance, so the lesson follows the student's pace.

                - The teacher starts from what the student found hard last time.
                - New ideas are explained with the student's own textbook and syllabus.
                - The student solves questions during the class, not only after it.
                - Homework and notes are shared when the class ends.

                ## How it differs from a group class

                In a group, the teacher has to keep one speed for everyone. A student who is behind stays quiet, and a student who is ahead waits. In a one-to-one class the teacher can stop, go back a chapter, or move faster, because there is nobody else to wait for.

                ## Who it helps most

                1. Students who have gaps from earlier classes and need them filled before the new chapter makes sense.
                2. Students who do not ask questions in front of others.
                3. Students preparing for board exams who need a plan for each subject.
                4. Students who changed school or syllabus in the middle of a year.

                ## What to ask before you join

                Ask who the teacher will be, how class times can be changed, how you will see attendance and progress, and how fees are counted. With us, classes are one-to-one and fees are prepaid learning hours that can be used across subjects.

                ## Try one class first

                The simplest way to judge is to sit in one class. [See the classes and subjects we teach]({home}/classes) and ask for a free demo class.
                """),
            new("study-timetable-for-board-exams", "A simple study timetable for board exam students",
                "A realistic weekly timetable for Class 10 and Class 12 students: how many hours, which subject when, and how to revise without burning out.",
                "study timetable, board exam preparation, class 10, class 12, revision plan",
                $"""
                A timetable only works if a student can keep it for months. This one is built around school hours, short study blocks and weekly revision, and it can be changed to fit any syllabus.

                ## Start with fixed things

                Write down school hours, travel, meals, sleep and tuition classes first. What is left is the real study time. Most students have two to three good hours on a school day and five to six on a holiday.

                ## Use short blocks

                - Study for 40 to 50 minutes, then rest for 10.
                - Put the hardest subject in the first block, when the mind is fresh.
                - Keep one block every day for problems or writing practice, not only reading.
                - End the day by listing what to do tomorrow.

                ## A sample school day

                1. After school: rest and a meal, then 45 minutes of the hardest subject.
                2. Early evening: 45 minutes of a second subject and its homework.
                3. After dinner: 30 minutes of revision of what was taught in school that day.

                ## Plan the week, not only the day

                Give every subject at least two blocks a week, and the subjects you find hard three or four. Keep Sunday morning for a timed test in one subject and Sunday evening for correcting it. Mistakes found on Sunday decide what to study on Monday.

                ## Revise on a schedule

                Read a chapter again one day later, one week later and one month later. Three short revisions help more than one long one just before the exam.

                ## Keep it honest

                If a block is missed, do not double the next day. Move the missed topic to the weekend and continue. A teacher who sees the student every week can adjust the plan; with us, each student's teacher follows what was covered and what comes next. [Talk to us about a plan for your child]({home}/contact).
                """),
            new("questions-to-ask-before-choosing-a-tutor", "7 questions to ask before choosing a tutor for your child",
                "The questions that tell you most about a tutor or tuition centre: who teaches, how progress is shown, how classes are changed and how fees work.",
                "choosing a tutor, tuition centre, online tuition, parents guide",
                $"""
                Choosing a tutor is easier with a short list of questions. These seven tell you how the teaching is done and what you will be able to see as a parent.

                ## 1. Ask who exactly will teach your child

                Ask for the teacher's name, subjects and experience, and whether the same teacher continues every week. A change of teacher every month makes steady progress hard.

                ## 2. Ask whether the class is one-to-one or a group

                Both can work, but they are not the same thing. In a group, ask how many students there are. In a one-to-one class, ask how the teacher finds out what your child already knows.

                ## 3. Ask which syllabus and textbook will be followed

                The teaching should follow your child's own board and textbook, chapter by chapter, so that tuition supports school instead of competing with it.

                ## 4. Ask how you will know what was taught

                Ask whether notes, homework and a short report are shared after class, and where you can see them.

                ## 5. Ask how progress is measured

                Marks in school tests are one sign. Regular short tests, corrected work and attendance are others. Ask to see how these are recorded.

                ## 6. Ask what happens when you miss a class

                Ask how to move a class, how much notice is needed and whether a missed class is charged.

                ## 7. Ask how fees are counted

                Monthly fees, per-class fees and prepaid hours all exist. Ask what you pay for, what happens to unused classes and whether hours can be used for more than one subject.

                ## What a good answer sounds like

                Clear answers are a good sign: a named teacher, a fixed weekly time, and a place where you can see what was taught. Vague answers to simple questions usually stay vague after you have paid.

                ## A last check

                Ask for a demo class and stay nearby while it happens. You will learn more in those minutes than from any brochure. [Book a free demo class with us]({home}/contact).
                """),
            new("helping-your-child-with-maths-at-home", "How to help your child with maths at home",
                "Practical ways a parent can support maths at home: daily practice, checking steps not answers, and knowing when extra help is needed.",
                "maths, help with maths, parents guide, study tips",
                $"""
                Parents often say they cannot help with maths because the methods have changed. You do not need to teach the chapter. What helps most is a routine, a little attention to how the work is written, and noticing early when something is not understood.

                ## Make practice small and daily

                Twenty minutes every day does more than two hours once a week. Maths is a skill, and skills grow with regular use.

                ## Look at the steps, not only the answer

                - Ask your child to explain one solved problem aloud.
                - Check that every step is written, one below the other.
                - When an answer is wrong, find the first wrong line together instead of erasing everything.

                ## Keep a mistake notebook

                Each time a mistake is corrected, write the question and the correct working in one notebook. Before a test, this notebook is the best revision material a student has.

                ## Praise the effort, not the marks

                Children who hear "you worked that out carefully" keep trying when a problem is hard. Children who only hear about marks start to avoid the hard problems, which are the ones that teach the most.

                ## Use the textbook first

                Solved examples in the textbook show the method the school expects. Extra books and videos help only after the textbook exercises are done.

                ## Notice the signs that more help is needed

                1. Homework takes far longer than it should.
                2. The same kind of mistake appears again and again.
                3. Your child avoids the subject or says "I am just bad at maths".
                4. Marks drop for two tests in a row.

                These usually point to a gap from an earlier class: fractions, algebra or basic geometry. A teacher working with one student can find the gap and fill it.

                ## When to ask for a teacher

                If the signs continue for a month, speak to the school teacher and consider one-to-one help. [See the classes we teach]({home}/classes).
                """),
            new("how-many-hours-of-tuition-does-a-child-need", "How many hours of tuition does a child need each week?",
                "A practical way to decide how much tuition is enough: by class, by the gap to close and by how the student is doing after a month.",
                "tuition hours, tuition schedule, parents guide, study tips",
                $"""
                There is no single right number. The useful question is what the tuition is for: keeping up with school, closing a gap, or preparing for a board exam. Each needs a different amount of time.

                ## Start with the purpose

                - **Keeping up:** one class a week in a subject is often enough to clear doubts and check homework.
                - **Closing a gap:** two classes a week for a few months, so earlier chapters can be taught again without falling behind in the new ones.
                - **Board exam preparation:** two or three classes a week in the hardest subjects, with time for timed papers.

                ## Think in subjects, not total hours

                A student rarely needs help in everything. Choose the one or two subjects where marks are lowest or where the student feels lost, and put the hours there. Subjects that are going well can be left to school and self-study.

                ## Leave room for self-study

                Tuition explains and corrects. Learning happens when the student practises alone afterwards. For every hour of class, plan about an hour of the student's own practice in that subject. If the week has no room for that, more classes will not help.

                ## Review after four weeks

                1. Is homework finished faster than before?
                2. Does the student explain a solved problem in their own words?
                3. Are the same mistakes appearing less often?

                If the answers are yes, keep the plan. If not, change the number of classes or the subject before adding more hours.

                ## Short and regular beats long and rare

                Two one-hour classes in a week usually do more than one two-hour class, because the student meets the subject twice and forgets less in between.

                ## How hours work with us

                Fees are prepaid learning hours that can be used across subjects, so the plan can change as the student's needs change. [Talk to us about a plan]({home}/contact) or [see the classes we teach]({home}/classes).
                """),
            new("online-tuition-or-home-tuition", "Online tuition or home tuition: which suits your child?",
                "An honest comparison of live online tuition and a tutor who visits home: attention, travel, choice of teacher, records and what each needs from the family.",
                "online tuition, home tuition, private tutor, one-to-one tuition",
                $"""
                Both can work well. The difference is less about the screen and more about the choice of teacher, the routine and what you can see as a parent.

                ## What stays the same

                In a live one-to-one class the teacher explains, asks and corrects in real time. That is true at a table at home and on a screen. A recorded course is a different thing and should not be compared with either.

                ## Where online tuition helps

                - **Choice of teacher:** you are not limited to tutors who live nearby.
                - **No travel:** the time saved goes to study or rest, and a class is not lost to traffic or rain.
                - **Easy to move:** changing a class time is simpler when nobody has to travel.
                - **A record of the work:** notes, homework and attendance are kept in one place.

                ## Where home tuition helps

                - Very young children often settle better with a teacher in the room.
                - A child who is easily distracted by a device may need someone beside them at first.
                - Handwriting and practical work are easier to watch in person.

                ## What online tuition needs from the family

                1. A quiet place and a steady internet connection.
                2. A screen large enough to read from: a tablet or a computer is better than a small phone.
                3. A notebook and pen on the table. Writing by hand still matters.
                4. For younger children, an adult nearby for the first few classes.

                ## What about cost and safety?

                Fees depend on the teacher and the number of classes more than on the format, so compare what you get for each hour. With online classes a parent can sit nearby and hear the whole lesson, which many families of younger children find reassuring.

                ## How to decide

                Ask for a demo class in the format you are considering and watch how your child responds. Look at whether they answer questions, write things down and can say afterwards what they learned.

                ## Our classes

                Our classes are live, online and one-to-one. [See how it works]({home}/how-it-works) or [ask for a free demo class]({home}/contact).
                """),
            new("how-to-revise-for-board-exams-in-the-last-three-months", "How to revise for board exams in the last three months",
                "A month-by-month revision plan for Class 10 and Class 12 board exams: finish the syllabus, practise past papers, then correct mistakes and rest.",
                "board exam preparation, revision plan, class 10, class 12, past papers",
                $"""
                Three months is enough time to revise well, if each month has its own job. Trying to do everything every week is what makes students tired without making them ready.

                ## Month one: finish and list

                - Finish any chapters that are still not taught or not understood.
                - For each subject, write a one-page list of chapters and mark each one: strong, average or weak.
                - Make short notes for formulas, definitions and diagrams as you go.

                ## Month two: past papers by chapter

                Solve previous years' questions chapter by chapter, starting with the weak ones. Check every answer against the textbook or with a teacher, and write the corrected version in a mistake notebook.

                ## Month three: full papers on the clock

                1. Write one full paper in each subject every week, in the time the exam allows.
                2. Mark it honestly on the same day.
                3. Spend the next day on the mistakes only.
                4. In the last two weeks, read short notes and the mistake notebook, not new books.

                ## How to write answers

                - Read the whole paper first and start with the questions you know best.
                - Show the steps in maths and science. Marks are given for method.
                - Label diagrams and underline the final answer.
                - Leave ten minutes at the end to check numbers and units.

                ## Divide the day between subjects

                Give the morning to the subject you find hardest and the evening to reading subjects. Change subject after two blocks, so that no subject is left untouched for more than three days.

                ## Look after the basics

                Sleep at least eight hours, eat at regular times and take a short walk every day. A tired student loses more marks to careless mistakes than to hard questions.

                ## When a teacher helps most

                A teacher is most useful for the weak chapters in month one and for marking full papers in month three. [See our classes]({home}/classes) or [talk to us about exam preparation]({home}/contact).
                """),
            new("how-to-make-notes-that-help-you-remember", "How to make notes that actually help you remember",
                "Simple note-making for school students: write less, use your own words, add questions, and revise the notes on a schedule.",
                "study tips, note making, how to study, revision",
                $"""
                Good notes are short, written in your own words, and made to be read again. Copying the textbook into a notebook feels like work, but very little of it stays.

                ## Write after you understand, not while you read

                Read a section, close the book, and write what you remember in a few lines. Then open the book and correct what you missed. This one habit does more than any coloured pen.

                ## Keep one page per topic

                - A heading and the three or four main ideas.
                - Formulas or definitions exactly as the textbook gives them.
                - One solved example in your own steps.
                - A small diagram where it helps.

                ## Add questions in the margin

                Next to each idea, write a question that it answers. When you revise, cover the notes and answer the questions aloud. Being asked is how the exam will test you, so practise being asked.

                ## Use your own words, except for definitions

                Explaining an idea in your own words shows whether you understood it. Definitions, laws and formulas are the exception: learn them as written.

                ## Revise on a schedule

                1. The same evening: read the page once.
                2. After a week: answer the margin questions without looking.
                3. After a month: do it again and mark what you still forget.

                ## Notes for maths and science are different

                In maths, notes are mostly worked examples: one clean solution for each type of problem, with a line saying why each step is taken. In science, a labelled diagram and a short list of steps often says more than a paragraph. In languages and social science, a timeline or a simple table keeps facts in order.

                ## Common mistakes

                - Highlighting whole paragraphs. If everything is marked, nothing is.
                - Making notes so neat that they take all the study time.
                - Keeping notes from a guide book instead of your own.

                ## Ask your teacher to look at them

                A teacher can tell in a minute whether notes cover what matters. With us, teachers share notes and homework after each class. [See how our classes work]({home}/how-it-works).
                """),
            new("cbse-class-10-maths-how-to-prepare", "CBSE Class 10 maths: how to prepare chapter by chapter",
                "A practical plan for CBSE Class 10 maths: which chapters to start with, how to use the NCERT textbook, and how to stop losing marks to small mistakes.",
                "class 10 maths, maths, CBSE, class 10, board exam preparation",
                $"""
                Class 10 is the first board examination most CBSE students write, and the maths paper rewards steady practice more than talent. This guide shows how to go through the syllabus in an order that makes sense and how to practise for the paper.

                ## What is the best way to prepare for CBSE Class 10 maths?

                Finish every example and exercise in the NCERT textbook first, write each solution in full steps, and then solve previous years' papers on the clock. Most students who lose marks lose them in steps they skipped, not in ideas they never learned.

                ## Start with the chapters that others depend on

                - **Real numbers and polynomials:** short chapters that return inside later ones.
                - **Linear equations and quadratic equations:** the algebra used in word problems everywhere else.
                - **Triangles and circles:** learn the theorems with their proofs, because proofs are asked.
                - **Trigonometry:** learn the ratios and identities well before starting heights and distances.

                Arithmetic progressions, coordinate geometry, areas, surface areas and volumes, statistics and probability can then be taken one at a time.

                ## How to use the NCERT textbook

                1. Read the solved examples and cover the solution while you try each one.
                2. Do every exercise question in a notebook, one step below the other.
                3. Mark the questions you could not do alone and return to them after a week.
                4. Only then open a reference book or a question bank.

                ## Practise the way the paper is marked

                Marks are given for method. Write the formula, put in the values, show the working and box the final answer with its unit. In geometry, draw a neat figure and name what is given and what is to be proved.

                ## Keep a formula sheet and a mistake notebook

                One sheet per chapter with formulas and theorems, and one notebook where every corrected mistake is written again in full. These two are what to read in the last week.

                ## Standard or Basic: choosing the level

                CBSE offers two levels of the Class 10 maths paper. The syllabus taught in class is the same; the paper differs in difficulty. Ask the school which one suits the student's plans for Class 11 before choosing.

                CBSE has also begun holding the Class 10 board examination twice in a year, the second being a chance to improve a result. Rules like these change, so confirm the current ones with the school.

                ## When extra help is worth it

                If the same type of question keeps going wrong, the cause is usually an earlier chapter, often fractions, algebra or basic geometry from Class 8 or 9. A teacher working with one student can find that gap quickly. [See the classes we teach]({home}/classes) or [ask for a free demo class]({home}/contact).
                """),
            new("kerala-syllabus-sslc-and-plus-two-study-guide", "Kerala syllabus SSLC and Plus Two: a study guide",
                "How the Kerala State syllabus works in SSLC and Plus Two, how to use the SCERT textbooks, and how to plan the year so that revision starts early.",
                "Kerala syllabus, SSLC, Plus Two, class 10, board exam preparation",
                $"""
                Students of the Kerala State syllabus write two public examinations that matter for what comes next: SSLC at the end of Class 10, and the higher secondary examinations in Plus One and Plus Two. This guide explains how to study for them through the year.

                ## How should a student prepare for SSLC?

                Learn each chapter from the SCERT textbook as it is taught, answer the questions at the end of the chapter in writing, and begin solving previous years' question papers by the second term. Students who wait for the model examination to start revising have too little time left for the chapters they find hard.

                ## Use the SCERT textbook as the main book

                - Questions in the public examination follow the textbook, including its activities and boxes.
                - Read the chapter before the class and once again the same evening.
                - Write short notes in your own words, in the language you will write the examination in.
                - Guides help with practice questions, but only after the textbook is done.

                ## Plan the SSLC year in three parts

                1. **First term:** keep up with school, and repair what is weak from Class 9 in maths and the sciences.
                2. **Second term:** finish chapters early where you can and start past papers, chapter by chapter.
                3. **Last months:** full papers in the time allowed, corrected the same day.

                ## Plus One and Plus Two are one course

                Marks from Plus One count with Plus Two, so the first year cannot be treated as a rest after SSLC. The jump in physics, chemistry, maths, accountancy and economics is large, and a slow start in Plus One is hard to recover.

                ## Do not ignore continuous evaluation

                Part of the marks in each subject comes from work done during the year: projects, seminars, practicals and class tests. They are the easiest marks to secure, and they are lost only by not submitting work on time.

                ## Malayalam medium or English medium

                The syllabus is the same in both. What matters is that notes, practice answers and tuition are in the same language as the examination, so that the student practises the words they will need to write.

                ## Where a teacher helps

                A teacher who follows the same textbook can teach the chapter again in a different way, check written answers and mark practice papers. With us, classes are one-to-one and follow the student's own syllabus and textbook. [See the classes we teach]({home}/classes) or [talk to us about a plan]({home}/contact).
                """),
            new("online-tuition-for-indian-students-in-the-gulf", "Online tuition for Indian students in the UAE and the Gulf",
                "What Indian families in the UAE, Saudi Arabia, Qatar, Oman, Kuwait and Bahrain should check before online tuition: syllabus, time difference and fees.",
                "students in the UAE, students in Saudi Arabia, Indian students in the Gulf, CBSE, Kerala syllabus, online tuition, parents guide",
                $"""
                Indian families in the Gulf often want a teacher from home: someone who knows the CBSE or Kerala syllabus, speaks the child's language and understands the examinations ahead. Live online classes make that possible. These are the things to check first.

                ## Can a student in the Gulf take tuition from a teacher in India?

                Yes. A live one-to-one class needs only a quiet place, a steady internet connection and a tablet or computer. What needs care is the class time, because of the time difference, and making sure the teacher follows the same syllabus and textbook as the child's school.

                ## Match the syllabus exactly

                - Tell the teacher the board: CBSE, Kerala State or ICSE.
                - Share the school's textbook list and the chapters planned for the term.
                - Say when the school's examinations fall, since school calendars in the Gulf differ from those in India.

                ## Get the time difference right

                The UAE and Oman are one and a half hours behind India. Saudi Arabia, Qatar, Kuwait and Bahrain are two and a half hours behind. A class at 7 pm in Dubai is at 8.30 pm for a teacher in India, so early-evening classes in the Gulf suit both sides. The weekend also differs from country to country, which is worth saying when class days are fixed.

                With us, a class is shown to the student and to the teacher each in their own local time, so nobody has to convert.

                ## Ask about language

                A teacher who can explain a hard idea in the child's mother tongue and then return to English, the language of the examination, often gets further than one who uses only one of the two.

                ## Plan around travel

                Families travel to India in the summer and during school breaks. Ask how classes are moved or paused during travel, and whether unused classes are lost.

                ## Check how fees are counted

                1. What is paid for: a month, a number of classes or a number of hours.
                2. Whether the hours can be used for more than one subject.
                3. What happens to a class cancelled by the family or by the teacher.

                ## Ask how progress is shared

                Ask where attendance, what was taught, homework and test marks are recorded, and how a parent gets to see them. Parents working long hours need this more than most.

                ## Start with one class

                A demo class shows whether the timing, the teacher and the child fit together. [Ask for a free demo class]({home}/contact) or [see how our classes work]({home}/how-it-works).
                """),
            new("cbse-icse-or-kerala-state-syllabus", "CBSE, ICSE or Kerala State syllabus: what is the difference?",
                "A plain comparison of CBSE, ICSE and the Kerala State syllabus: textbooks, examinations and what changing from one board to another means for a student.",
                "CBSE vs ICSE, Kerala syllabus, CBSE, ICSE, changing syllabus, parents guide",
                $"""
                Parents ask this when choosing a school, when moving to another city or country, and after Class 10. No board is the best for every child. They differ in textbooks, in how examinations are set and in what a student has to get used to.

                ## What is the main difference between CBSE, ICSE and the Kerala State syllabus?

                CBSE is a national board that follows NCERT textbooks. ICSE, with ISC in Classes 11 and 12, is run by a separate national council and is known for detailed English and wide reading. The Kerala State syllabus follows SCERT textbooks and ends in the SSLC and higher secondary examinations, and can be studied in Malayalam or English medium.

                ## CBSE

                - NCERT textbooks in most subjects, the same across the country and in Indian schools abroad.
                - Board examinations in Class 10 and Class 12.
                - National entrance examinations for engineering and medicine draw heavily on the NCERT syllabus.
                - Easy to continue after a move, because schools in most cities follow the same books.

                ## ICSE and ISC

                - Strong weight on English language and literature.
                - Subjects are often studied in more detail, with more written work.
                - A good fit for students who read and write comfortably and like depth.

                ## Kerala State syllabus

                - SCERT textbooks, in Malayalam and English medium.
                - SSLC at the end of Class 10; Plus One and Plus Two after that, with marks from both years counted.
                - Part of the marks comes from work during the year.

                ## Which board is easier?

                The question matters less than it seems. A student who learns the textbook well does well in any of the three. What makes a board feel hard is a weak base from earlier classes or a language of teaching the child is not yet comfortable in.

                ## What changes when a student moves from one board to another

                1. The order of chapters differs, so some topics are met twice and some are missed.
                2. The style of questions and the length of answers expected are different.
                3. The language of teaching may change.

                A short test at the start shows which topics were missed. A few weeks of one-to-one teaching on those topics usually closes the gap before it shows in marks.

                ## After Class 10

                Many students change board for Classes 11 and 12. Decide by the course the student wants afterwards and by where they are likely to study, not by which board is said to give more marks.

                ## How we teach

                Our teachers follow the student's own board and textbook, chapter by chapter. [See the classes and subjects we teach]({home}/classes) or [ask us about changing syllabus]({home}/contact).
                """),
            new("tuition-in-malayalam-or-english", "Should tuition be in Malayalam or English?",
                "When explaining in the mother tongue helps a child understand, when English must be practised, and how a tutor can use both without confusing the student.",
                "language of teaching, mother tongue learning, Kerala syllabus, parents guide, study tips",
                $"""
                Many children study in English medium and think in Malayalam. Parents wonder whether a tutor should explain in the language of the school or the language of the home. The honest answer is both, each for a different job.

                ## Does a child learn better in the mother tongue?

                A new idea is usually understood faster in the language a child thinks in. But examinations are written in the school's language, so the same idea must then be practised in that language until the child can write it without translating.

                ## Use the mother tongue to understand

                - A hard idea in physics or maths can be explained first in Malayalam, with everyday examples.
                - A child who is shy in English will ask more questions in the language they are comfortable in.
                - Doubts come out sooner, and a teacher can only fix the doubts they hear.

                ## Use the language of the examination to practise

                - Definitions, laws and key terms should be learned in the words of the textbook.
                - Answers should be written in the examination language from the first week, not only before the test.
                - Word problems in maths need reading practice in English, because many mistakes there are reading mistakes.

                ## A simple pattern that works

                1. Explain the idea in the language the child understands best.
                2. Name each term in English and write it down.
                3. Ask the child to explain it back, in any language.
                4. Finish with written answers in the language of the examination.

                ## For children growing up outside Kerala

                Children in other states or in the Gulf often speak Malayalam at home and read little of it. A teacher who speaks it can still use it to explain, without expecting the child to read or write it.

                ## For Malayalam medium students

                Notes and practice answers should be in Malayalam, with the English terms beside them. Those terms return in higher classes and in entrance examinations, and meeting them early saves effort later.

                ## Signs that language is the real problem

                - The child can solve a sum when it is read aloud, but not when reading it alone.
                - Answers are right in speech and short or unclear in writing.
                - Marks are lower in subjects with long written answers than in maths.

                In these cases more tuition in the subject will not help as much as reading and writing practice in the school's language.

                ## What to ask a tutor

                Ask which languages the teacher is comfortable teaching in and how written practice is done. [Meet our teachers]({home}/teachers) or [ask for a free demo class]({home}/contact).
                """),
            new("how-to-find-and-fix-learning-gaps", "Learning gaps: how to find what your child missed and fix it",
                "Why a child who studies hard can still fall behind, how to find the earlier topics that were missed, and a simple way to fill them without stopping school work.",
                "learning gaps, weak in maths, one-to-one tuition, maths, parents guide",
                $"""
                A learning gap is a topic from an earlier class that was never fully understood. School moves on, and every later chapter built on that topic becomes hard. The child seems to work and still does not improve, and often decides the subject is not for them.

                ## What causes learning gaps?

                Illness or travel during a key chapter, a change of school or syllabus, a class that moved too fast, or a year of disturbed schooling. None of these says anything about the child's ability. A gap is missing teaching, and missing teaching can be given.

                ## Signs that the problem is a gap

                - New chapters are hard even after careful explanation.
                - The same kind of mistake appears in different chapters.
                - Homework takes much longer than it does for classmates.
                - The child understands in class and cannot do the question alone the next day.

                ## Where gaps usually hide

                - **Maths:** fractions and decimals, negative numbers, basic algebra, ratios.
                - **Science:** units and measurement, reading graphs, simple equations.
                - **English:** tenses, sentence structure, reading speed.

                ## How to find the gap

                1. Take a recent test paper and look at the wrong answers, not the mark.
                2. For each one, ask what the child needed to know already to solve it.
                3. Give a few questions from that earlier topic. If they also go wrong, you have found it.

                A short test built from earlier classes does the same thing in one sitting. With us, a new student can begin with such a test, and its result is a starting point for the teacher, not a label for the child.

                ## How to fix it without falling further behind

                - Give two short sessions a week to the earlier topic, apart from current school work.
                - Teach it again from the beginning, with easy questions first.
                - Move on only when the child can do the questions alone.
                - Return to the current chapter and show where the old topic is used.

                ## How long it takes

                One topic often takes a few weeks of regular work. Several gaps in one subject can take a term. Progress shows first as faster homework and fewer repeated mistakes, and in marks a little later.

                ## Why one-to-one teaching suits this

                A class cannot go back two years for one student. A teacher with one student can. [See how our classes work]({home}/how-it-works) or [talk to us about your child]({home}/contact).
                """),
            new("class-12-and-plus-two-science-how-to-study", "Class 12 science: how to study physics, chemistry and maths",
                "How Class 12 and Plus Two science students can divide time between physics, chemistry and maths, keep up with school and prepare for board examinations.",
                "class 12 science, Plus Two, physics, chemistry, maths, class 12, board exam preparation",
                $"""
                Science in Class 12 or Plus Two asks for three demanding subjects at once, along with practicals and often preparation for entrance examinations. Students rarely fail for lack of effort. They fail to divide the effort well.

                ## How should a Class 12 science student divide study time?

                Touch physics, chemistry and maths every week, give the most time to the one that is weakest, and practise problems every day. A subject left alone for two weeks has to be started again.

                ## Physics: ideas first, then problems

                - Understand the derivation once, then write it yourself without looking.
                - Keep a list of formulas for each chapter with the meaning and unit of every symbol.
                - Solve the textbook's numerical problems before any other book.
                - Draw the diagram before starting a problem.

                ## Chemistry: three subjects in one

                - **Physical chemistry** is learned like maths: formulas and many problems.
                - **Organic chemistry** is learned by writing reactions again and again and seeing how one compound becomes another.
                - **Inorganic chemistry** needs short, regular reading from the textbook and frequent revision.

                ## Maths: daily, with a pen

                Maths cannot be read. Do some problems every day, including on the days set aside for other subjects. Calculus carries much of the paper, so start it early and return to it often.

                ## A week that works

                1. School days: two study blocks, one for the day's school work and one for problems in a second subject.
                2. Saturday: the weakest subject, in long blocks.
                3. Sunday: one timed test in the morning, corrections in the evening.

                ## Do not leave practicals and records to the end

                Practical work and records carry marks of their own. Write each record in the week the experiment is done.

                ## Board examinations and entrance examinations

                The board syllabus is the base for both. A student who knows the textbook thoroughly is prepared for the board paper and has what is needed to begin entrance practice. Doing entrance questions on a chapter not yet understood wastes time and confidence.

                ## The first year matters

                Much of Class 12 stands on Class 11 or Plus One: vectors, mole concept, trigonometry, basic calculus. If these are weak, repair them in the first months.

                ## Where a teacher helps most

                In clearing a chapter that did not make sense at school, in checking written solutions and in marking timed papers. [See the subjects we teach]({home}/classes) or [talk to us about a plan]({home}/contact).
                """),
            new("how-to-stay-focused-in-online-classes", "How to stay focused in online classes: 9 habits that work",
                "Nine simple habits that help school students concentrate in live online classes, and what parents can do at home without sitting through every lesson.",
                "online classes, how to concentrate, study tips, online tuition, parents guide",
                $"""
                A live online class can hold a student's attention as well as a classroom, sometimes better, but the room at home has to help. These habits are small, and together they decide how much of a class is remembered.

                ## How can a student concentrate better in an online class?

                Sit at a table with a notebook, keep only the class open on the screen, and write and answer during the lesson instead of only watching. Attention follows activity: a student who is doing something stays with the class.

                ## Before the class

                1. **Use the same place every time.** A table and a chair, not a bed or a sofa.
                2. **Open the class five minutes early.** Check sound, camera and internet before the teacher starts.
                3. **Keep the textbook, notebook and pen ready.** Looking for them in the middle breaks the thread.
                4. **Close everything else.** Games, chats and videos should be shut, and the phone kept away if the class is on another device.

                ## During the class

                5. **Keep the camera on.** A student who can be seen sits up and takes part.
                6. **Write by hand.** Notes and worked problems go in the notebook, not only on the screen.
                7. **Ask at once.** A doubt left for later is usually forgotten, and the next step then makes no sense.

                ## After the class

                8. **Spend five minutes writing what was learned.** Three or four lines from memory are enough.
                9. **Do the homework the same day,** while the lesson is fresh.

                ## What parents can do

                - Give the child a quiet corner and keep the television off nearby.
                - For younger children, stay within hearing for the first few classes.
                - Ask afterwards what was taught. A child who can explain it was paying attention.
                - Look at the notebook once a week, not at the screen every minute.

                ## Screen time and rest

                A class is useful screen time, and the eyes still need rest. Look away from the screen for a moment between questions, take a short break between two classes, and keep the screen at arm's length.

                ## When attention is still a problem

                If a child cannot stay with a class even in a good setting, the class may be too long, too fast or too easy. Shorter classes more often usually work better than one long one. In a one-to-one class the teacher can see attention drop and change the pace at once.

                ## See for yourself

                [See how our classes work]({home}/how-it-works) or [ask for a free demo class]({home}/contact) and watch how your child responds.
                """),
            new("how-school-students-can-improve-english", "How school students can improve their English",
                "A daily routine that improves a school student's English: what to read, how to learn grammar through use, and how to write better answers in every subject.",
                "English, improve English, English grammar, spoken English, study tips",
                $"""
                English is a subject and also the language in which most other subjects are examined. A student who reads slowly or writes unclear sentences loses marks in science and social science as well. The good news is that a little work every day shows results within a term.

                ## What is the fastest way for a student to improve English?

                Read something every day, write a few sentences every day and have them corrected. Grammar rules help only when they are used in the student's own sentences soon after they are learned.

                ## Read every day

                - Fifteen minutes is enough to start.
                - Choose something a little easier than the textbook: stories, a children's newspaper, a book the student picks.
                - Read aloud for part of the time. It improves pronunciation and shows where the meaning is lost.
                - Do not stop for every new word. Guess from the sentence, and look up only the words that return.

                ## Build vocabulary from reading

                Write five new words a week in a notebook, each with the sentence it was found in and one sentence of the student's own. Long lists learned by heart are forgotten in days.

                ## Learn grammar by using it

                1. Learn one rule at a time, for example the simple past tense.
                2. Do a short exercise on it.
                3. Write five sentences about your own day using it.
                4. Find it in the passage you read that evening.

                Tenses, subject and verb agreement, articles and prepositions cover most of the mistakes school students make.

                ## Write a little, and have it corrected

                A paragraph of six or seven sentences, three times a week: what happened today, a summary of a lesson, an opinion on something. Correction matters more than length. The student should write the corrected version once and keep it.

                ## Speaking

                Speaking improves by speaking. Ten minutes a day of English conversation at home or with a teacher, without stopping the child at every mistake, builds the habit. Correct one or two things at the end.

                ## Writing answers in other subjects

                - Begin with the point the question asks for.
                - Use short sentences, one idea in each.
                - Use the terms from the textbook.
                - Read the answer once before moving to the next question.

                ## How a teacher helps

                A teacher gives the regular correction that reading and writing need, and can work with the school's own English textbook. [See the classes we teach]({home}/classes) or [talk to us]({home}/contact).
                """),
            new("online-tuition-questions-parents-ask", "Online tuition: 10 questions parents ask, with clear answers",
                "Short, direct answers to the questions parents ask most about live online tuition: age, devices, class length, safety, results, fees and how to begin.",
                "online tuition, online tutor, parents guide, one-to-one tuition, tuition fees",
                $"""
                These are the questions families ask before starting online tuition, each with a short answer. Where the answer depends on the tuition centre, we say how it works with us.

                ## 1. Is online tuition as good as face-to-face tuition?

                A live one-to-one class online can be as effective as one in person, because what matters is a teacher who explains, asks and corrects in real time. Recorded lessons are a different thing and should not be compared with either.

                ## 2. From what age does it work?

                Most children from upper primary classes manage well on their own. Younger children can learn online too, with an adult nearby for the first few classes.

                ## 3. What does my child need?

                A quiet place, a steady internet connection, a tablet or computer, and a notebook and pen. A phone works in an emergency but is too small for regular classes.

                ## 4. How long should a class be?

                An hour suits most school students. Younger children often do better with shorter classes more often.

                ## 5. How many classes a week?

                One a week in a subject to keep up, two to close a gap, and two or three in the hardest subjects before board examinations.

                ## 6. Will the teacher follow my child's school syllabus?

                They should. Give the teacher the board, the textbook and the school's plan for the term. With us, teaching follows the student's own syllabus and textbook.

                ## 7. How will I know what was taught?

                A centre should record attendance, notes, homework and marks where you can see them, so ask where that is. With us, they are recorded after each class and the student can sign in to see them.

                ## 8. Is it safe?

                Classes should be with a named teacher at fixed times, through the centre and not through private arrangements. A parent can sit within hearing of any class. Accounts with us are created by the centre for each student; nobody signs up on their own.

                ## 9. What happens if we miss a class?

                It depends on the centre: some charge for a missed class and some move it, so ask how much notice is needed. With us, a class can be moved to another time by request.

                ## 10. How are fees counted?

                Centres charge by the month, by the class or by the hour. With us, fees are prepaid learning hours that can be used across subjects.

                ## When marks improve

                Homework becoming faster and mistakes repeating less often are the first signs, usually within a month. Marks follow when the earlier gaps are closed. Be careful with anyone who promises a result in advance.

                ## Begin with one class

                With one demo class, to see whether the teacher and the timing suit your child. [Ask for a free demo class]({home}/contact), [see the classes we teach]({home}/classes) or [read more questions and answers]({home}/faq).
                """),
            new("icse-class-10-how-to-prepare", "ICSE Class 10: how to prepare for the board examination",
                "How ICSE Class 10 students can manage many subjects at once: a weekly plan, the two English papers, the sciences, project work and practice with past papers.",
                "ICSE, class 10, board exam preparation, study tips",
                $"""
                ICSE Class 10 asks for more subjects and more writing than most boards. Students who do well are rarely the ones who study longest. They are the ones who keep every subject moving through the year.

                ## How should a student prepare for ICSE Class 10?

                Give every subject a fixed place in the week, finish the project and practical work on time, and start solving past papers by the middle of the year. With this many papers, a subject left for the last month cannot be recovered.

                ## Know what you are preparing for

                - English has two papers: language and literature.
                - Physics, chemistry and biology are written as separate papers.
                - History and civics, and geography, are separate papers too.
                - Part of the marks in each subject comes from project or practical work done at school.

                ## English: two different skills

                Language is practised by writing: one composition, one letter and one comprehension every week, corrected by a teacher. Literature is prepared by reading the text itself more than once, knowing who says what and why, and practising answers that quote the text.

                ## Maths and the sciences

                - Do the textbook exercises fully before any other book.
                - In physics and chemistry, write the formula, the working and the unit every time.
                - In biology, practise labelled diagrams until they can be drawn from memory.
                - Keep a mistake notebook for each of these subjects.

                ## History, civics and geography

                Make a timeline for history and a one-page summary for each civics topic. Geography needs regular map practice, a little every week, not a long session before the examination.

                ## Do not lose the easy marks

                Project and practical work is marked at school. Submit it on time and do it carefully. These marks cost less effort than any others in the year.

                ## A week that covers everything

                1. Maths every day, even for thirty minutes.
                2. One science subject each on three days.
                3. English language on two days, literature on two.
                4. History, civics and geography shared across the remaining blocks.
                5. Sunday: one timed paper and its corrections.

                ## Past papers

                Start with one section at a time, then full papers in the time allowed. The papers show how questions are worded and how long answers should be, which no guide book teaches as well.

                ## Where a teacher helps

                In correcting written English, in clearing chapters in maths and the sciences, and in marking timed papers. [See the classes we teach]({home}/classes) or [ask for a free demo class]({home}/contact).
                """),
            new("class-9-the-year-that-decides-class-10", "Class 9: why it is the year that decides Class 10",
                "Why Class 9 matters more than families expect, which chapters carry into Class 10, the signs of trouble to watch for and how to fix them early.",
                "class 9, class 10, maths, study tips, parents guide",
                $"""
                Class 9 has no board examination, so it is often treated as a quiet year. It is the opposite. The step up from Class 8 is a large one, and much of what makes Class 10 hard was first taught in Class 9.

                ## Why is Class 9 so important?

                Because Class 10 maths continues the Class 9 chapters directly: algebra, geometry, coordinate geometry and statistics all return one step higher. In science, Class 9 lays the base, such as atoms and molecules for Class 10 chemistry, and motion and force for the physics of later classes. A student who understood Class 9 builds on it; a student who did not has to learn two years at once.

                ## What changes from Class 8

                - Maths moves from calculation to proof and reasoning.
                - Science divides clearly into physics, chemistry and biology, each with its own way of thinking.
                - Answers are expected to be longer and more exact.
                - There is more to study each week, and less of it can be learned the night before.

                ## The chapters that matter most later

                - **Maths:** polynomials, linear equations, triangles, circles, coordinate geometry, statistics.
                - **Physics:** motion, force and laws of motion, work and energy, which return in Class 11.
                - **Chemistry:** atoms and molecules, structure of the atom.
                - **Biology:** the cell and tissues, the base for all later biology.

                ## Signs that Class 9 is not going well

                1. Marks fall in the first term compared with Class 8.
                2. The student says the teacher goes too fast.
                3. Maths homework is copied from solved examples without understanding.
                4. Science is being learned by heart, word for word.

                ## What to do in Class 9

                - Build a daily study habit of one to two hours, before the pressure of Class 10 arrives.
                - Solve every textbook exercise in maths, not a selection.
                - Learn to write answers in steps, with reasons.
                - Clear each doubt in the week it appears.

                ## Use the holidays well

                The break before Class 10 is the best time to repair Class 9. A few weeks on the weak chapters then are worth months of struggle later.

                ## If Class 9 is already over

                It is not too late. A short test on the Class 9 chapters shows which ones need teaching again, and a teacher can cover them alongside the Class 10 work.

                ## Where a teacher helps

                A teacher with one student can slow down where school could not and check that each idea is understood before moving on. [See the classes we teach]({home}/classes) or [talk to us about your child]({home}/contact).
                """),
            new("cbse-class-10-science-how-to-study", "CBSE Class 10 science: physics, chemistry and biology",
                "How to prepare CBSE Class 10 science from the NCERT textbook: numericals in physics, equations in chemistry, diagrams in biology and full-mark answers.",
                "class 10 science, CBSE, class 10, board exam preparation",
                $"""
                Science in Class 10 is one paper made of three subjects, and each is studied in a different way. Students who treat all three as reading subjects find that marks stop rising however long they study.

                ## What is the best way to study Class 10 science?

                Read the NCERT chapter closely, answer its in-text and exercise questions in writing, and practise what each part demands: numericals for physics, equations for chemistry and diagrams for biology. Then solve previous years' papers on the clock.

                ## Physics: understand, then calculate

                - Learn each formula with the meaning and unit of every symbol.
                - Practise ray diagrams for mirrors and lenses with a ruler and pencil.
                - Draw circuit diagrams with the correct symbols.
                - In numericals, write what is given, the formula, the working and the answer with its unit.

                ## Chemistry: write reactions again and again

                - Balance every equation yourself instead of reading it.
                - Group reactions by type, with one example of each.
                - Know the observations: a change of colour, a gas given off, a solid formed.
                - Carbon compounds need their names and structures written out by hand.

                ## Biology: diagrams and exact words

                - Practise the main diagrams until you can draw and label them without the book.
                - Use the terms of the textbook. A near word often loses the mark.
                - Explain processes as numbered steps.

                ## Use the NCERT textbook fully

                1. Read the chapter, including the activities and the boxes.
                2. Answer the questions inside the chapter as you meet them.
                3. Do the exercise at the end in a notebook.
                4. Only then use a question bank for more practice.

                ## Questions that ask why

                Many questions describe a situation and ask for a reason. Practise answering in two or three exact sentences: what happens, and the principle that explains it.

                ## Do the practical work properly

                Experiments done at school are asked about in the paper. Keep the record neat and understand each experiment's aim, method and result.

                ## Common ways marks are lost

                - Units left out in physics.
                - Equations left unbalanced.
                - Diagrams without labels.
                - Long answers that never state the main point.

                ## Where a teacher helps

                In explaining the chapter that did not make sense, in checking written answers against what the paper expects, and in marking timed papers. [See the classes we teach]({home}/classes) or [ask for a free demo class]({home}/contact).
                """),
            new("exam-stress-how-parents-can-help", "Exam stress: how parents can help without adding pressure",
                "What exam stress looks like in a school student, what parents can say and do in the months and days before an examination, and when to ask for more help.",
                "exam stress, board exam preparation, parents guide, study tips",
                $"""
                Some worry before an examination is normal and even useful. It becomes a problem when it stops a child from sleeping, eating or starting work. Parents cannot write the paper, but they shape the home in which the preparation happens.

                ## How can parents reduce exam stress?

                Keep the daily routine steady, talk about the plan for the week and not about the result, and make sure the child sleeps. A child who feels that home is calm studies better than one who is reminded of the marks every day.

                ## What stress looks like

                - Trouble falling asleep, or sleeping far more than usual.
                - Headaches or stomach aches before tests.
                - Irritability, or going quiet.
                - Sitting with books for hours and getting little done.
                - Saying "I will fail" about subjects that are going well.

                ## What helps in the months before

                1. A written timetable the child helped to make.
                2. Regular meals and a fixed bedtime.
                3. Some movement every day: a walk, a game, a cycle ride.
                4. A weekly timed paper, so the examination hall feels familiar.
                5. One evening a week with no study at all.

                ## What to say, and what to avoid

                - Ask "What is the plan for today?" instead of "How much is left?"
                - Praise the work done, not the marks expected.
                - Do not compare with a cousin, a neighbour or an older brother or sister.
                - Do not discuss the child's marks with relatives in the child's hearing.

                ## The last week

                No new books and no new chapters. Read short notes and the mistake notebook, write one paper, and sleep well. The night before, pack the bag, check the hall ticket and stop studying an hour before bed.

                ## On the day

                A normal breakfast, an early start and a few calm words. After the paper, do not go through the answers. It cannot change the paper that is over, and it can spoil the next one.

                ## Phones and screens

                Agree on fixed times instead of taking the phone away in anger. A short break with friends is rest; hours of scrolling at night is lost sleep.

                ## When to seek more help

                If the child cannot sleep for many nights, stops eating, has panic before every test or speaks of hopelessness, talk to the school counsellor or a doctor. This is a health matter, not a study matter.

                If a child talks about harming themselves or about not wanting to live, do not leave them alone and get help the same day, from a doctor, an emergency service or a local helpline. No examination matters more than this.

                ## Knowing where one stands

                Much exam fear comes from not knowing where one stands. Practice papers marked by a school teacher or a tutor replace a vague fear with a list of what is strong and what needs work. [Read our guide for parents]({home}/parents) or [talk to us]({home}/contact).
                """),
            new("holiday-study-plan-for-school-students", "A holiday study plan that still leaves room for the holiday",
                "A light, realistic study plan for summer and term breaks: how much to study, what to revise, what to read, and how to keep classes going while travelling.",
                "holiday study plan, summer holidays, study timetable, study tips, parents guide",
                $"""
                A long break does two things to learning. It rests the student, which is good, and it lets a part of the year's work fade, which is costly in maths and languages. A small daily routine keeps the second from happening without spoiling the first.

                ## How much should a student study in the holidays?

                About one to two hours a day on most days is enough for school students, with full days off for travel and family. Students about to enter a board examination year can do a little more. The aim is to keep the habit, not to finish next year's syllabus.

                ## Three things worth doing

                1. **Repair:** go back to the two or three chapters of the past year that were weakest.
                2. **Keep:** a few maths problems and some reading every day, so skills do not fade.
                3. **Look ahead:** read the first chapters of the coming year in the main subjects, lightly, to know what is coming.

                ## A holiday day that works

                - Study in the morning, before the day's plans begin.
                - Forty-five minutes of maths or science, a break, then thirty minutes of reading or writing.
                - The rest of the day is free, without guilt.

                ## Read for pleasure

                A holiday is the best time to build the reading habit that school terms leave no room for. Stories, biographies, a newspaper, in English and in the mother tongue. A child who reads through the break writes better in every subject afterwards.

                ## Learn something that is not in the syllabus

                Typing, cooking, a musical instrument, swimming, a little coding. Children who learn how to learn something new carry that confidence back to their school subjects.

                ## When the family is travelling

                Many families spend the break away from home, and families living abroad often spend it in their home town. A notebook and one textbook fit in any bag, and live online classes can continue from wherever there is a connection, at a time that suits the place. Tell the teacher the travel dates early, so that classes are moved and not missed.

                ## Before school reopens

                In the last week, return to school hours for sleeping and waking, arrange books and notes, and look once more at the chapters that were repaired.

                ## What to avoid

                - A timetable that fills the whole day. It will be dropped in three days.
                - Starting many new guide books.
                - Leaving all holiday homework to the final weekend.

                ## Where a teacher helps

                The break is the easiest time to close gaps, because school is not adding new chapters. A few one-to-one classes on the weak topics go a long way. [See the classes we teach]({home}/classes) or [plan the break with us]({home}/contact).
                """),
            new("jee-or-neet-with-school-how-to-balance", "JEE or NEET with school: how to balance both",
                "How Class 11 and 12 students can prepare for JEE or NEET without neglecting school: one base for both, a weekly balance, and when each kind of practice begins.",
                "JEE, NEET, class 12, class 11, entrance exams, board exam preparation",
                $"""
                Students who aim for engineering or medicine carry two targets through Classes 11 and 12: the board examination and an entrance examination. Treated as two separate courses, they are too much. Treated as one course practised in two ways, they are manageable.

                ## Can a student prepare for JEE or NEET and the board exams together?

                Yes, because both are built on the same Class 11 and 12 syllabus. Learn each chapter thoroughly once, from the textbook, then practise it in two ways: written answers for the board paper and timed objective questions for the entrance test.

                ## One base, two kinds of practice

                - The board paper rewards complete written steps, derivations, diagrams and exact wording.
                - Entrance tests reward speed, accuracy and choosing between close options.
                - Both need the same understanding underneath. Without it, neither kind of practice helps.

                ## Class 11 counts as much as Class 12

                Entrance tests draw on both years. Class 11 is where many students relax after Class 10, and where most of the later difficulty begins. Mechanics, the mole concept, chemical bonding, trigonometry and the basics of biology all return in Class 12 and in the tests.

                ## The textbook comes first

                For NEET in particular, biology questions stay very close to the NCERT textbook, so read it line by line. In physics and chemistry too, the textbook's examples and exercises should be finished before any large book of problems is opened.

                ## A weekly balance

                1. School days: the day's school work first, then one hour of objective questions on a chapter already learned.
                2. Weekends: one long block for the weakest subject and one timed test.
                3. Every week: one written answer session, so that writing speed is not lost.

                ## When to change the balance

                Check the dates of the tests first. JEE Main has a session before the board papers and another after them, while NEET comes after the boards. Before school examinations and the board papers, give more time to written practice without dropping objective questions altogether. After the board papers, give all of it to full-length entrance tests.

                ## Analyse every test

                A test is useful only when its mistakes are sorted: did not know, knew but made an error, ran out of time. Each kind needs a different cure.

                ## Protect sleep and health

                Two years is a long time. At least eight hours of sleep, regular meals and one free evening a week are part of the preparation, not a break from it.

                ## Keep a second plan

                Many good students do not get the seat they first hoped for, and there are many worthwhile courses. A student who knows this studies with less fear and often does better.

                ## Where a teacher helps

                In making sure a chapter is understood before problem practice begins, and in clearing the particular doubts that hold up a whole topic. [See the subjects we teach]({home}/classes) or [talk to us about a plan]({home}/contact).
                """),
        ];
    }
}
