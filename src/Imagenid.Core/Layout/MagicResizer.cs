using Imagenid.Core.Model;

namespace Imagenid.Core.Layout;

public static class MagicResizer
{
    public static void ResizeWithReflow(ProjectDocument doc, int newWidth, int newHeight, bool scaleUniformly = true)
    {
        int oldW = Math.Max(1, doc.Width);
        int oldH = Math.Max(1, doc.Height);
        newWidth = Math.Clamp(newWidth, 64, 8192);
        newHeight = Math.Clamp(newHeight, 64, 8192);

        float sx = (float)newWidth / oldW;
        float sy = (float)newHeight / oldH;
        float uniform = scaleUniformly ? Math.Min(sx, sy) : (sx + sy) * 0.5f;

        foreach (var obj in doc.Objects)
        {
            ReflowObject(obj, sx, sy, uniform);
        }

        for (int i = 0; i < doc.VerticalGuides.Count; i++)
            doc.VerticalGuides[i] *= sx;
        for (int i = 0; i < doc.HorizontalGuides.Count; i++)
            doc.HorizontalGuides[i] *= sy;

        doc.Width = newWidth;
        doc.Height = newHeight;
    }

    public static ProjectDocument CloneAndReflow(ProjectDocument source, int newWidth, int newHeight, string? suffix = null)
    {
        var copy = source.CloneStructureOnly();
        copy.Assets = new Dictionary<string, (string Extension, byte[] Data)>(source.Assets, StringComparer.OrdinalIgnoreCase);
        ResizeWithReflow(copy, newWidth, newHeight, scaleUniformly: true);
        if (!string.IsNullOrEmpty(suffix))
            copy.Metadata.Title = $"{source.Metadata.Title} {suffix}";
        return copy;
    }

    private static void ReflowObject(SceneObject obj, float sx, float sy, float uniform)
    {
        obj.X *= sx;
        obj.Y *= sy;
        obj.Width = Math.Max(8f, obj.Width * uniform);
        obj.Height = Math.Max(8f, obj.Height * uniform);

        if (obj is TextObject txt)
        {
            txt.FontSize = Math.Clamp(txt.FontSize * uniform, 6f, 480f);
            txt.MaxWidth = Math.Max(40f, txt.MaxWidth * sx);
            txt.LetterSpacing *= uniform;
            txt.Background.PaddingLeft *= uniform;
            txt.Background.PaddingRight *= uniform;
            txt.Background.PaddingTop *= uniform;
            txt.Background.PaddingBottom *= uniform;
            txt.Background.BorderRadius *= uniform;
        }
        else if (obj is ShapeObject sh)
        {
            sh.CornerRadius *= uniform;
            sh.CornerTL *= uniform;
            sh.CornerTR *= uniform;
            sh.CornerBR *= uniform;
            sh.CornerBL *= uniform;
        }
        else if (obj is DrawingObject dr)
        {
            foreach (var st in dr.Strokes)
            {
                st.Width = Math.Max(1f, st.Width * uniform);
                foreach (var pt in st.Points)
                {
                    pt.X *= sx;
                    pt.Y *= sy;
                }
            }
        }
        else if (obj is GroupObject grp)
        {
            foreach (var child in grp.Children)
                ReflowObject(child, sx, sy, uniform);
        }

        if (obj.Stroke.Enabled) obj.Stroke.Width = Math.Max(0.5f, obj.Stroke.Width * uniform);
        if (obj.Shadow.Enabled)
        {
            obj.Shadow.BlurRadius *= uniform;
            obj.Shadow.OffsetX *= sx;
            obj.Shadow.OffsetY *= sy;
        }
        if (obj.ThreeD.Enabled) obj.ThreeD.Depth = Math.Clamp(obj.ThreeD.Depth * uniform, 1f, 120f);
    }
}
