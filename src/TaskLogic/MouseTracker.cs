using Bonsai;
using Bonsai.Harp;
using CoenRigs.Video;
using OpenCV.Net;
using System;
using System.ComponentModel;
using System.Reactive.Linq;
using System.Runtime.InteropServices;

/// <summary>A camera frame's pixels as 8-bit grey, row by row (a colour frame converted).</summary>
public static class Frames
{
    /// <summary>The image's grey pixels, <paramref name="stride"/> bytes a row; an 8-bit grey or BGR image only.</summary>
    public static byte[] Gray(IplImage image, out int width, out int height, out int stride)
    {
        if (image == null) throw new ArgumentNullException("image");
        if (image.Depth != IplDepth.U8 || (image.Channels != 1 && image.Channels != 3)) throw new InvalidOperationException("The overhead camera's frames must be 8-bit grey or BGR, not " + image.Depth + " with " + image.Channels + " channels.");
        var gray = image;
        if (image.Channels == 3)
        {
            gray = new IplImage(image.Size, IplDepth.U8, 1);
            CV.CvtColor(image, gray, ColorConversion.Bgr2Gray);
        }
        width = gray.Width;
        height = gray.Height;
        stride = gray.WidthStep;
        var pixels = new byte[stride * height];
        Marshal.Copy(gray.ImageData, pixels, 0, pixels.Length);
        if (!ReferenceEquals(gray, image)) gray.Dispose();
        return pixels;
    }
}

/// <summary>The largest blob of a frame (BlobFinder): its centroid and area in pixels; Found false (NaN, NaN, 0) when none is MinAreaPixels.</summary>
public class Blob
{
    public static readonly Blob None = new Blob(double.NaN, double.NaN, 0, false);

    public Blob(double x, double y, int area, bool found)
    {
        X = x;
        Y = y;
        Area = area;
        Found = found;
    }

    public double X { get; private set; }
    public double Y { get; private set; }
    public int Area { get; private set; }
    public bool Found { get; private set; }
}

/// <summary>
/// Finding the mouse in one grey frame, apart from Bonsai so a test can run it: each pixel darker than threshold (a dark
/// mouse) or brighter (a bright one) is the mouse's colour; the largest 4-connected blob of such pixels, if it has at least
/// minAreaPixels, is the mouse, at its centroid.
/// </summary>
public static class BlobFinder
{
    public static Blob Largest(byte[] gray, int width, int height, int stride, int threshold, bool mouseIsDark, int minAreaPixels)
    {
        if (gray == null || width < 1 || height < 1 || stride < width || gray.Length < stride * (height - 1) + width) throw new ArgumentException("BlobFinder: the frame's size does not match its pixels.");
        var seen = new bool[width * height];
        var stack = new int[width * height];
        int bestArea = 0;
        double bestX = 0, bestY = 0;
        for (int start = 0; start < width * height; start++)
        {
            if (seen[start] || !Mouse(gray[(start / width) * stride + start % width], threshold, mouseIsDark)) continue;
            int top = 0, area = 0;
            long sumX = 0, sumY = 0;
            stack[top++] = start;
            seen[start] = true;
            while (top > 0)
            {
                int at = stack[--top];
                int x = at % width, y = at / width;
                area++;
                sumX += x;
                sumY += y;
                if (x > 0) Push(gray, stride, width, threshold, mouseIsDark, seen, stack, ref top, x - 1, y);
                if (x < width - 1) Push(gray, stride, width, threshold, mouseIsDark, seen, stack, ref top, x + 1, y);
                if (y > 0) Push(gray, stride, width, threshold, mouseIsDark, seen, stack, ref top, x, y - 1);
                if (y < height - 1) Push(gray, stride, width, threshold, mouseIsDark, seen, stack, ref top, x, y + 1);
            }
            if (area > bestArea)
            {
                bestArea = area;
                bestX = (double)sumX / area;
                bestY = (double)sumY / area;
            }
        }
        return bestArea >= minAreaPixels && bestArea > 0 ? new Blob(bestX, bestY, bestArea, true) : Blob.None;
    }

    static bool Mouse(byte value, int threshold, bool mouseIsDark)
    {
        return mouseIsDark ? value < threshold : value > threshold;
    }

    static void Push(byte[] gray, int stride, int width, int threshold, bool mouseIsDark, bool[] seen, int[] stack, ref int top, int x, int y)
    {
        int at = y * width + x;
        if (seen[at] || !Mouse(gray[y * stride + x], threshold, mouseIsDark)) return;
        seen[at] = true;
        stack[top++] = at;
    }
}

[Combinator]
[Description("Finds the mouse in each overhead camera frame (BlobFinder: the largest blob darker, or brighter, than Threshold, of at least MinAreaPixels, at its centroid): a PositionSample with the frame's Harp time and frame id. Threshold, MouseIsDark and MinAreaPixels are rig.yml's ledArena tracking; unset, it refuses to run.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class MouseTracker
{
    public MouseTracker()
    {
        Threshold = -1;
    }

    [Description("The mouse's pixels are darker (MouseIsDark) or brighter than this grey level, 0 to 255 (rig.yml ledArena tracking.threshold); -1, unset, is refused.")]
    public int Threshold { get; set; }

    [Description("Whether the mouse is darker than the floor (rig.yml ledArena tracking.mouseIsDark); unset is refused.")]
    public bool? MouseIsDark { get; set; }

    [Description("The smallest blob that is the mouse, in pixels, 1 or more (rig.yml ledArena tracking.minAreaPixels); 0, unset, is refused.")]
    public int MinAreaPixels { get; set; }

    internal void CheckSet()
    {
        if (Threshold < 0 || Threshold > 255) throw new InvalidOperationException(Threshold < 0 ? "MouseTracker: Threshold is unset: map it from rig.yml's ledArena tracking.threshold." : "MouseTracker: Threshold " + Threshold + " is not 0 to 255.");
        if (!MouseIsDark.HasValue) throw new InvalidOperationException("MouseTracker: MouseIsDark is unset: map it from rig.yml's ledArena tracking.mouseIsDark.");
        if (MinAreaPixels <= 0) throw new InvalidOperationException("MouseTracker: MinAreaPixels is unset: map it from rig.yml's ledArena tracking.minAreaPixels.");
    }

    /// <summary>The sample of one grey frame at a Harp time and frame id.</summary>
    internal PositionSample Sample(byte[] gray, int width, int height, int stride, double harpTime, long frameId)
    {
        var blob = BlobFinder.Largest(gray, width, height, stride, Threshold, MouseIsDark.Value, MinAreaPixels);
        return new PositionSample(harpTime, frameId, blob.X, blob.Y, blob.Area, blob.Found);
    }

    public IObservable<PositionSample> Process(IObservable<Timestamped<VideoDataFrame>> source)
    {
        return Observable.Defer(() =>
        {
            CheckSet();
            return source.Select(frame =>
            {
                int width, height, stride;
                var gray = Frames.Gray(frame.Value.Image, out width, out height, out stride);
                return Sample(gray, width, height, stride, frame.Seconds, frame.Value.ChunkData.FrameID);
            });
        });
    }
}
