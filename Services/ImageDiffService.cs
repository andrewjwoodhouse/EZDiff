// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using EZDiff.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace EZDiff.Services;

public static class ImageDiffService
{
    private const long MaxDecodedPixels = 16_000_000L; // ~4000x4000 safe interactive limit
    private const int MaxDecodedDimension = 4096;      // Prevents extreme aspect-ratio canvas overflow (e.g. 100000x1 vs 1x100000)

    private sealed record DecodedImage(int OriginalWidth, int OriginalHeight, int DecodedWidth, int DecodedHeight, byte[] BgraPixels);

    public static async Task<ImageDiffData> CompareImagesAsync(
        string originalPath,
        string newPath,
        int pixelTolerance = 0,
        CancellationToken cancellationToken = default)
    {
        pixelTolerance = Math.Clamp(pixelTolerance, 0, 255);

        Task<DecodedImage> origTask = DecodeToBgraAsync(originalPath, cancellationToken);
        Task<DecodedImage> newTask = DecodeToBgraAsync(newPath, cancellationToken);
        await Task.WhenAll(origTask, newTask);

        DecodedImage orig = origTask.Result;
        DecodedImage newer = newTask.Result;

        return await Task.Run(() => BuildDiffData(orig, newer, pixelTolerance, cancellationToken), cancellationToken);
    }

    public static ImageDiffData RecomputeWithTolerance(ImageDiffData existing, int pixelTolerance)
    {
        pixelTolerance = Math.Clamp(pixelTolerance, 0, 255);
        int w = existing.CanvasWidth;
        int h = existing.CanvasHeight;
        byte[] origBuf = existing.OriginalBgraPixels;
        byte[] newBuf = existing.NewBgraPixels;

        (byte[] diffBuf, long changedPixels) = ComputeDiffPixels(origBuf, newBuf, w, h, pixelTolerance, CancellationToken.None);

        return new ImageDiffData
        {
            OriginalWidth = existing.OriginalWidth,
            OriginalHeight = existing.OriginalHeight,
            NewWidth = existing.NewWidth,
            NewHeight = existing.NewHeight,
            CanvasWidth = w,
            CanvasHeight = h,
            OriginalBgraPixels = origBuf,
            NewBgraPixels = newBuf,
            DiffBgraPixels = diffBuf,
            ChangedPixelCount = changedPixels,
            TotalPixelCount = (long)w * h,
            PixelTolerance = pixelTolerance
        };
    }

    private static ImageDiffData BuildDiffData(
        DecodedImage orig,
        DecodedImage newer,
        int tolerance,
        CancellationToken cancellationToken)
    {
        int canvasW = Math.Max(orig.DecodedWidth, newer.DecodedWidth);
        int canvasH = Math.Max(orig.DecodedHeight, newer.DecodedHeight);

        byte[] origCanvas = PadToCanvas(orig.BgraPixels, orig.DecodedWidth, orig.DecodedHeight, canvasW, canvasH);
        byte[] newCanvas = PadToCanvas(newer.BgraPixels, newer.DecodedWidth, newer.DecodedHeight, canvasW, canvasH);

        (byte[] diffPixels, long changedPixels) = ComputeDiffPixels(origCanvas, newCanvas, canvasW, canvasH, tolerance, cancellationToken);

        return new ImageDiffData
        {
            OriginalWidth = orig.OriginalWidth,
            OriginalHeight = orig.OriginalHeight,
            NewWidth = newer.OriginalWidth,
            NewHeight = newer.OriginalHeight,
            CanvasWidth = canvasW,
            CanvasHeight = canvasH,
            OriginalBgraPixels = origCanvas,
            NewBgraPixels = newCanvas,
            DiffBgraPixels = diffPixels,
            ChangedPixelCount = changedPixels,
            TotalPixelCount = (long)canvasW * canvasH,
            PixelTolerance = tolerance
        };
    }

    private static (byte[] DiffPixels, long ChangedPixels) ComputeDiffPixels(
        byte[] origCanvas,
        byte[] newCanvas,
        int width,
        int height,
        int tolerance,
        CancellationToken cancellationToken)
    {
        int expectedBytes = checked(width * height * 4);
        int byteCount = Math.Min(expectedBytes, Math.Min(origCanvas.Length, newCanvas.Length));
        byteCount -= byteCount % 4;

        byte[] diff = new byte[expectedBytes];
        long changed = 0;

        for (int i = 0; i < byteCount; i += 4)
        {
            if ((i & 0x3FFFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            byte ob = origCanvas[i];
            byte og = origCanvas[i + 1];
            byte or_ = origCanvas[i + 2];
            byte oa = origCanvas[i + 3];

            byte nb = newCanvas[i];
            byte ng = newCanvas[i + 1];
            byte nr = newCanvas[i + 2];
            byte na = newCanvas[i + 3];

            int db = Math.Abs(ob - nb);
            int dg = Math.Abs(og - ng);
            int dr = Math.Abs(or_ - nr);
            int da = Math.Abs(oa - na);

            if (db > tolerance || dg > tolerance || dr > tolerance || da > tolerance)
            {
                changed++;
                // Vibrant magenta/coral highlight (#FF2D78) in BGRA
                diff[i] = 120;     // B
                diff[i + 1] = 45;  // G
                diff[i + 2] = 255; // R
                diff[i + 3] = 255; // A
            }
            else
            {
                // Dimmed grayscale context so unchanged structure stays legible behind highlights
                byte luma = (byte)(((or_ * 77 + og * 150 + ob * 29) >> 8) * 45 / 100);
                diff[i] = luma;
                diff[i + 1] = luma;
                diff[i + 2] = luma;
                diff[i + 3] = oa > 0 ? (byte)255 : (byte)0;
            }
        }

        return (diff, changed);
    }

    private static byte[] PadToCanvas(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        int expectedDst = checked(dstW * dstH * 4);
        if (srcW == dstW && srcH == dstH && src.Length >= expectedDst)
        {
            return src;
        }

        byte[] dst = new byte[expectedDst];
        int copyRowBytes = srcW * 4;
        int dstRowBytes = dstW * 4;

        for (int y = 0; y < srcH; y++)
        {
            int srcOffset = y * copyRowBytes;
            if (srcOffset >= src.Length) break;
            int available = Math.Min(copyRowBytes, src.Length - srcOffset);
            System.Buffer.BlockCopy(src, srcOffset, dst, y * dstRowBytes, available);
        }

        return dst;
    }

    private static async Task<DecodedImage> DecodeToBgraAsync(string filePath, CancellationToken cancellationToken)
    {
        await using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        using IRandomAccessStream ras = fs.AsRandomAccessStream();

        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(ras).AsTask(cancellationToken);
        int origW = (int)decoder.OrientedPixelWidth;
        int origH = (int)decoder.OrientedPixelHeight;
        if (origW <= 0 || origH <= 0)
        {
            throw new InvalidDataException($"Image '{Path.GetFileName(filePath)}' has invalid dimensions ({origW}×{origH}).");
        }

        BitmapTransform transform = new();
        int targetW = origW;
        int targetH = origH;

        double dimScale = Math.Min(1.0, Math.Min((double)MaxDecodedDimension / origW, (double)MaxDecodedDimension / origH));
        long totalPixels = (long)origW * origH;
        double areaScale = totalPixels > MaxDecodedPixels ? Math.Sqrt((double)MaxDecodedPixels / totalPixels) : 1.0;
        double scale = Math.Min(dimScale, areaScale);

        if (scale < 1.0)
        {
            targetW = Math.Max(1, (int)(origW * scale));
            targetH = Math.Max(1, (int)(origH * scale));
            transform.ScaledWidth = (uint)targetW;
            transform.ScaledHeight = (uint)targetH;
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        PixelDataProvider provider = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(cancellationToken);

        byte[] pixels = provider.DetachPixelData();
        return new DecodedImage(origW, origH, targetW, targetH, pixels);
    }
}

