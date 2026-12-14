using ModernLauncher.Models;

namespace ModernLauncher.Services;

internal static class WorkspaceMoves
{
    public static void Move(LauncherState state, Guid id, bool folder, Guid pageId, Guid deskId)
    {
        var destinationPage = state.Pages.First(p => p.Id == pageId);
        var destination = destinationPage.Groups.First(g => g.Id == deskId);
        if (!folder)
        {
            var source = state.Pages.SelectMany(p => p.Groups).First(g => g.Items.Any(i => i.Id == id));
            if (source.Id == destination.Id) return;
            var item = source.Items.First(i => i.Id == id);
            source.Items.Remove(item); destination.Items.Add(item);
            item.X = null; item.Y = null; item.DeskOrder = null; item.AutoPosition = true;
            item.Column = null; item.Row = null;
            return;
        }
        var sourcePage = state.Pages.First(p => p.Groups.Any(g => g.Id == id));
        var moving = sourcePage.Groups.First(g => g.Id == id);
        if (moving.IsDeskRoot) throw new InvalidOperationException("デスクのルートは移動できません。");
        var subtree = new HashSet<Guid> { id };
        while (true)
        {
            var count = subtree.Count;
            subtree.UnionWith(sourcePage.Groups.Where(g => g.ParentId.HasValue && subtree.Contains(g.ParentId.Value)).Select(g => g.Id).ToList());
            if (subtree.Count == count) break;
        }
        if (subtree.Contains(deskId)) throw new InvalidOperationException("自分や子フォルダの中へは移動できません。");
        if (sourcePage.Id != destinationPage.Id)
        {
            var groups = sourcePage.Groups.Where(g => subtree.Contains(g.Id)).ToList();
            sourcePage.Groups.RemoveAll(g => subtree.Contains(g.Id));
            destinationPage.Groups.AddRange(groups);
        }
        var parent = destination.IsDeskRoot ? null : (Guid?)deskId;
        if (moving.ParentId != parent || sourcePage.Id != destinationPage.Id)
        {
            moving.ParentId = parent;
            moving.X = null; moving.Y = null; moving.DeskOrder = null; moving.AutoPosition = true;
            moving.Column = null; moving.Row = null;
        }
    }
}
