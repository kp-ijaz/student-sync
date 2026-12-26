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
        var rows = await db.SitePosts.OrderByDescending(p => p.UpdatedAtUtc ?? p.CreatedAtUtc)
            .Select(p => new { p.Id, p.Title, p.Slug, p.IsPublished, p.PublishedAtUtc, Changed = p.UpdatedAtUtc ?? p.CreatedAtUtc, p.WordCount }).ToListAsync(ct);

        // Enquiries sent from the form under each post (a count only; the leads themselves are the marketing team's).
        var enquiries = await db.Leads.Where(l => l.SitePostId != null).GroupBy(l => l.SitePostId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var now = clock.UtcNow;
        return rows.Select(p => new SitePostListItemDto(p.Id, p.Title, p.Slug, p.IsPublished, p.PublishedAtUtc, p.Changed, p.WordCount)
        {
            Scheduled = p.IsPublished && p.PublishedAtUtc > now,
            Enquiries = enquiries.GetValueOrDefault(p.Id),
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
/// Ready-written articles offered to the admin as drafts. General study and tuition advice, plus how this system works
/// (one-to-one classes, prepaid hours, notes after class): no results, prices or quotes, which the admin adds in their
/// own words before publishing.
/// </summary>
public static class StarterPosts
{
    public sealed record Starter(string Slug, string Title, string Summary, string Keywords, string Body);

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
                "choosing a tutor, tuition centre, online tutor, parents guide",
                $"""
                Choosing a tutor is easier with a short list of questions. These seven tell you how the teaching is done and what you will be able to see as a parent.

                ## 1. Who exactly will teach my child?

                Ask for the teacher's name, subjects and experience, and whether the same teacher continues every week. A change of teacher every month makes steady progress hard.

                ## 2. Is the class one-to-one or a group?

                Both can work, but they are not the same thing. In a group, ask how many students there are. In a one-to-one class, ask how the teacher finds out what your child already knows.

                ## 3. Which syllabus and textbook will be followed?

                The teaching should follow your child's own board and textbook, chapter by chapter, so that tuition supports school instead of competing with it.

                ## 4. How will I know what was taught?

                Ask whether notes, homework and a short report are shared after class, and where you can see them.

                ## 5. How is progress measured?

                Marks in school tests are one sign. Regular short tests, corrected work and attendance are others. Ask to see how these are recorded.

                ## 6. What happens when we miss a class?

                Ask how to move a class, how much notice is needed and whether a missed class is charged.

                ## 7. How are fees counted?

                Monthly fees, per-class fees and prepaid hours all exist. Ask what you pay for, what happens to unused classes and whether hours can be used for more than one subject.

                ## What a good answer sounds like

                Clear answers are a good sign: a named teacher, a fixed weekly time, and a place where you can see what was taught. Vague answers to simple questions usually stay vague after you have paid.

                ## A last check

                Ask for a demo class and stay nearby while it happens. You will learn more in those minutes than from any brochure. [Book a free demo class with us]({home}/contact).
                """),
            new("helping-your-child-with-maths-at-home", "How to help your child with maths at home, even if you are not a maths person",
                "Practical ways a parent can support maths at home: daily practice, checking steps not answers, and knowing when extra help is needed.",
                "maths tuition, help with maths, maths practice, parents",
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
                "tuition hours, how much tuition, tuition schedule, parents guide",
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

                Sleep seven to eight hours, eat at regular times and take a short walk every day. A tired student loses more marks to careless mistakes than to hard questions.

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
        ];
    }
}
