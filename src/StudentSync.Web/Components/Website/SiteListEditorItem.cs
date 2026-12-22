using StudentSync.Contracts;

namespace StudentSync.Web.Components.Website;

public sealed class SiteListEditorItem
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";

    public static List<SiteListEditorItem> From(IEnumerable<SiteItemDto> items) => items.Select(i => new SiteListEditorItem { Title = i.Title, Text = i.Text }).ToList();
    public static List<SiteItemDto> To(IEnumerable<SiteListEditorItem> items) => items.Select(i => new SiteItemDto(i.Title, i.Text)).ToList();
}
