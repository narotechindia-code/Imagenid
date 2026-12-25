using Imagenid.Core.History;
using Imagenid.Core.Model;

namespace Imagenid.App.Services;

public sealed class DocumentTab
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..10];
    public ProjectDocument Document { get; set; }
    public UndoRedoManager History { get; } = new();
    public string? FilePath { get; set; }
    public bool IsDirty { get; set; }
    public HashSet<string> SelectedIds { get; } = [];
    public string? ActivePerspectiveObjectId { get; set; }
    public float Zoom { get; set; } = 0.65f;
    public float PanX { get; set; }
    public float PanY { get; set; }
    public bool HasViewportInitialized { get; set; }

    public string DisplayTitle
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Document.Metadata.Title) ? "Untitled" : Document.Metadata.Title;
            return IsDirty ? $"{title} •" : title;
        }
    }

    public DocumentTab(ProjectDocument doc, string? filePath = null)
    {
        Document = doc;
        FilePath = filePath;
        History.Reset(doc);
    }
}
