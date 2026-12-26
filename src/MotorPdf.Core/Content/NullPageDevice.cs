namespace MotorPdf.Core.Content;

/// <summary>A device that draws nothing, for reading a page for its text.</summary>
internal sealed class NullPageDevice(int width, int height) : IPageDevice
{
    public int Width { get; } = width;
    public int Height { get; } = height;

    public void SaveState() { }
    public void RestoreState() { }
    public void FillPath(PdfPath devicePath, FillRule rule, Paint paint, Compositing compositing, SoftMask? mask) { }
    public void StrokePath(PdfPath userPath, Matrix ctm, StrokeStyle style, Paint paint, Compositing compositing, SoftMask? mask) { }
    public void Clip(PdfPath devicePath, FillRule rule) { }
    public void DrawImage(ImageToDraw image, Matrix imageMatrix, Compositing compositing, SoftMask? mask) { }
    public void FillShading(IShading shading, Matrix ctm, Compositing compositing, SoftMask? mask) { }
    public void BeginGroup(TransparencyGroup group) { }
    public void EndGroup() { }
    public byte[] GetRgba() => [];
}
