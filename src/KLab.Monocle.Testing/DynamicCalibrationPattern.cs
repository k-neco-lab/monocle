using System.Runtime.InteropServices;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

public enum CalibrationSceneMode
{
    LocalDirtyRect = 1,
    FullScreenSweep = 2,
}

public enum CalibrationPixelFormat
{
    Bgra8 = 0,
    Rgba8 = 1,
}

public readonly record struct CalibrationRgb24(byte R, byte G, byte B)
{
    public uint ColorRef => (uint)(R | (G << 8) | (B << 16));
}

/// <summary>
/// Accumulated defect and frame counters produced by <see cref="DynamicCalibrationPattern"/>
/// and <see cref="FullFrameAuditor"/>.
/// </summary>
public sealed class DynamicFrameAuditStats
{
    public long FramesAudited { get; internal set; }
    public long FramesValid { get; internal set; }
    public long LocalModeFrames { get; internal set; }
    public long FullModeFrames { get; internal set; }
    public long ResizesObserved { get; internal set; }
    public long BlackWhiteFlicker { get; internal set; }
    public long FlickerBack { get; internal set; }
    public long MisalignmentOrCrop { get; internal set; }
    public long FlipOrRotation { get; internal set; }
    public long CrossBleed { get; internal set; }
    public long Tearing { get; internal set; }
    public long Ghosting { get; internal set; }
    public long ResizeCorruption { get; internal set; }
    public long CorruptOther { get; internal set; }
    public string FirstFailure { get; internal set; } = string.Empty;

    public int LastWidth { get; internal set; }
    public int LastHeight { get; internal set; }
    public int LastFrameSeq { get; internal set; } = -1;
    public int MaxFrameSeqSeen { get; internal set; } = -1;

    public long TotalDefects =>
        BlackWhiteFlicker + FlickerBack + MisalignmentOrCrop + FlipOrRotation +
        CrossBleed + Tearing + Ghosting + ResizeCorruption + CorruptOther;

    public void Reset()
    {
        FramesAudited = 0;
        FramesValid = 0;
        LocalModeFrames = 0;
        FullModeFrames = 0;
        ResizesObserved = 0;
        BlackWhiteFlicker = 0;
        FlickerBack = 0;
        MisalignmentOrCrop = 0;
        FlipOrRotation = 0;
        CrossBleed = 0;
        Tearing = 0;
        Ghosting = 0;
        ResizeCorruption = 0;
        CorruptOther = 0;
        FirstFailure = string.Empty;
        LastWidth = 0;
        LastHeight = 0;
        LastFrameSeq = -1;
        MaxFrameSeqSeen = -1;
    }

    internal void RecordFirstFailure(string message)
    {
        if (string.IsNullOrEmpty(FirstFailure))
        {
            FirstFailure = message;
        }
    }
}

/// <summary>
/// Deterministic high-refresh dynamic calibration pattern generator and pixel-level verifier.
/// Encodes 4 independent corner markers, 4 outer border strips, a Screen ID anti-cross-bleed band,
/// a scene-mode marker, triple-synchronized 12-bit frame-sequence barcodes, and moving sweep slots
/// to deterministically catch tearing, ghosting, cross-bleed, flicker-back, flips, crops, and resize corruption.
/// </summary>
public static class DynamicCalibrationPattern
{
    public const int BarcodeBits = 12;
    public const int BarcodeCells = BarcodeBits + 2; // [LeftGuard, b11..b0, RightGuard]
    public const int LocalSweepSlots = 12;
    public const int FullSweepSlots = 16;
    public const int SupportedScreenCount = 3;

    public static readonly CalibrationRgb24 Background = new(42, 46, 54);
    public static readonly CalibrationRgb24 BorderTop = new(0, 225, 235);
    public static readonly CalibrationRgb24 BorderBottom = new(235, 0, 225);
    public static readonly CalibrationRgb24 BorderLeft = new(235, 220, 0);
    public static readonly CalibrationRgb24 BorderRight = new(245, 130, 0);

    public static readonly CalibrationRgb24 CornerTL = new(235, 30, 30);
    public static readonly CalibrationRgb24 CornerTR = new(30, 230, 40);
    public static readonly CalibrationRgb24 CornerBL = new(30, 80, 240);
    public static readonly CalibrationRgb24 CornerBR = new(240, 235, 125);

    public static readonly CalibrationRgb24 ScreenId0 = new(230, 25, 45);
    public static readonly CalibrationRgb24 ScreenId1 = new(25, 75, 235);
    public static readonly CalibrationRgb24 ScreenId2 = new(25, 215, 65);

    public static readonly CalibrationRgb24 ModeLocal = new(0, 185, 165);
    public static readonly CalibrationRgb24 ModeFull = new(175, 65, 225);

    public static readonly CalibrationRgb24 BarcodeGuardL = new(0, 225, 235);
    public static readonly CalibrationRgb24 BarcodeGuardR = new(235, 0, 225);
    public static readonly CalibrationRgb24 BarcodeBit1 = new(110, 245, 80);
    public static readonly CalibrationRgb24 BarcodeBit0 = new(45, 35, 135);

    public static readonly CalibrationRgb24 SweepActive = new(250, 225, 30);

    public static CalibrationRgb24 ColorForScreen(int screenId) => screenId switch
    {
        0 => ScreenId0,
        1 => ScreenId1,
        2 => ScreenId2,
        _ => throw new ArgumentOutOfRangeException(nameof(screenId), screenId, $"Screen ID must be in [0, {SupportedScreenCount - 1}]."),
    };

    public static int BorderThickness(int width, int height) =>
        Math.Max(6, (int)Math.Round(Math.Min(width, height) * 0.008));

    public static PixelRect NormRect(int width, int height, double x0, double y0, double x1, double y1)
    {
        int l = Math.Clamp((int)Math.Round(width * x0), 0, width);
        int t = Math.Clamp((int)Math.Round(height * y0), 0, height);
        int r = Math.Clamp((int)Math.Round(width * x1), l, width);
        int b = Math.Clamp((int)Math.Round(height * y1), t, height);
        return new PixelRect(l, t, r - l, b - t);
    }

    public static PixelRect LocalDirtyZone(int w, int h) => NormRect(w, h, 0.40, 0.40, 0.60, 0.60);
    public static PixelRect LocalBarcodeRect(int w, int h) => NormRect(w, h, 0.41, 0.41, 0.59, 0.48);
    public static PixelRect LocalSweepRect(int w, int h) => NormRect(w, h, 0.41, 0.50, 0.59, 0.59);

    public static PixelRect TopBarcodeRect(int w, int h) => NormRect(w, h, 0.16, 0.06, 0.84, 0.12);
    public static PixelRect MidBarcodeRect(int w, int h) => NormRect(w, h, 0.16, 0.47, 0.84, 0.53);
    public static PixelRect BotBarcodeRect(int w, int h) => NormRect(w, h, 0.16, 0.88, 0.84, 0.94);

    public static PixelRect FullSweepUpperRect(int w, int h) => NormRect(w, h, 0.10, 0.26, 0.90, 0.43);
    public static PixelRect FullSweepLowerRect(int w, int h) => NormRect(w, h, 0.10, 0.57, 0.90, 0.84);

    public static PixelRect ModeMarkerRect(int w, int h) => NormRect(w, h, 0.08, 0.07, 0.13, 0.11);
    public static PixelRect ScreenIdRect(int w, int h) => NormRect(w, h, 0.16, 0.16, 0.84, 0.22);

    public static PixelRect CornerRectTL(int w, int h) => NormRect(w, h, 0.015, 0.015, 0.060, 0.060);
    public static PixelRect CornerRectTR(int w, int h) => NormRect(w, h, 0.940, 0.015, 0.985, 0.060);
    public static PixelRect CornerRectBL(int w, int h) => NormRect(w, h, 0.015, 0.940, 0.060, 0.985);
    public static PixelRect CornerRectBR(int w, int h) => NormRect(w, h, 0.940, 0.940, 0.985, 0.985);

    public static PixelRect CellRect(PixelRect band, int index, int count)
    {
        int x0 = band.X + (int)Math.Round(band.Width * (index / (double)count));
        int x1 = band.X + (int)Math.Round(band.Width * ((index + 1) / (double)count));
        return new PixelRect(x0, band.Y, Math.Max(1, x1 - x0), band.Height);
    }

    // ---- Disjoint RGB Color Matchers (tolerant to sRGB rounding & mild sampling) ----

    public static bool IsBlack(CalibrationRgb24 c) => c.R < 14 && c.G < 14 && c.B < 14;
    public static bool IsWhite(CalibrationRgb24 c) => c.R > 246 && c.G > 246 && c.B > 246;
    public static bool IsBackground(CalibrationRgb24 c) =>
        c.R is >= 20 and <= 82 && c.G is >= 22 and <= 86 && c.B is >= 28 and <= 94 &&
        Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 32;

    public static bool IsBorderTop(CalibrationRgb24 c) => c.R < 75 && c.G > 165 && c.B > 170;
    public static bool IsBorderBottom(CalibrationRgb24 c) => c.R > 170 && c.G < 75 && c.B > 165;
    public static bool IsBorderLeft(CalibrationRgb24 c) => c.R > 170 && c.G > 155 && c.B < 75;
    public static bool IsBorderRight(CalibrationRgb24 c) => c.R > 180 && c.G is >= 75 and <= 180 && c.B < 65;

    public static bool IsCornerTL(CalibrationRgb24 c) => c.R > 170 && c.G < 85 && c.B < 85;
    public static bool IsCornerTR(CalibrationRgb24 c) => c.R < 85 && c.G > 170 && c.B < 95;
    public static bool IsCornerBL(CalibrationRgb24 c) => c.R < 85 && c.G < 135 && c.B > 175;
    public static bool IsCornerBR(CalibrationRgb24 c) => c.R > 175 && c.G > 170 && c.B is >= 75 and <= 175;

    public static bool IsScreen0(CalibrationRgb24 c) => c.R > 165 && c.G < 85 && c.B < 100;
    public static bool IsScreen1(CalibrationRgb24 c) => c.R < 85 && c.G < 135 && c.B > 170;
    public static bool IsScreen2(CalibrationRgb24 c) => c.R < 85 && c.G > 160 && c.B < 120;

    public static bool IsModeLocal(CalibrationRgb24 c) => c.R < 70 && c.G > 130 && c.B > 115;
    public static bool IsModeFull(CalibrationRgb24 c) => c.R > 120 && c.G < 120 && c.B > 165;

    public static bool IsBarcodeBit1(CalibrationRgb24 c) => c.G > 175 && (c.G - c.R) > 65 && (c.G - c.B) > 85;
    public static bool IsBarcodeBit0(CalibrationRgb24 c) => c.B > 90 && (c.B - c.R) > 35 && (c.B - c.G) > 40 && c.R < 95 && c.G < 90;
    public static bool IsSweepActive(CalibrationRgb24 c) => c.R > 180 && c.G > 160 && c.B < 90;

    // ---- Software Canvas Renderer (BGRA8 / RGBA8) ----

    public static void FillRect(
        Span<byte> buffer,
        int width,
        int height,
        PixelRect rect,
        CalibrationRgb24 color,
        CalibrationPixelFormat format = CalibrationPixelFormat.Bgra8,
        int rowPitch = 0)
    {
        if (width <= 0 || height <= 0) return;
        int stride = rowPitch > 0 ? rowPitch : width * 4;
        PixelRect clamped = rect.ClampTo(width, height);
        if (clamped.IsEmpty) return;

        bool bgra = format == CalibrationPixelFormat.Bgra8;
        byte c0 = bgra ? color.B : color.R;
        byte c1 = color.G;
        byte c2 = bgra ? color.R : color.B;

        int xEnd = clamped.X + clamped.Width;
        int yEnd = clamped.Y + clamped.Height;
        for (int y = clamped.Y; y < yEnd; y++)
        {
            int idx = y * stride + clamped.X * 4;
            int end = y * stride + xEnd * 4;
            while (idx < end)
            {
                buffer[idx] = c0;
                buffer[idx + 1] = c1;
                buffer[idx + 2] = c2;
                buffer[idx + 3] = 255;
                idx += 4;
            }
        }
    }

    public static void RenderStaticBase(
        Span<byte> buffer,
        int width,
        int height,
        int screenId,
        CalibrationSceneMode mode,
        CalibrationPixelFormat format = CalibrationPixelFormat.Bgra8,
        int rowPitch = 0)
    {
        ValidateCanvas(buffer.Length, width, height, rowPitch);
        CalibrationRgb24 screenColor = ColorForScreen(screenId);

        FillRect(buffer, width, height, new PixelRect(0, 0, width, height), Background, format, rowPitch);

        int bt = BorderThickness(width, height);
        FillRect(buffer, width, height, new PixelRect(0, 0, width, bt), BorderTop, format, rowPitch);
        FillRect(buffer, width, height, new PixelRect(0, height - bt, width, bt), BorderBottom, format, rowPitch);
        FillRect(buffer, width, height, new PixelRect(0, bt, bt, Math.Max(0, height - bt * 2)), BorderLeft, format, rowPitch);
        FillRect(buffer, width, height, new PixelRect(width - bt, bt, bt, Math.Max(0, height - bt * 2)), BorderRight, format, rowPitch);

        FillRect(buffer, width, height, CornerRectTL(width, height), CornerTL, format, rowPitch);
        FillRect(buffer, width, height, CornerRectTR(width, height), CornerTR, format, rowPitch);
        FillRect(buffer, width, height, CornerRectBL(width, height), CornerBL, format, rowPitch);
        FillRect(buffer, width, height, CornerRectBR(width, height), CornerBR, format, rowPitch);

        FillRect(buffer, width, height, ModeMarkerRect(width, height), mode == CalibrationSceneMode.LocalDirtyRect ? ModeLocal : ModeFull, format, rowPitch);
        FillRect(buffer, width, height, ScreenIdRect(width, height), screenColor, format, rowPitch);
    }

    public static void RenderBarcode(
        Span<byte> buffer,
        int width,
        int height,
        PixelRect band,
        int frameSeq,
        CalibrationPixelFormat format = CalibrationPixelFormat.Bgra8,
        int rowPitch = 0)
    {
        int seq12 = frameSeq & 0xFFF;
        FillRect(buffer, width, height, CellRect(band, 0, BarcodeCells), BarcodeGuardL, format, rowPitch);
        for (int bit = 0; bit < BarcodeBits; bit++)
        {
            bool one = ((seq12 >> (BarcodeBits - 1 - bit)) & 1) != 0;
            FillRect(buffer, width, height, CellRect(band, bit + 1, BarcodeCells), one ? BarcodeBit1 : BarcodeBit0, format, rowPitch);
        }
        FillRect(buffer, width, height, CellRect(band, BarcodeCells - 1, BarcodeCells), BarcodeGuardR, format, rowPitch);
    }

    public static void RenderFullFrame(
        Span<byte> buffer,
        int width,
        int height,
        int screenId,
        CalibrationSceneMode mode,
        int frameSeq,
        CalibrationPixelFormat format = CalibrationPixelFormat.Bgra8,
        int rowPitch = 0)
    {
        RenderStaticBase(buffer, width, height, screenId, mode, format, rowPitch);
        if (mode == CalibrationSceneMode.LocalDirtyRect)
        {
            RenderBarcode(buffer, width, height, LocalBarcodeRect(width, height), frameSeq, format, rowPitch);
            int slot = Math.Abs(frameSeq) % LocalSweepSlots;
            FillRect(buffer, width, height, CellRect(LocalSweepRect(width, height), slot, LocalSweepSlots), SweepActive, format, rowPitch);
        }
        else
        {
            RenderBarcode(buffer, width, height, TopBarcodeRect(width, height), frameSeq, format, rowPitch);
            RenderBarcode(buffer, width, height, MidBarcodeRect(width, height), frameSeq, format, rowPitch);
            RenderBarcode(buffer, width, height, BotBarcodeRect(width, height), frameSeq, format, rowPitch);
            int slot = Math.Abs(frameSeq) % FullSweepSlots;
            FillRect(buffer, width, height, CellRect(FullSweepUpperRect(width, height), slot, FullSweepSlots), SweepActive, format, rowPitch);
            FillRect(buffer, width, height, CellRect(FullSweepLowerRect(width, height), slot, FullSweepSlots), SweepActive, format, rowPitch);
        }
    }

    /// <summary>
    /// Incrementally updates only the dynamic regions (barcodes + active sweep slot) for high-refresh generation,
    /// returning the dirty <see cref="PixelRect"/> modified on the canvas.
    /// </summary>
    public static PixelRect UpdateDynamic(
        Span<byte> buffer,
        int width,
        int height,
        CalibrationSceneMode mode,
        int prevFrameSeq,
        int frameSeq,
        CalibrationPixelFormat format = CalibrationPixelFormat.Bgra8,
        int rowPitch = 0)
    {
        ValidateCanvas(buffer.Length, width, height, rowPitch);
        if (mode == CalibrationSceneMode.LocalDirtyRect)
        {
            RenderBarcode(buffer, width, height, LocalBarcodeRect(width, height), frameSeq, format, rowPitch);
            PixelRect sweepBand = LocalSweepRect(width, height);
            if (prevFrameSeq >= 0)
            {
                int prevSlot = Math.Abs(prevFrameSeq) % LocalSweepSlots;
                FillRect(buffer, width, height, CellRect(sweepBand, prevSlot, LocalSweepSlots), Background, format, rowPitch);
            }
            int currSlot = Math.Abs(frameSeq) % LocalSweepSlots;
            FillRect(buffer, width, height, CellRect(sweepBand, currSlot, LocalSweepSlots), SweepActive, format, rowPitch);
            return LocalDirtyZone(width, height);
        }
        else
        {
            RenderBarcode(buffer, width, height, TopBarcodeRect(width, height), frameSeq, format, rowPitch);
            RenderBarcode(buffer, width, height, MidBarcodeRect(width, height), frameSeq, format, rowPitch);
            RenderBarcode(buffer, width, height, BotBarcodeRect(width, height), frameSeq, format, rowPitch);
            PixelRect upper = FullSweepUpperRect(width, height);
            PixelRect lower = FullSweepLowerRect(width, height);
            if (prevFrameSeq >= 0)
            {
                int prevSlot = Math.Abs(prevFrameSeq) % FullSweepSlots;
                FillRect(buffer, width, height, CellRect(upper, prevSlot, FullSweepSlots), Background, format, rowPitch);
                FillRect(buffer, width, height, CellRect(lower, prevSlot, FullSweepSlots), Background, format, rowPitch);
            }
            int currSlot = Math.Abs(frameSeq) % FullSweepSlots;
            FillRect(buffer, width, height, CellRect(upper, currSlot, FullSweepSlots), SweepActive, format, rowPitch);
            FillRect(buffer, width, height, CellRect(lower, currSlot, FullSweepSlots), SweepActive, format, rowPitch);
            return new PixelRect(0, 0, width, height);
        }
    }

    // ---- Full-Frame Pixel Inspector ----

    public static void AuditBuffer(
        ReadOnlySpan<byte> buffer,
        int width,
        int height,
        int rowPitch,
        CalibrationPixelFormat format,
        int expectedScreenId,
        DynamicFrameAuditStats stats,
        bool isNativeScale = true)
    {
        ArgumentNullException.ThrowIfNull(stats);
        _ = ColorForScreen(expectedScreenId);
        int stride = rowPitch > 0 ? rowPitch : width * 4;
        ValidateCanvas(buffer.Length, width, height, stride);

        unsafe
        {
            fixed (byte* p = buffer)
            {
                AuditMappedPointer((nint)p, stride, width, height, format, expectedScreenId, stats, isNativeScale);
            }
        }
    }

    public static void AuditMappedPointer(
        nint dataPtr,
        int rowPitch,
        int width,
        int height,
        CalibrationPixelFormat format,
        int expectedScreenId,
        DynamicFrameAuditStats stats,
        bool isNativeScale = true)
    {
        ArgumentNullException.ThrowIfNull(stats);
        _ = ColorForScreen(expectedScreenId);
        if (dataPtr == nint.Zero)
        {
            throw new ArgumentException("Data pointer cannot be zero.", nameof(dataPtr));
        }
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Frame dimensions must be positive.");
        }
        if (rowPitch < width * 4)
        {
            throw new ArgumentOutOfRangeException(nameof(rowPitch), rowPitch, "Row pitch must be at least width * 4 bytes.");
        }

        bool bgraOrder = format == CalibrationPixelFormat.Bgra8;

        CalibrationRgb24 ReadPx(int x, int y)
        {
            int cx = Math.Clamp(x, 0, width - 1);
            int cy = Math.Clamp(y, 0, height - 1);
            int off = cy * rowPitch + cx * 4;
            byte c0 = Marshal.ReadByte(dataPtr, off);
            byte c1 = Marshal.ReadByte(dataPtr, off + 1);
            byte c2 = Marshal.ReadByte(dataPtr, off + 2);
            return bgraOrder ? new CalibrationRgb24(c2, c1, c0) : new CalibrationRgb24(c0, c1, c2);
        }

        CalibrationRgb24 ReadNorm(double fx, double fy) => ReadPx((int)Math.Round(width * fx), (int)Math.Round(height * fy));

        stats.FramesAudited++;
        bool resizedThisFrame = stats.LastWidth > 0 && (stats.LastWidth != width || stats.LastHeight != height);
        if (resizedThisFrame)
        {
            stats.ResizesObserved++;
        }
        stats.LastWidth = width;
        stats.LastHeight = height;

        void Fail(Action incrementCounter, string msg)
        {
            incrementCounter();
            if (resizedThisFrame)
            {
                stats.ResizeCorruption++;
            }
            stats.RecordFirstFailure($"[{width}x{height} seq={stats.LastFrameSeq}] {msg}");
        }

        // 1. Full-frame black/white flicker check (5x5 grid).
        int blackHits = 0;
        int whiteHits = 0;
        const int gridN = 5;
        for (int gy = 0; gy < gridN; gy++)
        {
            for (int gx = 0; gx < gridN; gx++)
            {
                CalibrationRgb24 p = ReadNorm((gx + 0.5) / gridN, (gy + 0.5) / gridN);
                if (IsBlack(p)) blackHits++;
                else if (IsWhite(p)) whiteHits++;
            }
        }
        if (blackHits >= 20)
        {
            Fail(() => stats.BlackWhiteFlicker++, $"BLACK_FLICKER({blackHits}/25 black)");
            return;
        }
        if (whiteHits >= 20)
        {
            Fail(() => stats.BlackWhiteFlicker++, $"WHITE_FLICKER({whiteHits}/25 white)");
            return;
        }

        // 2. Screen ID band (3 horizontal probes catching cross-display bleed).
        CalibrationRgb24 sidL = ReadNorm(0.25, 0.19);
        CalibrationRgb24 sidC = ReadNorm(0.50, 0.19);
        CalibrationRgb24 sidR = ReadNorm(0.75, 0.19);
        static bool MatchesScreen(CalibrationRgb24 c, int s) => s switch
        {
            0 => IsScreen0(c),
            1 => IsScreen1(c),
            _ => IsScreen2(c),
        };
        static bool MatchesOtherScreen(CalibrationRgb24 c, int s) => s switch
        {
            0 => IsScreen1(c) || IsScreen2(c),
            1 => IsScreen0(c) || IsScreen2(c),
            _ => IsScreen0(c) || IsScreen1(c),
        };
        if (!MatchesScreen(sidL, expectedScreenId) || !MatchesScreen(sidC, expectedScreenId) || !MatchesScreen(sidR, expectedScreenId))
        {
            if (MatchesOtherScreen(sidC, expectedScreenId) || MatchesOtherScreen(sidL, expectedScreenId) || MatchesOtherScreen(sidR, expectedScreenId))
            {
                Fail(() => stats.CrossBleed++, $"CROSS_BLEED(expected=Screen{expectedScreenId}, got=RGB({sidC.R},{sidC.G},{sidC.B}))");
            }
            else if (IsBlack(sidC) || IsWhite(sidC))
            {
                Fail(() => stats.BlackWhiteFlicker++, $"SCREEN_ID_FLICKER(got=RGB({sidC.R},{sidC.G},{sidC.B}))");
            }
            else
            {
                Fail(() => stats.MisalignmentOrCrop++, $"SCREEN_ID_MISMATCH(expected=Screen{expectedScreenId}, got=RGB({sidC.R},{sidC.G},{sidC.B}))");
            }
            return;
        }

        // 3. Four independent corners (catches flips, 180-deg rotation, misalignment, crop).
        CalibrationRgb24 cTL = ReadNorm(0.0375, 0.0375);
        CalibrationRgb24 cTR = ReadNorm(0.9625, 0.0375);
        CalibrationRgb24 cBL = ReadNorm(0.0375, 0.9625);
        CalibrationRgb24 cBR = ReadNorm(0.9625, 0.9625);
        if (!IsCornerTL(cTL) || !IsCornerTR(cTR) || !IsCornerBL(cBL) || !IsCornerBR(cBR))
        {
            bool hFlip = IsCornerTR(cTL) && IsCornerTL(cTR) && IsCornerBR(cBL) && IsCornerBL(cBR);
            bool vFlip = IsCornerBL(cTL) && IsCornerBR(cTR) && IsCornerTL(cBL) && IsCornerTR(cBR);
            bool rot180 = IsCornerBR(cTL) && IsCornerBL(cTR) && IsCornerTR(cBL) && IsCornerTL(cBR);
            if (hFlip || vFlip || rot180)
            {
                Fail(() => stats.FlipOrRotation++, $"FLIP_OR_ROTATE(h={hFlip},v={vFlip},r180={rot180})");
            }
            else
            {
                Fail(() => stats.MisalignmentOrCrop++,
                    $"CORNER_MISMATCH(TL={cTL.R},{cTL.G},{cTL.B} TR={cTR.R},{cTR.G},{cTR.B} BL={cBL.R},{cBL.G},{cBL.B} BR={cBR.R},{cBR.G},{cBR.B})");
            }
            return;
        }

        // 4. Outer borders + inner background margins.
        CalibrationRgb24 eTop = ReadPx(width / 2, 0);
        CalibrationRgb24 eBot = ReadPx(width / 2, height - 1);
        CalibrationRgb24 eLeft = ReadPx(0, height / 2);
        CalibrationRgb24 eRight = ReadPx(width - 1, height / 2);
        if (!IsBorderTop(eTop) || !IsBorderBottom(eBot) || !IsBorderLeft(eLeft) || !IsBorderRight(eRight))
        {
            Fail(() => stats.MisalignmentOrCrop++,
                $"BORDER_EDGE_MISMATCH(T={eTop.R},{eTop.G},{eTop.B} B={eBot.R},{eBot.G},{eBot.B} L={eLeft.R},{eLeft.G},{eLeft.B} R={eRight.R},{eRight.G},{eRight.B})");
            return;
        }

        int bt = BorderThickness(width, height);
        int bgOffset = isNativeScale ? bt + 3 : Math.Max(14, (int)Math.Round(Math.Min(width, height) * 0.018));
        CalibrationRgb24 bgTop = ReadPx(width / 2, bgOffset);
        CalibrationRgb24 bgBot = ReadPx(width / 2, height - 1 - bgOffset);
        CalibrationRgb24 bgLeft = ReadPx(bgOffset, height / 2);
        CalibrationRgb24 bgRight = ReadPx(width - 1 - bgOffset, height / 2);
        if (!IsBackground(bgTop) || !IsBackground(bgBot) || !IsBackground(bgLeft) || !IsBackground(bgRight))
        {
            Fail(() => stats.MisalignmentOrCrop++,
                $"BORDER_SHIFT_OR_STRETCH(offset={bgOffset} bgT={bgTop.R},{bgTop.G},{bgTop.B} bgB={bgBot.R},{bgBot.G},{bgBot.B} bgL={bgLeft.R},{bgLeft.G},{bgLeft.B} bgR={bgRight.R},{bgRight.G},{bgRight.B})");
            return;
        }

        // 5. Scene mode marker.
        CalibrationRgb24 modePx = ReadNorm(0.105, 0.090);
        CalibrationSceneMode mode;
        if (IsModeLocal(modePx))
        {
            mode = CalibrationSceneMode.LocalDirtyRect;
            stats.LocalModeFrames++;
        }
        else if (IsModeFull(modePx))
        {
            mode = CalibrationSceneMode.FullScreenSweep;
            stats.FullModeFrames++;
        }
        else
        {
            Fail(() => stats.CorruptOther++, $"UNKNOWN_MODE_MARKER(RGB({modePx.R},{modePx.G},{modePx.B}))");
            return;
        }

        bool TryDecodeBarcode(PixelRect band, out int seq, out string err)
        {
            seq = -1;
            err = string.Empty;
            int cy = band.Y + band.Height / 2;
            PixelRect gL = CellRect(band, 0, BarcodeCells);
            PixelRect gR = CellRect(band, BarcodeCells - 1, BarcodeCells);
            CalibrationRgb24 pL = ReadPx(gL.X + gL.Width / 2, cy);
            CalibrationRgb24 pR = ReadPx(gR.X + gR.Width / 2, cy);
            if (!IsBorderTop(pL) || !IsBorderBottom(pR))
            {
                err = $"BARCODE_GUARD_BAD(L={pL.R},{pL.G},{pL.B} R={pR.R},{pR.G},{pR.B})";
                return false;
            }
            int val = 0;
            for (int bit = 0; bit < BarcodeBits; bit++)
            {
                PixelRect cell = CellRect(band, bit + 1, BarcodeCells);
                CalibrationRgb24 p = ReadPx(cell.X + cell.Width / 2, cy);
                if (IsBarcodeBit1(p))
                {
                    val = (val << 1) | 1;
                }
                else if (IsBarcodeBit0(p))
                {
                    val <<= 1;
                }
                else
                {
                    err = $"BARCODE_BIT{bit}_CORRUPT(RGB({p.R},{p.G},{p.B}))";
                    return false;
                }
            }
            seq = val;
            return true;
        }

        int decodedSeq;
        if (mode == CalibrationSceneMode.LocalDirtyRect)
        {
            if (!TryDecodeBarcode(LocalBarcodeRect(width, height), out decodedSeq, out string bErr))
            {
                Fail(() => stats.CorruptOther++, "LOCAL_" + bErr);
                return;
            }

            PixelRect sweepBand = LocalSweepRect(width, height);
            int sy = sweepBand.Y + sweepBand.Height / 2;
            int activeSlot = decodedSeq % LocalSweepSlots;
            for (int s = 0; s < LocalSweepSlots; s++)
            {
                PixelRect cell = CellRect(sweepBand, s, LocalSweepSlots);
                CalibrationRgb24 p = ReadPx(cell.X + cell.Width / 2, sy);
                if (s == activeSlot)
                {
                    if (!IsSweepActive(p))
                    {
                        Fail(() => stats.Ghosting++, $"LOCAL_SWEEP_MISSING(seq={decodedSeq}, slot={s}, got=RGB({p.R},{p.G},{p.B}))");
                        return;
                    }
                }
                else if (!IsBackground(p))
                {
                    Fail(() => stats.Ghosting++, $"LOCAL_SWEEP_GHOST(seq={decodedSeq}, active={activeSlot}, staleSlot={s}, got=RGB({p.R},{p.G},{p.B}))");
                    return;
                }
            }
        }
        else
        {
            if (!TryDecodeBarcode(TopBarcodeRect(width, height), out int topSeq, out string tErr))
            {
                Fail(() => stats.CorruptOther++, "TOP_" + tErr);
                return;
            }
            if (!TryDecodeBarcode(MidBarcodeRect(width, height), out int midSeq, out string mErr))
            {
                Fail(() => stats.CorruptOther++, "MID_" + mErr);
                return;
            }
            if (!TryDecodeBarcode(BotBarcodeRect(width, height), out int botSeq, out string bErr))
            {
                Fail(() => stats.CorruptOther++, "BOT_" + bErr);
                return;
            }
            if (topSeq != midSeq || midSeq != botSeq)
            {
                Fail(() => stats.Tearing++, $"TEARING(top={topSeq}, mid={midSeq}, bot={botSeq})");
                return;
            }
            decodedSeq = midSeq;

            PixelRect upper = FullSweepUpperRect(width, height);
            PixelRect lower = FullSweepLowerRect(width, height);
            int uy = upper.Y + upper.Height / 2;
            int ly = lower.Y + lower.Height / 2;
            int activeSlot = decodedSeq % FullSweepSlots;
            for (int s = 0; s < FullSweepSlots; s++)
            {
                PixelRect cu = CellRect(upper, s, FullSweepSlots);
                PixelRect cl = CellRect(lower, s, FullSweepSlots);
                CalibrationRgb24 pu = ReadPx(cu.X + cu.Width / 2, uy);
                CalibrationRgb24 pl = ReadPx(cl.X + cl.Width / 2, ly);
                if (s == activeSlot)
                {
                    if (!IsSweepActive(pu) || !IsSweepActive(pl))
                    {
                        bool torn = IsSweepActive(pu) != IsSweepActive(pl);
                        if (torn)
                            Fail(() => stats.Tearing++, $"SWEEP_LANE_TEAR(seq={decodedSeq}, slot={s}, up=RGB({pu.R},{pu.G},{pu.B}), lo=RGB({pl.R},{pl.G},{pl.B}))");
                        else
                            Fail(() => stats.Ghosting++, $"FULL_SWEEP_MISSING(seq={decodedSeq}, slot={s}, up=RGB({pu.R},{pu.G},{pu.B}))");
                        return;
                    }
                }
                else if (!IsBackground(pu) || !IsBackground(pl))
                {
                    Fail(() => stats.Ghosting++, $"FULL_SWEEP_GHOST(seq={decodedSeq}, active={activeSlot}, staleSlot={s}, up=RGB({pu.R},{pu.G},{pu.B}), lo=RGB({pl.R},{pl.G},{pl.B}))");
                    return;
                }
            }
        }

        // 6. Monotonic 12-bit frame sequence check (catches old-frame flashback / flicker-back).
        if (stats.LastFrameSeq >= 0)
        {
            int forwardDelta = (decodedSeq - stats.LastFrameSeq) & 0xFFF;
            if (forwardDelta >= 2048)
            {
                int backward = (stats.LastFrameSeq - decodedSeq) & 0xFFF;
                Fail(() => stats.FlickerBack++, $"FLICKER_BACK(prev={stats.LastFrameSeq}, curr={decodedSeq}, backBy={backward})");
                return;
            }
        }
        stats.LastFrameSeq = decodedSeq;
        if (decodedSeq > stats.MaxFrameSeqSeen)
        {
            stats.MaxFrameSeqSeen = decodedSeq;
        }

        stats.FramesValid++;
    }

    private static void ValidateCanvas(int bufferLength, int width, int height, int rowPitch)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Frame dimensions must be positive.");
        }
        int stride = rowPitch > 0 ? rowPitch : width * 4;
        if (stride < width * 4)
        {
            throw new ArgumentOutOfRangeException(nameof(rowPitch), stride, "Row pitch must be at least width * 4 bytes.");
        }
        long required = (long)stride * height;
        if (bufferLength < required)
        {
            throw new ArgumentException($"Buffer length {bufferLength} is smaller than required {required} bytes ({width}x{height}, stride {stride}).");
        }
    }
}

/// <summary>
/// Stateful full-frame calibration auditor tracking frame sequence continuity, dynamic resize events,
/// and defect counters across CPU or mapped GPU readback buffers.
/// </summary>
public sealed class FullFrameAuditor
{
    public FullFrameAuditor(int expectedScreenId)
    {
        _ = DynamicCalibrationPattern.ColorForScreen(expectedScreenId);
        ExpectedScreenId = expectedScreenId;
    }

    public int ExpectedScreenId { get; }

    public DynamicFrameAuditStats Stats { get; } = new();

    public void AuditBgra(ReadOnlySpan<byte> bgraPixels, int width, int height, int rowPitch = 0, bool isNativeScale = true) =>
        DynamicCalibrationPattern.AuditBuffer(
            bgraPixels,
            width,
            height,
            rowPitch > 0 ? rowPitch : width * 4,
            CalibrationPixelFormat.Bgra8,
            ExpectedScreenId,
            Stats,
            isNativeScale);

    public void AuditRgba(ReadOnlySpan<byte> rgbaPixels, int width, int height, int rowPitch = 0, bool isNativeScale = true) =>
        DynamicCalibrationPattern.AuditBuffer(
            rgbaPixels,
            width,
            height,
            rowPitch > 0 ? rowPitch : width * 4,
            CalibrationPixelFormat.Rgba8,
            ExpectedScreenId,
            Stats,
            isNativeScale);

    public void AuditMappedPointer(nint dataPtr, int rowPitch, int width, int height, CalibrationPixelFormat format = CalibrationPixelFormat.Bgra8, bool isNativeScale = true) =>
        DynamicCalibrationPattern.AuditMappedPointer(
            dataPtr,
            rowPitch,
            width,
            height,
            format,
            ExpectedScreenId,
            Stats,
            isNativeScale);

    public void Reset() => Stats.Reset();
}
