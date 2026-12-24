using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using KLab.Monocle.Core;
using Valve.VR;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;
using AlphaMode = Vortice.DCommon.AlphaMode;
using D2D = Vortice.Direct2D1;
using D2DInterpolationMode = Vortice.Direct2D1.InterpolationMode;
using DWrite = Vortice.DirectWrite;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using PixelFormat = Vortice.DCommon.PixelFormat;
using WicPixelFormat = Vortice.WIC.PixelFormat;

namespace KLab.Monocle.App;

internal static class WicTextureEncoder
{
    public static (int Width, int Height, byte[] BgraPixels) ReadBgraPixels(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ID3D11Texture2D source)
    {
        Texture2DDescription desc = source.Description;
        var stagingDesc = new Texture2DDescription
        {
            Width = desc.Width,
            Height = desc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = desc.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };

        using ID3D11Texture2D staging = device.CreateTexture2D(stagingDesc);
        context.CopyResource(staging, source);

        MappedSubresource mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            uint w = desc.Width;
            uint h = desc.Height;
            uint stride = mapped.RowPitch;
            uint tightStride = w * 4;
            bool isBgra = desc.Format is Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless;
            byte[] bgra = new byte[tightStride * h];

            unsafe
            {
                byte* srcBase = (byte*)mapped.DataPointer;
                fixed (byte* dstBase = bgra)
                {
                    if (isBgra)
                    {
                        for (uint y = 0; y < h; y++)
                        {
                            Buffer.MemoryCopy(
                                srcBase + (nint)(y * stride),
                                dstBase + (nint)(y * tightStride),
                                tightStride,
                                tightStride);
                        }
                    }
                    else
                    {
                        for (uint y = 0; y < h; y++)
                        {
                            byte* srcRow = srcBase + (nint)(y * stride);
                            byte* dstRow = dstBase + (nint)(y * tightStride);
                            for (uint x = 0; x < w; x++)
                            {
                                uint i = x * 4;
                                dstRow[i] = srcRow[i + 2];
                                dstRow[i + 1] = srcRow[i + 1];
                                dstRow[i + 2] = srcRow[i];
                                dstRow[i + 3] = srcRow[i + 3];
                            }
                        }
                    }
                }
            }

            return ((int)w, (int)h, bgra);
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }

    public static byte[] EncodeTextureToPng(ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D source)
    {
        Texture2DDescription desc = source.Description;
        var stagingDesc = new Texture2DDescription
        {
            Width = desc.Width,
            Height = desc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = desc.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };

        using ID3D11Texture2D staging = device.CreateTexture2D(stagingDesc);
        context.CopyResource(staging, source);

        MappedSubresource mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            uint w = desc.Width;
            uint h = desc.Height;
            uint stride = mapped.RowPitch;
            bool isBgra = desc.Format is Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless;
            Guid pixelFormat = WicPixelFormat.Format32bppBGRA;

            using var ms = new MemoryStream();
            using var wicFactory = new IWICImagingFactory();
            using IWICBitmapEncoder encoder = wicFactory.CreateEncoder(ContainerFormatGuids.Png);
            encoder.Initialize(ms, BitmapEncoderCacheOption.NoCache);
            using IWICBitmapFrameEncode frame = encoder.CreateNewFrame(out SharpGen.Runtime.Win32.IPropertyBag2 props);
            using (props)
            {
                frame.Initialize(props);
                frame.SetSize(w, h);
                frame.SetPixelFormat(ref pixelFormat);
                if (isBgra)
                {
                    unsafe
                    {
                        frame.WritePixels(h, stride, stride * h, (void*)mapped.DataPointer);
                    }
                }
                else
                {
                    uint tightStride = w * 4;
                    byte[] bgra = new byte[tightStride * h];
                    unsafe
                    {
                        byte* srcBase = (byte*)mapped.DataPointer;
                        fixed (byte* dstBase = bgra)
                        {
                            for (uint y = 0; y < h; y++)
                            {
                                byte* srcRow = srcBase + (nint)(y * stride);
                                byte* dstRow = dstBase + (nint)(y * tightStride);
                                for (uint x = 0; x < w; x++)
                                {
                                    uint i = x * 4;
                                    dstRow[i] = srcRow[i + 2];
                                    dstRow[i + 1] = srcRow[i + 1];
                                    dstRow[i + 2] = srcRow[i];
                                    dstRow[i + 3] = srcRow[i + 3];
                                }
                            }
                        }
                    }
                    frame.WritePixels(h, tightStride, bgra);
                }
                frame.Commit();
            }
            encoder.Commit();
            return ms.ToArray();
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }
}

/// <summary>
/// Uncapped DXGI Flip-Model (AllowTearing) Direct3D 11 + High-DPI Direct2D 1 viewport renderer.
/// Uses K-Lab pure flat rectangular optical-glow styling (0-2px corners, #0B111E deep-sea night sky,
/// #38BDF8 optical ice-blue glow), minimalist top status bar, minimalist FPS optical reticle,
/// live mini controller overlay, and Vortice.WIC PNG export.
/// </summary>
internal sealed class MonocleViewportRenderer : IMonocleFrameCapture, IDisposable
{
    private const double HudVisibleHoldSeconds = 2.5;
    private const double HudFadeDurationSeconds = 0.5;
    private const double LookModeToastHoldSeconds = 1.1;
    private const double LookModeToastFadeSeconds = 0.4;
    private const int DxgiStatusOccluded = 0x087A0001;

    private static readonly Color4 LetterboxBg = SteamVrTheme.Rgb(0x06, 0x0A, 0x12);

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGISwapChain1 _swapChain;
    private readonly bool _allowTearing;
    private readonly ID2D1Factory1 _d2dFactory;
    private readonly ID2D1Device _d2dDevice;
    private readonly ID2D1DeviceContext _d2dContext;
    private readonly IDWriteFactory _dwriteFactory;
    private readonly IDWriteTextFormat _hudFont;
    private readonly IDWriteTextFormat _standbyTitleFont;
    private readonly IDWriteTextFormat _standbyBodyFont;
    private readonly IDWriteTextFormat _standbyHintFont;
    private readonly LiveControllerOverlayRenderer _liveControllerOverlay = new();

    private readonly object _captureLock = new();
    private TaskCompletionSource<byte[]>? _pendingCaptureTcs;
    private TaskCompletionSource<CapturedFrameData>? _pendingRawCaptureTcs;

    private ID2D1Bitmap1? _targetBitmap;
    private ID3D11Texture2D? _cachedSharedTexture;
    private ulong _cachedSharedHandle;
    private ID3D11Texture2D? _eyeCopyTexture;
    private ID2D1Bitmap1? _eyeBitmap;
    private int _eyeCopyWidth;
    private int _eyeCopyHeight;
    private Format _eyeCopyFormat = Format.Unknown;

    private HudSignature _lastHudSignature;
    private bool _hasHudSignature;
    private double _hudLastActivitySeconds;
    private double _lastFrameTimeSeconds;

    private int _pixelWidth;
    private int _pixelHeight;
    private float _displayScale;
    private bool _disposed;

    public ID3D11Device Device => _device;
    public ID3D11DeviceContext DeviceContext => _context;
    public bool AllowTearing => _allowTearing;
    public int PixelWidth => _pixelWidth;
    public int PixelHeight => _pixelHeight;
    public float DisplayScale => _displayScale;

    public MonocleViewportRenderer(nint hwnd, int pixelWidth, int pixelHeight, float displayScale)
    {
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        _displayScale = Math.Clamp(displayScale, 0.5f, 4.0f);

        FeatureLevel[] featureLevels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels,
            out ID3D11Device? createdDevice,
            out _,
            out ID3D11DeviceContext? createdContext).CheckError();

        _device = createdDevice!;
        _context = createdContext!;

        using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
        using IDXGIFactory2 dxgiFactory = adapter.GetParent<IDXGIFactory2>();
        using IDXGIFactory5? dxgiFactory5 = dxgiFactory.QueryInterfaceOrNull<IDXGIFactory5>();
        _allowTearing = dxgiFactory5?.PresentAllowTearing ?? false;

        var swapDesc = new SwapChainDescription1
        {
            Width = (uint)_pixelWidth,
            Height = (uint)_pixelHeight,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = Vortice.DXGI.AlphaMode.Ignore,
            Flags = _allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None,
        };

        _swapChain = dxgiFactory.CreateSwapChainForHwnd(_device, hwnd, swapDesc);
        dxgiFactory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);

        _d2dFactory = D2D.D2D1.D2D1CreateFactory<ID2D1Factory1>();
        _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        _d2dContext = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);

        _dwriteFactory = DWrite.DWrite.DWriteCreateFactory<IDWriteFactory>();
        _hudFont = CreateTextFormatWithFallback(_dwriteFactory, FontWeight.Normal, 12.5f);
        _hudFont.ParagraphAlignment = ParagraphAlignment.Center;

        _standbyTitleFont = CreateTextFormatWithFallback(_dwriteFactory, FontWeight.SemiBold, 21f);
        _standbyTitleFont.TextAlignment = TextAlignment.Center;
        _standbyTitleFont.ParagraphAlignment = ParagraphAlignment.Center;

        _standbyBodyFont = CreateTextFormatWithFallback(_dwriteFactory, FontWeight.Normal, 14f);
        _standbyBodyFont.TextAlignment = TextAlignment.Center;
        _standbyBodyFont.ParagraphAlignment = ParagraphAlignment.Center;

        _standbyHintFont = CreateTextFormatWithFallback(_dwriteFactory, FontWeight.Normal, 12.5f);
        _standbyHintFont.TextAlignment = TextAlignment.Center;
        _standbyHintFont.ParagraphAlignment = ParagraphAlignment.Center;

        BindSwapChainTarget();
    }

    internal static IDWriteTextFormat CreateTextFormatWithFallback(IDWriteFactory factory, FontWeight weight, float size)
    {
        try
        {
            return factory.CreateTextFormat("Microsoft YaHei UI", weight, FontStyle.Normal, size);
        }
        catch
        {
            return factory.CreateTextFormat("Segoe UI", weight, FontStyle.Normal, size);
        }
    }

    public void NotifyHudActivity(double nowSeconds)
    {
        _hudLastActivitySeconds = nowSeconds;
    }

    public void NotifyHudActivity()
    {
        _hudLastActivitySeconds = _lastFrameTimeSeconds;
    }

    public void Resize(int pixelWidth, int pixelHeight, float displayScale)
    {
        int w = Math.Max(1, pixelWidth);
        int h = Math.Max(1, pixelHeight);
        float scale = Math.Clamp(displayScale, 0.5f, 4.0f);
        if (w == _pixelWidth && h == _pixelHeight && MathF.Abs(scale - _displayScale) < 0.001f)
        {
            return;
        }

        _pixelWidth = w;
        _pixelHeight = h;
        _displayScale = scale;

        _d2dContext.Target = null;
        _targetBitmap?.Dispose();
        _targetBitmap = null;

        SwapChainFlags flags = _allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None;
        _swapChain.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, flags).CheckError();
        BindSwapChainTarget();
    }

    public ViewportRect GetLogicalViewport(DisplayConfig displayConfig)
    {
        float logicalW = _pixelWidth / _displayScale;
        float logicalH = _pixelHeight / _displayScale;
        return MonocleProjection.ComputeLetterboxViewport(logicalW, logicalH, displayConfig.AspectRatio);
    }

    public bool RenderFrame(
        in PauseMenuContext context,
        MonoclePauseMenu? pauseMenu,
        double nowSeconds,
        float fps,
        float frameMs,
        bool gamepadConnected,
        TestBenchOverlayPanel? testBench = null,
        PerfSimulationProfile perfProfile = default,
        PerfTelemetrySnapshot perfTelemetry = default)
    {
        if (_targetBitmap is null) return false;
        _lastFrameTimeSeconds = nowSeconds;

        bool hasLiveFrame = TryCopyFromSharedHandle(context.Telemetry);
        ViewportRect vp = GetLogicalViewport(context.DisplayConfig);
        float logicalW = _pixelWidth / _displayScale;
        float logicalH = _pixelHeight / _displayScale;
        bool menuOpen = pauseMenu is { IsOpen: true };
        bool showTestBench = !menuOpen && context.Snapshot.RunMode == MonocleRunMode.Test && testBench is not null;

        var sig = new HudSignature(
            context.Snapshot.ActiveHand,
            context.Snapshot.IsCrouching,
            context.Snapshot.IsAimModeActive,
            context.Snapshot.IsMouseStickHeld,
            context.Snapshot.IsWristRotateHeld,
            context.IsDriverOnline,
            gamepadConnected);
        if (!_hasHudSignature || sig != _lastHudSignature)
        {
            _lastHudSignature = sig;
            _hasHudSignature = true;
            _hudLastActivitySeconds = nowSeconds;
        }

        _d2dContext.BeginDraw();
        _d2dContext.Clear(LetterboxBg);

        if (hasLiveFrame && _eyeBitmap is not null)
        {
            var destRect = new RawRectF(vp.X, vp.Y, vp.X + vp.Width, vp.Y + vp.Height);
            _d2dContext.DrawBitmap(_eyeBitmap, destRect, 1.0f, D2DInterpolationMode.Linear, null, null);
        }
        else
        {
            DrawStandbyViewport(
                _d2dContext,
                vp,
                nowSeconds,
                in context,
                _standbyTitleFont,
                _standbyBodyFont,
                _standbyHintFont);
        }

        // Top status bar + bottom-right live mini controller overlay when driver is online and settings menu is closed.
        if (!menuOpen && context.IsDriverOnline)
        {
            DrawHudBar(
                _d2dContext,
                _dwriteFactory,
                _hudFont,
                context.Snapshot,
                context.Bindings,
                context.Telemetry,
                fps,
                gamepadConnected,
                opacity: 1.0f);
            MonocleSnapshot renderSnap = context.Snapshot;
            if (!showTestBench)
            {
                _liveControllerOverlay.Render(
                    _d2dContext,
                    _dwriteFactory,
                    vp,
                    in renderSnap,
                    context.Bindings);
            }
            DrawUnifiedReticle(_d2dContext, context.Snapshot, vp);
        }
        else if (menuOpen)
        {
            pauseMenu!.Render(_d2dContext, _dwriteFactory, logicalW, logicalH, nowSeconds, in context);
        }

        if (showTestBench)
        {
            MonocleSnapshot benchSnap = context.Snapshot;
            testBench!.Render(_d2dContext, _dwriteFactory, logicalW, logicalH, in benchSnap, in perfProfile, in perfTelemetry);
        }

        _d2dContext.EndDraw();

        ProcessPendingCaptureOnRenderThread();

        SharpGen.Runtime.Result presentResult;
        if (context.Vsync)
        {
            presentResult = _swapChain.Present(1, PresentFlags.None);
        }
        else
        {
            PresentFlags presentFlags = _allowTearing ? PresentFlags.AllowTearing : PresentFlags.None;
            presentResult = _swapChain.Present(0, presentFlags);
        }

        return presentResult.Code == DxgiStatusOccluded;
    }

    public bool TestSwapChainOccluded()
    {
        if (_disposed)
        {
            return false;
        }

        SharpGen.Runtime.Result testResult = _swapChain.Present(0, PresentFlags.Test);
        return testResult.Code == DxgiStatusOccluded;
    }

    internal static float ComputeHudOpacity(double secondsSinceLastActivity)
    {
        if (secondsSinceLastActivity <= HudVisibleHoldSeconds)
        {
            return 1.0f;
        }
        double fadeElapsed = secondsSinceLastActivity - HudVisibleHoldSeconds;
        if (fadeElapsed >= HudFadeDurationSeconds)
        {
            return 0.0f;
        }
        float t = (float)(fadeElapsed / HudFadeDurationSeconds);
        // Smoothstep fade-out
        float smooth = t * t * (3f - 2f * t);
        return Math.Clamp(1.0f - smooth, 0.0f, 1.0f);
    }

    public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_captureLock)
        {
            _pendingCaptureTcs = tcs;
        }

        return WaitWithTimeoutAsync(tcs.Task, cancellationToken);
    }

    public Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<CapturedFrameData>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_captureLock)
        {
            _pendingRawCaptureTcs = tcs;
        }

        return WaitWithTimeoutAsync(tcs.Task, cancellationToken);
    }

    public byte[] CaptureBackbufferPngBytes()
    {
        using ID3D11Texture2D backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        return WicTextureEncoder.EncodeTextureToPng(_device, _context, backBuffer);
    }

    public CapturedFrameData CaptureBackbufferRawFrame()
    {
        using ID3D11Texture2D backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        (int w, int h, byte[] bgra) = WicTextureEncoder.ReadBgraPixels(_device, _context, backBuffer);
        return new CapturedFrameData(
            Width: w,
            Height: h,
            BgraPixels: bgra,
            TimestampUs: MonocleSharedMemory.GetMonotonicMicroseconds(),
            HmdPose: default,
            LeftHandPose: default,
            RightHandPose: default);
    }

    private static async Task<T> WaitWithTimeoutAsync<T>(Task<T> task, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(3000);
        return await task.WaitAsync(linked.Token).ConfigureAwait(false);
    }

    private void ProcessPendingCaptureOnRenderThread()
    {
        TaskCompletionSource<byte[]>? pngTcs;
        TaskCompletionSource<CapturedFrameData>? rawTcs;
        lock (_captureLock)
        {
            pngTcs = _pendingCaptureTcs;
            _pendingCaptureTcs = null;
            rawTcs = _pendingRawCaptureTcs;
            _pendingRawCaptureTcs = null;
        }

        if (pngTcs is not null)
        {
            try
            {
                pngTcs.TrySetResult(CaptureBackbufferPngBytes());
            }
            catch (Exception ex)
            {
                pngTcs.TrySetException(ex);
            }
        }

        if (rawTcs is not null)
        {
            try
            {
                rawTcs.TrySetResult(CaptureBackbufferRawFrame());
            }
            catch (Exception ex)
            {
                rawTcs.TrySetException(ex);
            }
        }
    }

    private void BindSwapChainTarget()
    {
        float dpi = 96f * _displayScale;
        _d2dContext.SetDpi(dpi, dpi);

        using IDXGISurface backBuffer = _swapChain.GetBuffer<IDXGISurface>(0);
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore),
            dpi, dpi,
            BitmapOptions.Target | BitmapOptions.CannotDraw);
        _targetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(backBuffer, props);
        _d2dContext.Target = _targetBitmap;
    }

    private void ReleaseSharedEyeResources()
    {
        _cachedSharedTexture?.Dispose();
        _cachedSharedTexture = null;
        _cachedSharedHandle = 0;

        _eyeBitmap?.Dispose();
        _eyeBitmap = null;
        _eyeCopyTexture?.Dispose();
        _eyeCopyTexture = null;
        _eyeCopyWidth = 0;
        _eyeCopyHeight = 0;
        _eyeCopyFormat = Format.Unknown;
    }

    private bool TryCopyFromSharedHandle(MonocleTelemetrySnapshot telemetry)
    {
        if (!telemetry.IsDriverActive || telemetry.SharedTextureHandle == 0 || telemetry.PresentFrameCount == 0)
        {
            ReleaseSharedEyeResources();
            return false;
        }

        if (telemetry.SharedTextureHandle != _cachedSharedHandle || _cachedSharedTexture is null)
        {
            _cachedSharedTexture?.Dispose();
            _cachedSharedTexture = null;
            _cachedSharedHandle = 0;

            nint rawHandle = unchecked((nint)telemetry.SharedTextureHandle);
            try
            {
                _cachedSharedTexture = _device.OpenSharedResource<ID3D11Texture2D>(rawHandle);
                _cachedSharedHandle = telemetry.SharedTextureHandle;
            }
            catch
            {
                try
                {
                    using ID3D11Device1 dev1 = _device.QueryInterface<ID3D11Device1>();
                    _cachedSharedTexture = dev1.OpenSharedResource1<ID3D11Texture2D>(rawHandle);
                    _cachedSharedHandle = telemetry.SharedTextureHandle;
                }
                catch
                {
                    ReleaseSharedEyeResources();
                    return false;
                }
            }
        }

        if (_cachedSharedTexture is null)
        {
            ReleaseSharedEyeResources();
            return false;
        }

        Texture2DDescription srcDesc = _cachedSharedTexture.Description;
        int eyeW = Math.Clamp(telemetry.EyeWidth > 0 ? telemetry.EyeWidth : (int)(srcDesc.Width / 2), 1, (int)srcDesc.Width);
        int eyeH = Math.Clamp(telemetry.EyeHeight > 0 ? telemetry.EyeHeight : (int)srcDesc.Height, 1, (int)srcDesc.Height);
        Format targetFmt = NormalizeCopyFormat(srcDesc.Format);
        if (targetFmt == Format.Unknown)
        {
            ReleaseSharedEyeResources();
            return false;
        }

        EnsureEyeCopyTexture(eyeW, eyeH, targetFmt);

        var box = new Box(0, 0, 0, eyeW, eyeH, 1);
        if ((srcDesc.MiscFlags & ResourceOptionFlags.SharedKeyedMutex) != 0)
        {
            using IDXGIKeyedMutex? keyedMutex = _cachedSharedTexture.QueryInterfaceOrNull<IDXGIKeyedMutex>();
            if (keyedMutex is not null)
            {
                const int WaitTimeout = 0x00000102;
                int hr = TryAcquireKeyedMutex(keyedMutex, 0, 4);
                if (hr != 0)
                {
                    if (hr != WaitTimeout)
                    {
                        ReleaseSharedEyeResources();
                        return false;
                    }
                    return _eyeBitmap is not null;
                }

                try
                {
                    _context.CopySubresourceRegion(_eyeCopyTexture!, 0, 0, 0, 0, _cachedSharedTexture, 0, box);
                }
                finally
                {
                    keyedMutex.ReleaseSync(0);
                }

                return true;
            }
        }

        _context.CopySubresourceRegion(_eyeCopyTexture!, 0, 0, 0, 0, _cachedSharedTexture, 0, box);
        return true;
    }

    private void EnsureEyeCopyTexture(int width, int height, Format format)
    {
        if (_eyeCopyTexture is not null &&
            _eyeCopyWidth == width &&
            _eyeCopyHeight == height &&
            _eyeCopyFormat == format)
        {
            return;
        }

        _eyeBitmap?.Dispose();
        _eyeCopyTexture?.Dispose();
        _eyeBitmap = null;
        _eyeCopyTexture = null;

        var copyDesc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };

        _eyeCopyTexture = _device.CreateTexture2D(copyDesc);
        _eyeCopyWidth = width;
        _eyeCopyHeight = height;
        _eyeCopyFormat = format;

        using IDXGISurface surf = _eyeCopyTexture.QueryInterface<IDXGISurface>();
        var bmpProps = new BitmapProperties1(
            new PixelFormat(format, AlphaMode.Ignore),
            96f, 96f,
            BitmapOptions.None);
        _eyeBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surf, bmpProps);
    }

    internal static unsafe int TryAcquireKeyedMutex(IDXGIKeyedMutex keyedMutex, ulong key, uint timeoutMs)
    {
        nint ptr = keyedMutex.NativePointer;
        if (ptr == nint.Zero)
        {
            return unchecked((int)0x80004003);
        }

        nint* vtable = *(nint**)ptr;
        var acquireSync = (delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)vtable[8];
        return acquireSync(ptr, key, timeoutMs);
    }

    private static Format NormalizeCopyFormat(Format fmt) => fmt switch
    {
        Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
        Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
        _ => Format.Unknown,
    };

    internal static RawRectF ComputeStandbyLaunchButtonRect(ViewportRect vp)
    {
        float centerX = vp.X + vp.Width * 0.5f;
        float cardCenterY = vp.Y + vp.Height * 0.5f;
        const float btnW = 236f;
        const float btnH = 44f;
        float top = cardCenterY + 34f;
        return new RawRectF(centerX - btnW * 0.5f, top, centerX + btnW * 0.5f, top + btnH);
    }

    internal static void DrawStandbyViewport(
        ID2D1DeviceContext ctx,
        ViewportRect vp,
        double nowSeconds,
        in PauseMenuContext context,
        IDWriteTextFormat titleFont,
        IDWriteTextFormat bodyFont,
        IDWriteTextFormat hintFont)
    {
        var vpRect = new RawRectF(vp.X, vp.Y, vp.X + vp.Width, vp.Y + vp.Height);

        // 1. Deep-space background + subtle SteamVR micro-grid
        using (ID2D1SolidColorBrush bgBrush = ctx.CreateSolidColorBrush(SteamVrTheme.StandbySpaceBg))
        using (ID2D1SolidColorBrush gridBrush = ctx.CreateSolidColorBrush(SteamVrTheme.StandbyGridLine))
        using (ID2D1SolidColorBrush borderBrush = ctx.CreateSolidColorBrush(SteamVrTheme.DividerColor))
        {
            ctx.FillRectangle(vpRect, bgBrush);

            const float gridStep = 48f;
            float startX = vp.X + (vp.Width % gridStep) * 0.5f;
            float startY = vp.Y + (vp.Height % gridStep) * 0.5f;
            for (float gx = startX; gx < vp.X + vp.Width; gx += gridStep)
            {
                ctx.DrawLine(new Vector2(gx, vp.Y), new Vector2(gx, vp.Y + vp.Height), gridBrush, 1.0f);
            }
            for (float gy = startY; gy < vp.Y + vp.Height; gy += gridStep)
            {
                ctx.DrawLine(new Vector2(vp.X, gy), new Vector2(vp.X + vp.Width, gy), gridBrush, 1.0f);
            }

            ctx.DrawRectangle(vpRect, borderBrush, 1.0f);
        }

        // 2. Centered K-Lab Pure Flat Main Card (0-2px corners, restrained 2px optical outer border, zero drop shadow)
        float centerX = vp.X + vp.Width * 0.5f;
        float cardCenterY = vp.Y + vp.Height * 0.5f;
        float cardW = Math.Clamp(vp.Width - 64f, 440f, 540f);
        float cardH = 296f;
        var cardRect = new RawRectF(centerX - cardW * 0.5f, cardCenterY - cardH * 0.5f, centerX + cardW * 0.5f, cardCenterY + cardH * 0.5f);
        var cardFrame = new RoundedRectangle(cardRect, SteamVrTheme.PanelRadius, SteamVrTheme.PanelRadius);
        var outerGlowRect = new RawRectF(cardRect.Left - 1.5f, cardRect.Top - 1.5f, cardRect.Right + 1.5f, cardRect.Bottom + 1.5f);

        using (ID2D1SolidColorBrush outerGlow = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.14f)))
        using (ID2D1SolidColorBrush cardBg = ctx.CreateSolidColorBrush(SteamVrTheme.MainPanelBg))
        using (ID2D1SolidColorBrush cardBorder = ctx.CreateSolidColorBrush(
            context.IsDriverOnline ? SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.55f) : SteamVrTheme.SubtleBorder))
        using (ID2D1SolidColorBrush topBar = ctx.CreateSolidColorBrush(
            context.IsDriverOnline ? SteamVrTheme.OpticalGlow : SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.45f)))
        {
            ctx.DrawRoundedRectangle(new RoundedRectangle(outerGlowRect, SteamVrTheme.PanelRadius + 1f, SteamVrTheme.PanelRadius + 1f), outerGlow, 2.0f);
            ctx.FillRoundedRectangle(cardFrame, cardBg);
            ctx.FillRectangle(new RawRectF(cardRect.Left + 1f, cardRect.Top + 1f, cardRect.Right - 1f, cardRect.Top + 3f), topBar);
            ctx.DrawRoundedRectangle(cardFrame, cardBorder, 1.0f);
        }

        // 3. Top VR Headset Icon Badge (flat 2px-radius rectangular frame)
        Vector2 badgeCenter = new(centerX, cardRect.Top + 58f);
        const float badgeHalf = 25f;
        var badgeRect = new RawRectF(
            badgeCenter.X - badgeHalf,
            badgeCenter.Y - badgeHalf,
            badgeCenter.X + badgeHalf,
            badgeCenter.Y + badgeHalf);
        var badgeFrame = new RoundedRectangle(badgeRect, SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);

        using (ID2D1SolidColorBrush badgeBg = ctx.CreateSolidColorBrush(SteamVrTheme.SurfaceCardBg))
        using (ID2D1SolidColorBrush badgeBorder = ctx.CreateSolidColorBrush(
            context.IsDriverOnline ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder))
        using (ID2D1SolidColorBrush iconBrush = ctx.CreateSolidColorBrush(SteamVrTheme.IceBlue))
        {
            ctx.FillRoundedRectangle(badgeFrame, badgeBg);
            ctx.DrawRoundedRectangle(badgeFrame, badgeBorder, 1.0f);
            if (context.IsDriverOnline)
            {
                SteamVrTheme.DrawOpticalGlowFrame(ctx, badgeRect, SteamVrTheme.CardRadius, hoverT: 0.75f, isActive: true, drawInnerTint: false);
            }
            SteamVrIcons.DrawHeadset(ctx, badgeCenter, 28f, iconBrush, 1.6f);
        }

        string title;
        string subtitle;
        if (context.IsDriverOnline)
        {
            title = "Monocle 已连接 SteamVR";
            subtitle = "正在等待 VR 应用送出画面 · 左/右键主手扳机与握持 · Alt/G 瞄准 · Esc 设置";
        }
        else if (context.SteamVrPreRunning)
        {
            title = "检测到 SteamVR 已提前运行";
            subtitle = "重启一次 SteamVR 即可自动载入 Monocle 虚拟头显";
        }
        else
        {
            title = "SteamVR 未运行";
            subtitle = context.IsSandbox
                ? "当前为沙盒测试模式，请在沙盒内启动 SteamVR"
                : context.IsDriverRegistered
                    ? "虚拟头显驱动已就绪，点击下方按钮即可一键启动 SteamVR"
                    : HudOverlayState.FormatStandbyUnregisteredHint(context.Bindings);
        }

        using (ID2D1SolidColorBrush titleBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite))
        using (ID2D1SolidColorBrush bodyBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextSecondary))
        {
            ctx.DrawText(title, titleFont, new RawRectF(cardRect.Left + 28f, cardRect.Top + 98f, cardRect.Right - 28f, cardRect.Top + 130f), titleBrush);
            ctx.DrawText(subtitle, bodyFont, new RawRectF(cardRect.Left + 28f, cardRect.Top + 134f, cardRect.Right - 28f, cardRect.Top + 174f), bodyBrush);
        }

        // 4. Primary Pure Flat CTA Button ("启动 SteamVR") with 2px corners & optical glow
        if (!context.IsDriverOnline && !context.IsSandbox)
        {
            RawRectF btnRect = ComputeStandbyLaunchButtonRect(vp);
            var btnFrame = new RoundedRectangle(btnRect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);

            Color4 btnFill = context.IsSteamVrLaunching
                ? SteamVrTheme.PrimaryButtonPressed
                : context.IsLaunchButtonHovered
                    ? SteamVrTheme.PrimaryButtonHover
                    : SteamVrTheme.PrimaryButtonBg;

            using (ID2D1SolidColorBrush fillBrush = ctx.CreateSolidColorBrush(btnFill))
            using (ID2D1SolidColorBrush borderBrush = ctx.CreateSolidColorBrush(
                context.IsLaunchButtonHovered || context.IsSteamVrLaunching ? SteamVrTheme.IceBlue : SteamVrTheme.OpticalGlow))
            {
                ctx.FillRoundedRectangle(btnFrame, fillBrush);
                ctx.DrawRoundedRectangle(btnFrame, borderBrush, 1.0f);
            }

            if (context.IsSteamVrLaunching)
            {
                float pulse = 0.5f + 0.5f * MathF.Sin((float)(nowSeconds * 4.5));
                using ID2D1SolidColorBrush pulseOuter = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.16f + 0.24f * pulse));
                var expandRect = new RawRectF(btnRect.Left - 2.5f, btnRect.Top - 2.5f, btnRect.Right + 2.5f, btnRect.Bottom + 2.5f);
                ctx.DrawRoundedRectangle(new RoundedRectangle(expandRect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius), pulseOuter, 2.0f);
            }

            SteamVrTheme.DrawOpticalGlowFrame(
                ctx,
                btnRect,
                SteamVrTheme.ControlRadius,
                hoverT: context.IsLaunchButtonHovered ? 1.0f : 0.0f,
                isActive: context.IsSteamVrLaunching,
                drawInnerTint: false);

            using ID2D1SolidColorBrush btnTextBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextWhite);
            SteamVrIcons.DrawPlayLaunch(ctx, new Vector2(btnRect.Left + 46f, (btnRect.Top + btnRect.Bottom) * 0.5f), 15f, btnTextBrush);
            string btnLabel = context.IsSteamVrLaunching ? "正在启动 SteamVR..." : "启动 SteamVR";
            ctx.DrawText(btnLabel, bodyFont, new RawRectF(btnRect.Left + 24f, btnRect.Top, btnRect.Right - 8f, btnRect.Bottom), btnTextBrush);
        }

        // 5. Minimal single-line hint at bottom of standby card (dynamic keybindings)
        using (ID2D1SolidColorBrush hintBrush = ctx.CreateSolidColorBrush(SteamVrTheme.TextMuted))
        {
            ctx.DrawText(
                HudOverlayState.FormatStandbyHint(context.Bindings),
                hintFont,
                new RawRectF(cardRect.Left + 28f, cardRect.Bottom - 36f, cardRect.Right - 28f, cardRect.Bottom - 14f),
                hintBrush);
        }
    }

    internal static void DrawHudBar(
        ID2D1DeviceContext ctx,
        IDWriteFactory dwrite,
        IDWriteTextFormat hudFont,
        MonocleSnapshot snapshot,
        MonocleBindingsConfig bindings,
        MonocleTelemetrySnapshot telemetry,
        float fps,
        bool gamepadConnected,
        float opacity)
    {
        const float padX = 14f;
        const float padY = 14f;
        const float barH = 28f;
        const float segPadX = 6.5f;
        const float sepW = 10f;

        IReadOnlyList<HudBarSegment> segments = HudOverlayState.BuildHudSegments(in snapshot, bindings, fps, gamepadConnected);

        // Measure each segment with DirectWrite for exact, jitter-free, truncation-free layout
        float[] segTextWidths = new float[segments.Count];
        string[] segStrings = new string[segments.Count];
        float totalContentW = 0f;
        for (int i = 0; i < segments.Count; i++)
        {
            HudBarSegment seg = segments[i];
            string fullText = string.IsNullOrEmpty(seg.KeyText) ? seg.LabelText : $"{seg.KeyText} {seg.LabelText}";
            segStrings[i] = fullText;
            using IDWriteTextLayout layout = dwrite.CreateTextLayout(fullText, hudFont, 400f, barH);
            float w = MathF.Ceiling(layout.Metrics.WidthIncludingTrailingWhitespace);
            segTextWidths[i] = w;
            totalContentW += w + segPadX * 2f;
            if (i < segments.Count - 1)
            {
                totalContentW += sepW;
            }
        }

        float barW = MathF.Ceiling(24f + totalContentW + 8f);
        var barRect = new RawRectF(padX, padY, padX + barW, padY + barH);
        var barFrame = new RoundedRectangle(barRect, SteamVrTheme.ControlRadius, SteamVrTheme.ControlRadius);

        bool highlightOptical = snapshot.IsAimModeActive
            || snapshot.IsMouseStickHeld
            || snapshot.IsWristRotateHeld
            || snapshot.HasNonZeroWristAttitude;

        if (highlightOptical)
        {
            var glowRect = new RawRectF(barRect.Left - 1.5f, barRect.Top - 1.5f, barRect.Right + 1.5f, barRect.Bottom + 1.5f);
            using ID2D1SolidColorBrush outerGlow = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.20f * opacity));
            ctx.DrawRoundedRectangle(new RoundedRectangle(glowRect, SteamVrTheme.ControlRadius + 1f, SteamVrTheme.ControlRadius + 1f), outerGlow, 2.0f);
        }

        using ID2D1SolidColorBrush bgBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.MainPanelBg, 0.90f * opacity));
        using ID2D1SolidColorBrush borderBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(
            highlightOptical ? SteamVrTheme.OpticalGlow : SteamVrTheme.SubtleBorder, 0.90f * opacity));
        using ID2D1SolidColorBrush ledBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(
            telemetry.IsDriverActive ? SteamVrTheme.StatusOnline : SteamVrTheme.StatusOffline, opacity));
        using ID2D1SolidColorBrush idleTextBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.TextSecondary, 0.94f * opacity));
        using ID2D1SolidColorBrush activeTextBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.TextWhite, opacity));
        using ID2D1SolidColorBrush activeBgBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.PrimaryButtonBg, 0.72f * opacity));
        using ID2D1SolidColorBrush activeBorderBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.95f * opacity));
        using ID2D1SolidColorBrush sepBrush = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.LeaderLineIdle, 0.75f * opacity));

        ctx.FillRoundedRectangle(barFrame, bgBrush);
        ctx.DrawRoundedRectangle(barFrame, borderBrush, 1.0f);

        // Crisp 6x6 square LED status indicator
        float ledY = padY + (barH - 6f) * 0.5f;
        ctx.FillRectangle(new RawRectF(padX + 10f, ledY, padX + 16f, ledY + 6f), ledBrush);

        float curX = padX + 24f;
        for (int i = 0; i < segments.Count; i++)
        {
            HudBarSegment seg = segments[i];
            float slotW = segTextWidths[i] + segPadX * 2f;
            var slotRect = new RawRectF(curX, padY + 3f, curX + slotW, padY + barH - 3f);

            if (seg.IsActive)
            {
                var slotFrame = new RoundedRectangle(slotRect, 1.5f, 1.5f);
                ctx.FillRoundedRectangle(slotFrame, activeBgBrush);
                ctx.DrawRoundedRectangle(slotFrame, activeBorderBrush, 1.0f);
            }

            var textRect = new RawRectF(curX + segPadX, padY, curX + slotW - segPadX + 4f, padY + barH);
            ctx.DrawText(segStrings[i], hudFont, textRect, seg.IsActive ? activeTextBrush : idleTextBrush);

            curX += slotW;
            if (i < segments.Count - 1)
            {
                float dotX = curX + sepW * 0.5f;
                float dotY = padY + barH * 0.5f;
                ctx.FillRectangle(new RawRectF(dotX - 1.0f, dotY - 1.0f, dotX + 1.0f, dotY + 1.0f), sepBrush);
                curX += sepW;
            }
        }
    }

    internal static void DrawUnifiedReticle(ID2D1DeviceContext ctx, MonocleSnapshot snapshot, ViewportRect vp)
    {
        if (!snapshot.ShouldShowReticle)
        {
            return;
        }

        float cx = vp.X + vp.Width * Math.Clamp(snapshot.CursorU, 0f, 1f);
        float cy = vp.Y + vp.Height * Math.Clamp(snapshot.CursorV, 0f, 1f);

        bool leftTrigger = snapshot.LeftInput.Trigger > 0.5f;
        bool rightTrigger = snapshot.RightInput.Trigger > 0.5f;
        bool anyTrigger = leftTrigger || rightTrigger;

        using ID2D1SolidColorBrush shadowBrush = ctx.CreateSolidColorBrush(new Color4(0.0f, 0.0f, 0.0f, 0.62f));

        // 1. Crisp optical tick-mark feedback on Left / Right trigger pull
        if (leftTrigger || rightTrigger)
        {
            using ID2D1SolidColorBrush tickGlow = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.32f));
            using ID2D1SolidColorBrush tickBrush = ctx.CreateSolidColorBrush(SteamVrTheme.OpticalGlow);

            const float tickOffset = 12.0f;
            const float tickHalfH = 4.5f;
            const float tickWing = 2.5f;

            if (leftTrigger)
            {
                float lx = cx - tickOffset;
                ctx.DrawLine(new Vector2(lx, cy - tickHalfH), new Vector2(lx, cy + tickHalfH), tickGlow, 3.6f);
                ctx.DrawLine(new Vector2(lx, cy - tickHalfH), new Vector2(lx + tickWing, cy - tickHalfH), tickBrush, 1.4f);
                ctx.DrawLine(new Vector2(lx, cy - tickHalfH), new Vector2(lx, cy + tickHalfH), tickBrush, 1.5f);
                ctx.DrawLine(new Vector2(lx, cy + tickHalfH), new Vector2(lx + tickWing, cy + tickHalfH), tickBrush, 1.4f);
            }

            if (rightTrigger)
            {
                float rx = cx + tickOffset;
                ctx.DrawLine(new Vector2(rx, cy - tickHalfH), new Vector2(rx, cy + tickHalfH), tickGlow, 3.6f);
                ctx.DrawLine(new Vector2(rx - tickWing, cy - tickHalfH), new Vector2(rx, cy - tickHalfH), tickBrush, 1.4f);
                ctx.DrawLine(new Vector2(rx, cy - tickHalfH), new Vector2(rx, cy + tickHalfH), tickBrush, 1.5f);
                ctx.DrawLine(new Vector2(rx - tickWing, cy + tickHalfH), new Vector2(rx, cy + tickHalfH), tickBrush, 1.4f);
            }
        }

        // 2. Minimalist FPS micro-crosshair (pure sharp lines + 2x2 center pixel)
        Color4 primary = anyTrigger
            ? SteamVrTheme.IceBlue
            : SteamVrTheme.WithAlpha(SteamVrTheme.TextWhite, 0.92f);
        using ID2D1SolidColorBrush mainBrush = ctx.CreateSolidColorBrush(primary);

        const float gap = 3.5f;
        const float arm = 8.0f;

        ctx.DrawLine(new Vector2(cx - arm, cy), new Vector2(cx - gap, cy), shadowBrush, 2.6f);
        ctx.DrawLine(new Vector2(cx + gap, cy), new Vector2(cx + arm, cy), shadowBrush, 2.6f);
        ctx.DrawLine(new Vector2(cx, cy - arm), new Vector2(cx, cy - gap), shadowBrush, 2.6f);
        ctx.DrawLine(new Vector2(cx, cy + gap), new Vector2(cx, cy + arm), shadowBrush, 2.6f);

        ctx.DrawLine(new Vector2(cx - arm, cy), new Vector2(cx - gap, cy), mainBrush, 1.4f);
        ctx.DrawLine(new Vector2(cx + gap, cy), new Vector2(cx + arm, cy), mainBrush, 1.4f);
        ctx.DrawLine(new Vector2(cx, cy - arm), new Vector2(cx, cy - gap), mainBrush, 1.4f);
        ctx.DrawLine(new Vector2(cx, cy + gap), new Vector2(cx, cy + arm), mainBrush, 1.4f);

        ctx.FillRectangle(new RawRectF(cx - 1.0f, cy - 1.0f, cx + 1.0f, cy + 1.0f), mainBrush);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ReleaseSharedEyeResources();
        _liveControllerOverlay.Dispose();
        _targetBitmap?.Dispose();
        _standbyHintFont.Dispose();
        _standbyBodyFont.Dispose();
        _standbyTitleFont.Dispose();
        _hudFont.Dispose();
        _dwriteFactory.Dispose();
        _d2dContext.Dispose();
        _d2dDevice.Dispose();
        _d2dFactory.Dispose();
        _swapChain.Dispose();
        _context.Dispose();
        _device.Dispose();
    }

    private readonly record struct HudSignature(
        HandSide ActiveHand,
        bool IsCrouching,
        bool IsAimModeActive,
        bool IsMouseStickHeld,
        bool IsWristRotateHeld,
        bool IsDriverOnline,
        bool GamepadConnected);
}

/// <summary>
/// Completely windowless offscreen Direct3D 11 + Direct2D 1 UI verification renderer for `--verify-ui`.
/// Renders a crisp 2x3 collage (2132x1800 PNG, 1066x600 per tile) covering Standby, Pure FPS Reticle + F1 HUD,
/// Controls &amp; Focus, Dual-Wield Keybindings Diagram, Display &amp; Driver, and Updates without creating any OS window.
/// </summary>
internal static class MonocleUiVerifier
{
    public static void RenderVerificationCollageToFile(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Output PNG path is required.", nameof(outputPath));
        }

        string fullPath = Path.GetFullPath(outputPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        const int tileW = 1066;
        const int tileH = 600;
        const int cols = 2;
        const int rows = 3;
        const int totalW = tileW * cols;
        const int totalH = tileH * rows;

        FeatureLevel[] featureLevels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels,
            out ID3D11Device? createdDevice,
            out _,
            out ID3D11DeviceContext? createdContext).CheckError();

        using ID3D11Device device = createdDevice!;
        using ID3D11DeviceContext context = createdContext!;
        using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
        using ID2D1Factory1 d2dFactory = D2D.D2D1.D2D1CreateFactory<ID2D1Factory1>();
        using ID2D1Device d2dDevice = d2dFactory.CreateDevice(dxgiDevice);
        using ID2D1DeviceContext d2dCtx = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        using IDWriteFactory dwrite = DWrite.DWrite.DWriteCreateFactory<IDWriteFactory>();

        using IDWriteTextFormat hudFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 12.5f);
        hudFont.ParagraphAlignment = ParagraphAlignment.Center;
        using IDWriteTextFormat titleFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 21f);
        titleFont.TextAlignment = TextAlignment.Center;
        titleFont.ParagraphAlignment = ParagraphAlignment.Center;
        using IDWriteTextFormat bodyFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 14f);
        bodyFont.TextAlignment = TextAlignment.Center;
        bodyFont.ParagraphAlignment = ParagraphAlignment.Center;
        using IDWriteTextFormat hintFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 12.5f);
        hintFont.TextAlignment = TextAlignment.Center;
        hintFont.ParagraphAlignment = ParagraphAlignment.Center;

        // Create synthetic internal VR preview bitmap (purely offscreen, never desktop)
        // Create master collage texture
        using ID3D11Texture2D collageTex = device.CreateTexture2D(new Texture2DDescription
        {
            Width = totalW,
            Height = totalH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });
        using IDXGISurface collageSurf = collageTex.QueryInterface<IDXGISurface>();
        using ID2D1Bitmap1 collageTarget = d2dCtx.CreateBitmapFromDxgiSurface(
            collageSurf,
            new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw));

        MonocleBindingsConfig bindings = MonocleBindingsConfig.CreateDefault();
        var display = DisplayConfig.DefaultWidescreen;
        var input = new MonocleInputController(display, bindings: bindings);
        input.SetDriverConnected(true);
        input.SetWindowFocused(true);
        input.SetPointerInsideViewport(true);
        input.CaptureCursor();
        input.ApplyMouseDelta(24f, -14f, altHeld: false);
        MonocleSnapshot snap = input.Step(0.016f, KeyMoveState.Empty);
        MonocleSnapshot aimModeSnap = snap with
        {
            IsAimModeHeld = true,
            IsAimModeActive = true,
            AimModeBlend = 1.0f,
            RightInput = snap.RightInput with { Trigger = 1.0f },
        };
        MonocleSnapshot fpsHudSnap = snap with
        {
            IsAimModeActive = true,
            IsAimModeToggled = true,
            AimModeBlend = 1.0f,
            RightInput = snap.RightInput with { Trigger = 1.0f },
        };
        var onlineTelemetry = new MonocleTelemetrySnapshot(
            PresentFrameCount: 1200,
            VsyncFrameCount: 1200,
            SharedTextureHandle: 0,
            TextureWidth: 3840,
            TextureHeight: 1080,
            EyeWidth: 1920,
            EyeHeight: 1080,
            RefreshRateMilliHz: 144000,
            HmdObjectId: 0,
            LeftObjectId: 1,
            RightObjectId: 2,
            HorizontalFovDegrees: 100f,
            DriverFlags: ShmConstants.DriverFlagActive | ShmConstants.DriverFlagHmdConnected | ShmConstants.DriverFlagLeftConnected | ShmConstants.DriverFlagRightConnected,
            HapticWriteIndex: 0);

        var standbyCtx = new PauseMenuContext(
            Snapshot: snap,
            DisplayConfig: display,
            Telemetry: default,
            IsDriverOnline: false,
            SteamVrPreRunning: false,
            IsDriverRegistered: true,
            IsSandbox: false,
            DriverStatusText: "驱动已注册，随时可启动 SteamVR",
            Bindings: bindings,
            Vsync: false);

        var onlineMenuCtx = new PauseMenuContext(
            Snapshot: fpsHudSnap,
            DisplayConfig: display,
            Telemetry: onlineTelemetry,
            IsDriverOnline: true,
            SteamVrPreRunning: false,
            IsDriverRegistered: true,
            IsSandbox: false,
            DriverStatusText: "驱动已就绪：<Monocle安装目录>\\driver\\monocle",
            Bindings: bindings,
            Vsync: false,
            UpdateStatus: new MonocleUpdateStatusSnapshot(
                State: MonocleUpdateState.UpToDate,
                CurrentVersion: MonocleUpdaterCore.GetCurrentAppVersion(),
                LatestVersion: MonocleUpdaterCore.GetCurrentAppVersion()),
            CurrentFps: 144f);

        using var menu = new MonoclePauseMenu();
        using var liveOverlay = new LiveControllerOverlayRenderer();

        d2dCtx.Target = collageTarget;
        d2dCtx.SetDpi(96f, 96f);
        d2dCtx.BeginDraw();
        d2dCtx.Clear(SteamVrTheme.StandbySpaceBg);

        // Tile 0 (col 0, row 0): Standby Page
        RenderTile(d2dCtx, 0, 0, tileW, tileH, () =>
        {
            var vp = new ViewportRect(0, 0, tileW, tileH);
            MonocleViewportRenderer.DrawStandbyViewport(d2dCtx, vp, 1.0, in standbyCtx, titleFont, bodyFont, hintFont);
        });

        // Tile 1 (col 1, row 0): Aim Mode Active Viewport + Center Reticle + Top HUD + Live Mini Controller Overlay
        RenderTile(d2dCtx, 1, 0, tileW, tileH, () =>
        {
            var vp = new ViewportRect(0, 0, tileW, tileH);
            DrawSyntheticActiveVrBackdrop(d2dCtx, tileW, tileH);
            MonocleViewportRenderer.DrawHudBar(d2dCtx, dwrite, hudFont, aimModeSnap, bindings, onlineTelemetry, 144f, gamepadConnected: false, opacity: 1.0f);
            liveOverlay.Render(d2dCtx, dwrite, vp, in aimModeSnap, bindings);
            MonocleViewportRenderer.DrawUnifiedReticle(d2dCtx, aimModeSnap, vp);
        });

        // Tile 2 (col 0, row 1): Menu Tab 0 (Controls & Stereo Focus)
        RenderTile(d2dCtx, 0, 1, tileW, tileH, () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, tileW, tileH);
            menu.Open(PauseMenuTab.ControlsAndMovement);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, tileW, tileH, 1.0, in onlineMenuCtx);
        });

        // Tile 3 (col 1, row 1): Menu Tab 1 (Dual-Wield Keybindings Diagram)
        RenderTile(d2dCtx, 1, 1, tileW, tileH, () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, tileW, tileH);
            menu.Open(PauseMenuTab.KeyBindings);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, tileW, tileH, 1.0, in onlineMenuCtx);
        });

        // Tile 4 (col 0, row 2): Menu Tab 2 (Display & Driver Status)
        RenderTile(d2dCtx, 0, 2, tileW, tileH, () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, tileW, tileH);
            menu.Open(PauseMenuTab.DisplayAndStatus);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, tileW, tileH, 1.0, in onlineMenuCtx);
        });

        // Tile 5 (col 1, row 2): Menu Tab 3 (Updates)
        RenderTile(d2dCtx, 1, 2, tileW, tileH, () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, tileW, tileH);
            menu.Open(PauseMenuTab.Updates);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, tileW, tileH, 1.0, in onlineMenuCtx);
        });

        // Crisp 1px grid dividers between tiles
        using (ID2D1SolidColorBrush gridSep = d2dCtx.CreateSolidColorBrush(SteamVrTheme.SubtleBorder))
        {
            d2dCtx.DrawLine(new Vector2(tileW, 0), new Vector2(tileW, totalH), gridSep, 1.0f);
            d2dCtx.DrawLine(new Vector2(0, tileH), new Vector2(totalW, tileH), gridSep, 1.0f);
            d2dCtx.DrawLine(new Vector2(0, tileH * 2), new Vector2(totalW, tileH * 2), gridSep, 1.0f);
        }

        d2dCtx.EndDraw();

        byte[] pngBytes = WicTextureEncoder.EncodeTextureToPng(device, context, collageTex);
        File.WriteAllBytes(fullPath, pngBytes);
    }

    public static void RenderV3PreviewSuiteToDirectory(string outputDir)
    {
        string fullDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullDir);

        const int w = 1600;
        const int h = 960;

        FeatureLevel[] featureLevels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels,
            out ID3D11Device? createdDevice,
            out _,
            out ID3D11DeviceContext? createdContext).CheckError();

        using ID3D11Device device = createdDevice!;
        using ID3D11DeviceContext context = createdContext!;
        using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
        using ID2D1Factory1 d2dFactory = D2D.D2D1.D2D1CreateFactory<ID2D1Factory1>();
        using ID2D1Device d2dDevice = d2dFactory.CreateDevice(dxgiDevice);
        using ID2D1DeviceContext d2dCtx = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        using IDWriteFactory dwrite = DWrite.DWrite.DWriteCreateFactory<IDWriteFactory>();

        using IDWriteTextFormat hudFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 12.5f);
        hudFont.ParagraphAlignment = ParagraphAlignment.Center;
        using IDWriteTextFormat titleFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.SemiBold, 22f);
        titleFont.TextAlignment = TextAlignment.Center;
        titleFont.ParagraphAlignment = ParagraphAlignment.Center;
        using IDWriteTextFormat bodyFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 14f);
        bodyFont.TextAlignment = TextAlignment.Center;
        bodyFont.ParagraphAlignment = ParagraphAlignment.Center;
        using IDWriteTextFormat hintFont = MonocleViewportRenderer.CreateTextFormatWithFallback(dwrite, FontWeight.Normal, 12.5f);
        hintFont.TextAlignment = TextAlignment.Center;
        hintFont.ParagraphAlignment = ParagraphAlignment.Center;

        using ID3D11Texture2D frameTex = device.CreateTexture2D(new Texture2DDescription
        {
            Width = w,
            Height = h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });
        using IDXGISurface frameSurf = frameTex.QueryInterface<IDXGISurface>();
        using ID2D1Bitmap1 frameTarget = d2dCtx.CreateBitmapFromDxgiSurface(
            frameSurf,
            new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw));

        MonocleBindingsConfig bindings = MonocleBindingsConfig.CreateDefault();
        var display = DisplayConfig.DefaultWidescreen;
        var input = new MonocleInputController(display, bindings: bindings);
        input.SetDriverConnected(true);
        input.ApplyMouseDelta(18f, -10f, altHeld: false);
        MonocleSnapshot onlineSnap = input.Step(0.016f, KeyMoveState.Empty);

        var onlineTelemetry = new MonocleTelemetrySnapshot(
            PresentFrameCount: 2400,
            VsyncFrameCount: 2400,
            SharedTextureHandle: 0,
            TextureWidth: 3840,
            TextureHeight: 1080,
            EyeWidth: 1920,
            EyeHeight: 1080,
            RefreshRateMilliHz: 144000,
            HmdObjectId: 0,
            LeftObjectId: 1,
            RightObjectId: 2,
            HorizontalFovDegrees: 100f,
            DriverFlags: ShmConstants.DriverFlagActive | ShmConstants.DriverFlagHmdConnected | ShmConstants.DriverFlagLeftConnected | ShmConstants.DriverFlagRightConnected,
            HapticWriteIndex: 0);

        var standbyCtx = new PauseMenuContext(
            Snapshot: onlineSnap,
            DisplayConfig: display,
            Telemetry: default,
            IsDriverOnline: false,
            SteamVrPreRunning: false,
            IsDriverRegistered: true,
            IsSandbox: false,
            DriverStatusText: "驱动已注册，点击上方按钮即可启动 SteamVR",
            Bindings: bindings,
            Vsync: false,
            IsSteamVrLaunching: false,
            IsLaunchButtonHovered: false,
            CurrentFps: 0f);

        var onlineMenuCtx = new PauseMenuContext(
            Snapshot: onlineSnap,
            DisplayConfig: display,
            Telemetry: onlineTelemetry,
            IsDriverOnline: true,
            SteamVrPreRunning: false,
            IsDriverRegistered: true,
            IsSandbox: false,
            DriverStatusText: "驱动已就绪：<Monocle安装目录>\\driver\\monocle",
            Bindings: bindings,
            Vsync: false,
            CurrentFps: 144f);

        var vp = new ViewportRect(0, 0, w, h);
        using var menu = new MonoclePauseMenu();
        using var liveOverlay = new LiveControllerOverlayRenderer();

        void RenderAndSave(string fileName, Action draw)
        {
            d2dCtx.Target = frameTarget;
            d2dCtx.SetDpi(96f, 96f);
            d2dCtx.BeginDraw();
            d2dCtx.Clear(SteamVrTheme.StandbySpaceBg);
            draw();
            d2dCtx.EndDraw();
            byte[] png = WicTextureEncoder.EncodeTextureToPng(device, context, frameTex);
            File.WriteAllBytes(Path.Combine(fullDir, fileName), png);
        }

        // v14 Shot 1: Live viewport + minimalist HUD (Aim + MouseStick active) + bottom-right live controller overlay + center reticle
        MonocleSnapshot hudAimStickSnap = onlineSnap with
        {
            ActiveHand = HandSide.Right,
            ShouldHideSystemCursor = true,
            IsAimModeHeld = true,
            IsAimModeActive = true,
            AimModeBlend = 1.0f,
            IsMouseStickHeld = true,
            ShowControllerOverlay = true,
            LeftInput = onlineSnap.LeftInput with
            {
                JoystickX = -0.65f,
                JoystickY = 0.72f,
            },
            RightInput = onlineSnap.RightInput with
            {
                JoystickX = 0.71f,
                JoystickY = 0.71f,
                Trigger = 0.75f,
                Grip = 0.40f,
                PrimaryClick = true,
                SecondaryClick = true,
                TriggerClick = true,
            },
        };
        RenderAndSave("01_hud_aim_stick.png", () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, w, h);
            MonocleViewportRenderer.DrawHudBar(d2dCtx, dwrite, hudFont, hudAimStickSnap, bindings, onlineTelemetry, 144f, gamepadConnected: false, opacity: 1.0f);
            liveOverlay.Render(d2dCtx, dwrite, vp, in hudAimStickSnap, bindings);
            MonocleViewportRenderer.DrawUnifiedReticle(d2dCtx, hudAimStickSnap, vp);
        });

        // v14 Shot 2: Left hand active + Ctrl wrist rotate + non-zero wrist attitude + Shift/Q/RMB/TriggerTouch lit
        MonocleSnapshot hudWristLeftSnap = onlineSnap with
        {
            ActiveHand = HandSide.Left,
            ShouldHideSystemCursor = true,
            IsAimModeActive = false,
            IsWristRotateHeld = true,
            ShowControllerOverlay = true,
            LeftHandAttitude = new HandAttitudeOffset(RollDegrees: 12f, PitchDegrees: -8f, YawDegrees: 22f),
            LeftInput = onlineSnap.LeftInput with
            {
                JoystickX = 0.0f,
                JoystickY = 0.85f,
                JoystickClick = true,
                SecondaryClick = true,
                Trigger = 0.20f,
                TriggerTouch = true,
                Grip = 0.85f,
            },
            RightInput = onlineSnap.RightInput with
            {
                JoystickX = -0.35f,
                JoystickY = -0.25f,
            },
        };
        RenderAndSave("02_hud_wrist_left.png", () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, w, h);
            MonocleViewportRenderer.DrawHudBar(d2dCtx, dwrite, hudFont, hudWristLeftSnap, bindings, onlineTelemetry, 144f, gamepadConnected: false, opacity: 1.0f);
            liveOverlay.Render(d2dCtx, dwrite, vp, in hudWristLeftSnap, bindings);
            MonocleViewportRenderer.DrawUnifiedReticle(d2dCtx, hudWristLeftSnap, vp);
        });

        // v14 Shot 3: Settings Keybindings Tab (fixed dual Oculus Touch diagram + 3 category cards)
        RenderAndSave("03_settings_keymap_v14.png", () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, w, h);
            menu.Open(PauseMenuTab.KeyBindings);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, w, h, 3.2, in onlineMenuCtx);
        });

        // v14 Shot 4: Settings Controls Tab (live mini controller overlay switch + wrist reset)
        RenderAndSave("04_settings_controls_v14.png", () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, w, h);
            menu.Open(PauseMenuTab.ControlsAndMovement);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, w, h, 4.1, in onlineMenuCtx);
        });

        // v14 Shot 4b: Settings Display & Driver Tab (new-eye-frame VSync explanation)
        RenderAndSave("04b_settings_display_v14.png", () =>
        {
            DrawSyntheticActiveVrBackdrop(d2dCtx, w, h);
            menu.Open(PauseMenuTab.DisplayAndStatus);
            menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);
            menu.Render(d2dCtx, dwrite, w, h, 4.5, in onlineMenuCtx);
        });

        // v14 Shot 5: Standby Dashboard (dynamic Esc / F1 / F2 / F9 hint)
        RenderAndSave("05_standby_v14.png", () =>
        {
            menu.Close();
            MonocleViewportRenderer.DrawStandbyViewport(d2dCtx, vp, 2.4, in standbyCtx, titleFont, bodyFont, hintFont);
        });

        // v0.12.0 Shot 6 & 7: Windowed Test Bench (960x540) — Controls tab + Perf Load tab
        {
            const int tbW = 960;
            const int tbH = 540;
            using ID3D11Texture2D tbTex = device.CreateTexture2D(new Texture2DDescription
            {
                Width = tbW,
                Height = tbH,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
            using IDXGISurface tbSurf = tbTex.QueryInterface<IDXGISurface>();
            using ID2D1Bitmap1 tbTarget = d2dCtx.CreateBitmapFromDxgiSurface(
                tbSurf,
                new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw));

            var testBench = new TestBenchOverlayPanel();
            MonocleSnapshot tbSnap = onlineSnap with { RunMode = MonocleRunMode.Test };
            var sampleProfile = new PerfSimulationProfile(
                SceneGpuLoadMs: 6.5,
                VramReservationMb: 1024,
                CpuContentionThreads: 4,
                CpuContentionDuty: 0.65,
                FrameDropEveryN: 10,
                ExtraFrameDelayMs: 2.0);
            var sampleTelemetry = new PerfTelemetrySnapshot(
                SampleCount: 240,
                WindowSeconds: 2.0,
                TargetHz: 144.0,
                EffectiveFps: 118.4,
                FrameIntervalAvgMs: 8.4,
                FrameIntervalP50Ms: 8.1,
                FrameIntervalP95Ms: 11.6,
                FrameIntervalP99Ms: 14.2,
                FrameIntervalMaxMs: 16.5,
                OverBudgetFrameCount: 42,
                Over2xBudgetFrameCount: 4,
                SceneGpuAvgMs: 6.4,
                SceneGpuP95Ms: 7.2,
                SceneGpuMaxMs: 8.1,
                DroppedFrameCount: 24,
                ReprojectionRatio: 0.175,
                ActiveProfile: sampleProfile,
                DisplayWidth: 1920,
                DisplayHeight: 1080,
                HostPrivateBytes: 128L * 1024 * 1024,
                HostWorkingSetBytes: 192L * 1024 * 1024,
                HostHandleCount: 420);

            void SaveTestBenchShot(string fileName, TestBenchTab tab)
            {
                testBench.SetActiveTabForVerification(tab);
                d2dCtx.Target = tbTarget;
                d2dCtx.SetDpi(96f, 96f);
                d2dCtx.BeginDraw();
                d2dCtx.Clear(SteamVrTheme.StandbySpaceBg);
                DrawSyntheticActiveVrBackdrop(d2dCtx, tbW, tbH);
                testBench.Render(d2dCtx, dwrite, tbW, tbH, in tbSnap, in sampleProfile, in sampleTelemetry);
                d2dCtx.EndDraw();
                byte[] png = WicTextureEncoder.EncodeTextureToPng(device, context, tbTex);
                File.WriteAllBytes(Path.Combine(fullDir, fileName), png);
            }

            SaveTestBenchShot("06_testbench_controls.png", TestBenchTab.Controls);
            SaveTestBenchShot("07_testbench_perf.png", TestBenchTab.Perf);
        }

        // 7. v5 multi-resolution offscreen UI verification: 1066x600 (1600x900 @ 150% DPI) + 1536x800
        void RenderSizedMenuSuite(int targetW, int targetH, string prefix, bool includeControlsScrolledBottom)
        {
            using ID3D11Texture2D sizedTex = device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)targetW,
                Height = (uint)targetH,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
            using IDXGISurface sizedSurf = sizedTex.QueryInterface<IDXGISurface>();
            using ID2D1Bitmap1 sizedTarget = d2dCtx.CreateBitmapFromDxgiSurface(
                sizedSurf,
                new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw));

            void SaveTab(string fileName, PauseMenuTab tab, bool scrollToBottom)
            {
                menu.Open(tab);
                menu.SetSimulatedPointerForVerification(-100f, -100f, snapAnim: true);

                // Warm-up pass so _maxScrollY and scrollbar layout settle deterministically
                d2dCtx.Target = sizedTarget;
                d2dCtx.SetDpi(96f, 96f);
                d2dCtx.BeginDraw();
                d2dCtx.Clear(SteamVrTheme.StandbySpaceBg);
                DrawSyntheticActiveVrBackdrop(d2dCtx, targetW, targetH);
                menu.Render(d2dCtx, dwrite, targetW, targetH, 5.0, in onlineMenuCtx);
                d2dCtx.EndDraw();

                if (scrollToBottom)
                {
                    menu.SetScrollForVerification(9999f);
                }

                d2dCtx.Target = sizedTarget;
                d2dCtx.SetDpi(96f, 96f);
                d2dCtx.BeginDraw();
                d2dCtx.Clear(SteamVrTheme.StandbySpaceBg);
                DrawSyntheticActiveVrBackdrop(d2dCtx, targetW, targetH);
                menu.Render(d2dCtx, dwrite, targetW, targetH, 5.1, in onlineMenuCtx);
                d2dCtx.EndDraw();

                byte[] png = WicTextureEncoder.EncodeTextureToPng(device, context, sizedTex);
                File.WriteAllBytes(Path.Combine(fullDir, fileName), png);
            }

            SaveTab($"{prefix}-tab0-controls-top.png", PauseMenuTab.ControlsAndMovement, scrollToBottom: false);
            if (includeControlsScrolledBottom)
            {
                SaveTab($"{prefix}-tab0-controls-bottom.png", PauseMenuTab.ControlsAndMovement, scrollToBottom: true);
            }
            SaveTab($"{prefix}-tab1-bindings.png", PauseMenuTab.KeyBindings, scrollToBottom: false);
            SaveTab($"{prefix}-tab2-system.png", PauseMenuTab.DisplayAndStatus, scrollToBottom: false);
            SaveTab($"{prefix}-tab3-updates.png", PauseMenuTab.Updates, scrollToBottom: false);
        }

        RenderSizedMenuSuite(1066, 600, "v5-1066x600", includeControlsScrolledBottom: true);
        RenderSizedMenuSuite(1536, 800, "v5-1536x800", includeControlsScrolledBottom: false);
    }

    private static void DrawSyntheticActiveVrBackdrop(ID2D1DeviceContext ctx, float w, float h)
    {
        // Clean synthetic dark VR environment horizon + perspective grid (offscreen only, never desktop)
        using ID2D1SolidColorBrush skyBrush = ctx.CreateSolidColorBrush(SteamVrTheme.Rgb(0x0D, 0x15, 0x20));
        ctx.FillRectangle(new RawRectF(0, 0, w, h), skyBrush);

        float horizonY = h * 0.54f;
        using ID2D1SolidColorBrush floorBrush = ctx.CreateSolidColorBrush(SteamVrTheme.Rgb(0x0A, 0x10, 0x18));
        ctx.FillRectangle(new RawRectF(0, horizonY, w, h), floorBrush);

        using ID2D1SolidColorBrush horizonGlow = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x3A, 0x9A, 0xED, 0.14f));
        ctx.FillRectangle(new RawRectF(0, horizonY - 2f, w, horizonY + 2f), horizonGlow);

        using ID2D1SolidColorBrush gridBrush = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x3A, 0x9A, 0xED, 0.16f));
        // Perspective horizontal floor lines
        for (int i = 1; i <= 10; i++)
        {
            float t = i / 10f;
            float y = horizonY + (h - horizonY) * (t * t);
            ctx.DrawLine(new Vector2(0, y), new Vector2(w, y), gridBrush, 1.0f);
        }
        // Perspective converging lines toward vanishing point
        float vpX = w * 0.5f;
        for (int i = -10; i <= 10; i++)
        {
            float bottomX = vpX + i * 165f;
            ctx.DrawLine(new Vector2(vpX + i * 22f, horizonY), new Vector2(bottomX, h), gridBrush, 1.0f);
        }

        // Subtle distant floating K-Lab target panel (strict 2px radius)
        using ID2D1SolidColorBrush panelFill = ctx.CreateSolidColorBrush(SteamVrTheme.Rgba(0x10, 0x19, 0x2B, 0.55f));
        using ID2D1SolidColorBrush panelBorder = ctx.CreateSolidColorBrush(SteamVrTheme.WithAlpha(SteamVrTheme.OpticalGlow, 0.24f));
        var targetCard = new RoundedRectangle(new RawRectF(w * 0.80f, h * 0.08f, w * 0.96f, h * 0.22f), SteamVrTheme.CardRadius, SteamVrTheme.CardRadius);
        ctx.FillRoundedRectangle(targetCard, panelFill);
        ctx.DrawRoundedRectangle(targetCard, panelBorder, 1.0f);
    }

    private static void RenderTile(ID2D1DeviceContext ctx, int col, int row, int tileW, int tileH, Action draw)
    {
        float ox = col * tileW;
        float oy = row * tileH;
        Matrix3x2 prev = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateTranslation(ox, oy);
        ctx.PushAxisAlignedClip(new RawRectF(0, 0, tileW, tileH), AntialiasMode.Aliased);
        try
        {
            draw();
        }
        finally
        {
            ctx.PopAxisAlignedClip();
            ctx.Transform = prev;
        }
    }
}

/// <summary>
/// Offscreen D3D11 + Vortice.WIC frame capture provider used in --headless mode.
/// Reads live OpenVR mirror texture or driver shared texture when available, otherwise renders
/// a clean offscreen dark frame at the configured eye resolution.
/// </summary>
internal sealed class HeadlessD3D11FrameCapture : IMonocleFrameCapture, IDisposable
{
    private readonly DisplayConfig _displayConfig;
    private readonly Func<CVRCompositor?> _compositorAccessor;
    private readonly Func<MonocleTelemetrySnapshot> _telemetryAccessor;
    private readonly object _lock = new();

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private bool _disposed;

    public HeadlessD3D11FrameCapture(
        DisplayConfig displayConfig,
        Func<CVRCompositor?> compositorAccessor,
        Func<MonocleTelemetrySnapshot> telemetryAccessor)
    {
        _displayConfig = displayConfig;
        _compositorAccessor = compositorAccessor;
        _telemetryAccessor = telemetryAccessor;
    }

    public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureDevice();

            MonocleTelemetrySnapshot telemetry = _telemetryAccessor();
            CVRCompositor? compositor = _compositorAccessor();
            if (telemetry.IsDriverActive && telemetry.SharedTextureHandle != 0 &&
                TryCaptureFromSharedHandle(telemetry, out byte[]? sharedPng) && sharedPng is not null)
            {
                return Task.FromResult(sharedPng);
            }

            if (compositor is not null && TryCaptureFromOpenVrMirror(compositor, out byte[]? mirrorPng) && mirrorPng is not null)
            {
                return Task.FromResult(mirrorPng);
            }

            return Task.FromResult(RenderFallbackStandbyPng(telemetry));
        }
    }

    public Task<CapturedFrameData> CaptureRawFrameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureDevice();

            MonocleTelemetrySnapshot telemetry = _telemetryAccessor();
            CVRCompositor? compositor = _compositorAccessor();
            if (telemetry.IsDriverActive && telemetry.SharedTextureHandle != 0 &&
                TryCaptureRawFromSharedHandle(telemetry, out CapturedFrameData sharedRaw))
            {
                return Task.FromResult(sharedRaw);
            }

            if (compositor is not null && TryCaptureRawFromOpenVrMirror(compositor, out CapturedFrameData mirrorRaw))
            {
                return Task.FromResult(mirrorRaw);
            }

            return Task.FromResult(RenderFallbackStandbyRaw(telemetry));
        }
    }

    private void EnsureDevice()
    {
        if (_device is not null) return;
        FeatureLevel[] featureLevels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels,
            out ID3D11Device? dev,
            out _,
            out ID3D11DeviceContext? ctx).CheckError();
        _device = dev!;
        _context = ctx!;
    }

    private bool TryCaptureFromOpenVrMirror(CVRCompositor compositor, out byte[]? pngBytes)
    {
        pngBytes = null;
        nint srvPtr = nint.Zero;
        EVRCompositorError err = compositor.GetMirrorTextureD3D11(EVREye.Eye_Left, _device!.NativePointer, ref srvPtr);
        if (err != EVRCompositorError.None || srvPtr == nint.Zero)
        {
            return false;
        }

        try
        {
            Marshal.AddRef(srvPtr);
            using var srv = new ID3D11ShaderResourceView(srvPtr);
            using ID3D11Resource res = srv.Resource;
            using ID3D11Texture2D? srcTex = res.QueryInterfaceOrNull<ID3D11Texture2D>();
            if (srcTex is null) return false;

            Texture2DDescription srcDesc = srcTex.Description;
            Format fmt = srcDesc.Format switch
            {
                Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
                Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
                _ => Format.Unknown,
            };
            if (fmt == Format.Unknown) return false;

            pngBytes = WicTextureEncoder.EncodeTextureToPng(_device!, _context!, srcTex);
            return true;
        }
        finally
        {
            try { compositor.ReleaseMirrorTextureD3D11(srvPtr); } catch { }
        }
    }

    private bool TryCaptureFromSharedHandle(MonocleTelemetrySnapshot telemetry, out byte[]? pngBytes)
    {
        pngBytes = null;
        nint rawHandle = unchecked((nint)telemetry.SharedTextureHandle);
        ID3D11Texture2D? sharedTex = null;
        try
        {
            sharedTex = _device!.OpenSharedResource<ID3D11Texture2D>(rawHandle);
        }
        catch
        {
            try
            {
                using ID3D11Device1 dev1 = _device!.QueryInterface<ID3D11Device1>();
                sharedTex = dev1.OpenSharedResource1<ID3D11Texture2D>(rawHandle);
            }
            catch
            {
                return false;
            }
        }

        using (sharedTex)
        {
            Texture2DDescription srcDesc = sharedTex.Description;
            int eyeW = Math.Clamp(telemetry.EyeWidth > 0 ? telemetry.EyeWidth : (int)(srcDesc.Width / 2), 1, (int)srcDesc.Width);
            int eyeH = Math.Clamp(telemetry.EyeHeight > 0 ? telemetry.EyeHeight : (int)srcDesc.Height, 1, (int)srcDesc.Height);
            Format fmt = srcDesc.Format switch
            {
                Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
                Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
                _ => Format.Unknown,
            };
            if (fmt == Format.Unknown) return false;

            using ID3D11Texture2D eyeTex = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)eyeW,
                Height = (uint)eyeH,
                MipLevels = 1,
                ArraySize = 1,
                Format = fmt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });

            var box = new Box(0, 0, 0, eyeW, eyeH, 1);
            if ((srcDesc.MiscFlags & ResourceOptionFlags.SharedKeyedMutex) != 0)
            {
                using IDXGIKeyedMutex? keyedMutex = sharedTex.QueryInterfaceOrNull<IDXGIKeyedMutex>();
                if (keyedMutex is not null)
                {
                    if (MonocleViewportRenderer.TryAcquireKeyedMutex(keyedMutex, 0, 50) != 0)
                    {
                        return false;
                    }

                    try
                    {
                        _context!.CopySubresourceRegion(eyeTex, 0, 0, 0, 0, sharedTex, 0, box);
                    }
                    finally
                    {
                        keyedMutex.ReleaseSync(0);
                    }

                    pngBytes = WicTextureEncoder.EncodeTextureToPng(_device!, _context!, eyeTex);
                    return true;
                }
            }

            _context!.CopySubresourceRegion(eyeTex, 0, 0, 0, 0, sharedTex, 0, box);
            pngBytes = WicTextureEncoder.EncodeTextureToPng(_device!, _context!, eyeTex);
            return true;
        }
    }

    private byte[] RenderFallbackStandbyPng(MonocleTelemetrySnapshot telemetry)
    {
        using ID3D11Texture2D tex = CreateFallbackStandbyTexture(telemetry);
        return WicTextureEncoder.EncodeTextureToPng(_device!, _context!, tex);
    }

    private CapturedFrameData RenderFallbackStandbyRaw(MonocleTelemetrySnapshot telemetry)
    {
        using ID3D11Texture2D tex = CreateFallbackStandbyTexture(telemetry);
        (int w, int h, byte[] bgra) = WicTextureEncoder.ReadBgraPixels(_device!, _context!, tex);
        return new CapturedFrameData(
            Width: w,
            Height: h,
            BgraPixels: bgra,
            TimestampUs: MonocleSharedMemory.GetMonotonicMicroseconds(),
            HmdPose: default,
            LeftHandPose: default,
            RightHandPose: default);
    }

    private bool TryCaptureRawFromOpenVrMirror(CVRCompositor compositor, out CapturedFrameData rawFrame)
    {
        rawFrame = default;
        nint srvPtr = nint.Zero;
        EVRCompositorError err = compositor.GetMirrorTextureD3D11(EVREye.Eye_Left, _device!.NativePointer, ref srvPtr);
        if (err != EVRCompositorError.None || srvPtr == nint.Zero)
        {
            return false;
        }

        try
        {
            Marshal.AddRef(srvPtr);
            using var srv = new ID3D11ShaderResourceView(srvPtr);
            using ID3D11Resource res = srv.Resource;
            using ID3D11Texture2D? srcTex = res.QueryInterfaceOrNull<ID3D11Texture2D>();
            if (srcTex is null) return false;

            Texture2DDescription srcDesc = srcTex.Description;
            Format fmt = srcDesc.Format switch
            {
                Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
                Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
                _ => Format.Unknown,
            };
            if (fmt == Format.Unknown) return false;

            (int w, int h, byte[] bgra) = WicTextureEncoder.ReadBgraPixels(_device!, _context!, srcTex);
            rawFrame = new CapturedFrameData(w, h, bgra, MonocleSharedMemory.GetMonotonicMicroseconds(), default, default, default);
            return true;
        }
        finally
        {
            try { compositor.ReleaseMirrorTextureD3D11(srvPtr); } catch { }
        }
    }

    private bool TryCaptureRawFromSharedHandle(MonocleTelemetrySnapshot telemetry, out CapturedFrameData rawFrame)
    {
        rawFrame = default;
        nint rawHandle = unchecked((nint)telemetry.SharedTextureHandle);
        ID3D11Texture2D? sharedTex = null;
        try
        {
            sharedTex = _device!.OpenSharedResource<ID3D11Texture2D>(rawHandle);
        }
        catch
        {
            try
            {
                using ID3D11Device1 dev1 = _device!.QueryInterface<ID3D11Device1>();
                sharedTex = dev1.OpenSharedResource1<ID3D11Texture2D>(rawHandle);
            }
            catch
            {
                return false;
            }
        }

        using (sharedTex)
        {
            Texture2DDescription srcDesc = sharedTex.Description;
            int eyeW = Math.Clamp(telemetry.EyeWidth > 0 ? telemetry.EyeWidth : (int)(srcDesc.Width / 2), 1, (int)srcDesc.Width);
            int eyeH = Math.Clamp(telemetry.EyeHeight > 0 ? telemetry.EyeHeight : (int)srcDesc.Height, 1, (int)srcDesc.Height);
            Format fmt = srcDesc.Format switch
            {
                Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
                Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
                _ => Format.Unknown,
            };
            if (fmt == Format.Unknown) return false;

            using ID3D11Texture2D eyeTex = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)eyeW,
                Height = (uint)eyeH,
                MipLevels = 1,
                ArraySize = 1,
                Format = fmt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });

            var box = new Box(0, 0, 0, eyeW, eyeH, 1);
            if ((srcDesc.MiscFlags & ResourceOptionFlags.SharedKeyedMutex) != 0)
            {
                using IDXGIKeyedMutex? keyedMutex = sharedTex.QueryInterfaceOrNull<IDXGIKeyedMutex>();
                if (keyedMutex is not null)
                {
                    if (MonocleViewportRenderer.TryAcquireKeyedMutex(keyedMutex, 0, 50) != 0)
                    {
                        return false;
                    }

                    try
                    {
                        _context!.CopySubresourceRegion(eyeTex, 0, 0, 0, 0, sharedTex, 0, box);
                    }
                    finally
                    {
                        keyedMutex.ReleaseSync(0);
                    }

                    (int rw, int rh, byte[] rbgra) = WicTextureEncoder.ReadBgraPixels(_device!, _context!, eyeTex);
                    rawFrame = new CapturedFrameData(rw, rh, rbgra, MonocleSharedMemory.GetMonotonicMicroseconds(), default, default, default);
                    return true;
                }
            }

            _context!.CopySubresourceRegion(eyeTex, 0, 0, 0, 0, sharedTex, 0, box);
            (int w, int h, byte[] bgra) = WicTextureEncoder.ReadBgraPixels(_device!, _context!, eyeTex);
            rawFrame = new CapturedFrameData(w, h, bgra, MonocleSharedMemory.GetMonotonicMicroseconds(), default, default, default);
            return true;
        }
    }

    private ID3D11Texture2D CreateFallbackStandbyTexture(MonocleTelemetrySnapshot telemetry)
    {
        int w = telemetry.EyeWidth > 0 ? telemetry.EyeWidth : _displayConfig.RenderWidth;
        int h = telemetry.EyeHeight > 0 ? telemetry.EyeHeight : _displayConfig.RenderHeight;

        ID3D11Texture2D tex = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });

        using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using ID2D1Factory1 d2dFactory = D2D.D2D1.D2D1CreateFactory<ID2D1Factory1>();
        using ID2D1Device d2dDevice = d2dFactory.CreateDevice(dxgiDevice);
        using ID2D1DeviceContext d2dCtx = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        using IDXGISurface surf = tex.QueryInterface<IDXGISurface>();
        using ID2D1Bitmap1 target = d2dCtx.CreateBitmapFromDxgiSurface(
            surf,
            new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw));

        d2dCtx.Target = target;
        d2dCtx.BeginDraw();
        d2dCtx.Clear(new Color4(0x14 / 255f, 0x1A / 255f, 0x22 / 255f, 1.0f));
        using IDWriteFactory dwFactory = DWrite.DWrite.DWriteCreateFactory<IDWriteFactory>();
        using IDWriteTextFormat font = MonocleViewportRenderer.CreateTextFormatWithFallback(dwFactory, FontWeight.SemiBold, 24f);
        font.TextAlignment = TextAlignment.Center;
        font.ParagraphAlignment = ParagraphAlignment.Center;
        using ID2D1SolidColorBrush brush = d2dCtx.CreateSolidColorBrush(new Color4(0.84f, 0.90f, 0.96f, 0.95f));
        float hz = telemetry.RefreshRateHz > 1f ? telemetry.RefreshRateHz : _displayConfig.RefreshRateHz;
        string caption = string.Format(
            CultureInfo.InvariantCulture,
            "Monocle Headless  |  {0}x{1} @ {2:F0} Hz  |  Driver {3}",
            w, h, hz, telemetry.IsDriverActive ? "Active" : "Standby");
        d2dCtx.DrawText(caption, font, new RawRectF(0, 0, w, h), brush);
        d2dCtx.EndDraw();

        return tex;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _context?.Dispose();
            _device?.Dispose();
            _context = null;
            _device = null;
        }
    }
}

/// <summary>
/// Lightweight offscreen D3D11 VRApplication_Scene frame submitter for --headless mode.
/// Keeps SteamVR vrcompositor in active scene compositing state (WaitGetPoses + Submit)
/// so world-space overlays and live eye textures composite cleanly without an external game,
/// and optionally pumps IVRInput action/skeletal state into a <see cref="SceneInputProbeTracker"/>.
/// </summary>
internal sealed class HeadlessScenePumper : IDisposable
{
    private static readonly (string ResourceName, string FileName)[] SceneProbeAssets =
    [
        ("KLab.Monocle.App.Assets.SceneProbe.scene_probe_actions.json", "scene_probe_actions.json"),
        ("KLab.Monocle.App.Assets.SceneProbe.scene_probe_bindings_oculus_touch.json", "scene_probe_bindings_oculus_touch.json"),
        ("KLab.Monocle.App.Assets.SceneProbe.scene_probe_bindings_knuckles.json", "scene_probe_bindings_knuckles.json"),
    ];

    private readonly Func<CVRCompositor?> _compositorAccessor;
    private readonly SceneInputProbeTracker? _inputProbe;
    private readonly MonoclePerfSimulator? _perfSimulator;
    private readonly double _targetHz;
    private readonly int _width;
    private readonly int _height;
    private readonly TrackedDevicePose_t[] _renderPoses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    private readonly TrackedDevicePose_t[] _gamePoses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];

    private Thread? _thread;
    private volatile bool _running;
    private bool _disposed;

    public HeadlessScenePumper(
        Func<CVRCompositor?> compositorAccessor,
        SceneInputProbeTracker? inputProbe = null,
        MonoclePerfSimulator? perfSimulator = null,
        double targetHz = 144.0,
        int width = 640,
        int height = 360)
    {
        _compositorAccessor = compositorAccessor;
        _inputProbe = inputProbe;
        _perfSimulator = perfSimulator;
        _targetHz = double.IsFinite(targetHz) && targetHz > 1.0 ? targetHz : 144.0;
        _width = Math.Clamp(width, 256, 1920);
        _height = Math.Clamp(height, 256, 1080);
    }

    public void Start()
    {
        if (_running || _disposed) return;
        _running = true;
        _thread = new Thread(PumpLoop)
        {
            Name = "MonocleHeadlessScene",
            IsBackground = true,
        };
        _thread.Start();
    }

    public void RequestStop()
    {
        _running = false;
    }

    private sealed class SceneInputHandles
    {
        public ulong ActionSet;
        public ulong LeftSource;
        public ulong RightSource;
        public ulong TriggerClick;
        public ulong TriggerPull;
        public ulong TriggerTouch;
        public ulong GripClick;
        public ulong GripPull;
        public ulong GripTouch;
        public ulong StickXy;
        public ulong StickClick;
        public ulong StickTouch;
        public ulong PrimaryClick;
        public ulong PrimaryTouch;
        public ulong SecondaryClick;
        public ulong SecondaryTouch;
        public ulong MenuClick;
        public ulong SystemClick;
        public ulong ThumbRestTouch;
        public ulong SkeletonLeft;
        public ulong SkeletonRight;
        public VRActiveActionSet_t[] ActiveSets = [];
    }

    private static SceneInputHandles? TryInitializeSceneInputProbe(out string? tempManifestDir)
    {
        tempManifestDir = null;
        CVRInput? vrInput = OpenVR.Input;
        if (vrInput is null)
        {
            return null;
        }

        string dir = Path.Combine(
            Path.GetTempPath(),
            $"monocle-scene-probe-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        tempManifestDir = dir;

        Assembly asm = Assembly.GetExecutingAssembly();
        foreach ((string resName, string fileName) in SceneProbeAssets)
        {
            using Stream? stream = asm.GetManifestResourceStream(resName);
            if (stream is null)
            {
                return null;
            }
            string dest = Path.Combine(dir, fileName);
            using FileStream fs = File.Create(dest);
            stream.CopyTo(fs);
        }

        string manifestPath = Path.Combine(dir, "scene_probe_actions.json");
        if (vrInput.SetActionManifestPath(manifestPath) != EVRInputError.None)
        {
            return null;
        }

        var h = new SceneInputHandles();
        if (vrInput.GetActionSetHandle("/actions/scene_probe", ref h.ActionSet) != EVRInputError.None ||
            h.ActionSet == OpenVR.k_ulInvalidActionSetHandle)
        {
            return null;
        }

        vrInput.GetInputSourceHandle("/user/hand/left", ref h.LeftSource);
        vrInput.GetInputSourceHandle("/user/hand/right", ref h.RightSource);

        vrInput.GetActionHandle("/actions/scene_probe/in/trigger_click", ref h.TriggerClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/trigger_pull", ref h.TriggerPull);
        vrInput.GetActionHandle("/actions/scene_probe/in/trigger_touch", ref h.TriggerTouch);
        vrInput.GetActionHandle("/actions/scene_probe/in/grip_click", ref h.GripClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/grip_pull", ref h.GripPull);
        vrInput.GetActionHandle("/actions/scene_probe/in/grip_touch", ref h.GripTouch);
        vrInput.GetActionHandle("/actions/scene_probe/in/stick_xy", ref h.StickXy);
        vrInput.GetActionHandle("/actions/scene_probe/in/stick_click", ref h.StickClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/stick_touch", ref h.StickTouch);
        vrInput.GetActionHandle("/actions/scene_probe/in/primary_click", ref h.PrimaryClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/primary_touch", ref h.PrimaryTouch);
        vrInput.GetActionHandle("/actions/scene_probe/in/secondary_click", ref h.SecondaryClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/secondary_touch", ref h.SecondaryTouch);
        vrInput.GetActionHandle("/actions/scene_probe/in/menu_click", ref h.MenuClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/system_click", ref h.SystemClick);
        vrInput.GetActionHandle("/actions/scene_probe/in/thumbrest_touch", ref h.ThumbRestTouch);
        vrInput.GetActionHandle("/actions/scene_probe/in/skeleton_left", ref h.SkeletonLeft);
        vrInput.GetActionHandle("/actions/scene_probe/in/skeleton_right", ref h.SkeletonRight);

        h.ActiveSets =
        [
            new VRActiveActionSet_t
            {
                ulActionSet = h.ActionSet,
                ulRestrictedToDevice = OpenVR.k_ulInvalidInputValueHandle,
                nPriority = 0,
            },
        ];

        return h;
    }

    private static bool ReadDigital(CVRInput vrInput, ulong actionHandle, ulong restrictToDevice)
    {
        if (actionHandle == OpenVR.k_ulInvalidActionHandle) return false;
        var data = default(InputDigitalActionData_t);
        EVRInputError err = vrInput.GetDigitalActionData(
            actionHandle,
            ref data,
            (uint)Marshal.SizeOf<InputDigitalActionData_t>(),
            restrictToDevice);
        return err == EVRInputError.None && data.bActive && data.bState;
    }

    private static (float X, float Y) ReadAnalog(CVRInput vrInput, ulong actionHandle, ulong restrictToDevice)
    {
        if (actionHandle == OpenVR.k_ulInvalidActionHandle) return (0f, 0f);
        var data = default(InputAnalogActionData_t);
        EVRInputError err = vrInput.GetAnalogActionData(
            actionHandle,
            ref data,
            (uint)Marshal.SizeOf<InputAnalogActionData_t>(),
            restrictToDevice);
        return err == EVRInputError.None && data.bActive ? (data.x, data.y) : (0f, 0f);
    }

    private static VRSkeletalSummaryData_t ReadSkeletonSummary(CVRInput vrInput, ulong skeletonActionHandle)
    {
        var summary = default(VRSkeletalSummaryData_t);
        if (skeletonActionHandle == OpenVR.k_ulInvalidActionHandle) return summary;
        if (vrInput.GetSkeletalSummaryData(skeletonActionHandle, EVRSummaryType.FromAnimation, ref summary) != EVRInputError.None)
        {
            vrInput.GetSkeletalSummaryData(skeletonActionHandle, EVRSummaryType.FromDevice, ref summary);
        }
        return summary;
    }

    private static SceneHandInputSample SampleHand(CVRInput vrInput, SceneInputHandles h, ulong sourceHandle, ulong skeletonHandle)
    {
        (float trigPull, _) = ReadAnalog(vrInput, h.TriggerPull, sourceHandle);
        (float gripPull, _) = ReadAnalog(vrInput, h.GripPull, sourceHandle);
        (float joyX, float joyY) = ReadAnalog(vrInput, h.StickXy, sourceHandle);
        VRSkeletalSummaryData_t skel = ReadSkeletonSummary(vrInput, skeletonHandle);

        return new SceneHandInputSample(
            TriggerPull: trigPull,
            TriggerClick: ReadDigital(vrInput, h.TriggerClick, sourceHandle),
            TriggerTouch: ReadDigital(vrInput, h.TriggerTouch, sourceHandle),
            GripPull: gripPull,
            GripClick: ReadDigital(vrInput, h.GripClick, sourceHandle),
            GripTouch: ReadDigital(vrInput, h.GripTouch, sourceHandle),
            JoystickX: joyX,
            JoystickY: joyY,
            JoystickClick: ReadDigital(vrInput, h.StickClick, sourceHandle),
            JoystickTouch: ReadDigital(vrInput, h.StickTouch, sourceHandle),
            PrimaryClick: ReadDigital(vrInput, h.PrimaryClick, sourceHandle),
            PrimaryTouch: ReadDigital(vrInput, h.PrimaryTouch, sourceHandle),
            SecondaryClick: ReadDigital(vrInput, h.SecondaryClick, sourceHandle),
            SecondaryTouch: ReadDigital(vrInput, h.SecondaryTouch, sourceHandle),
            MenuClick: ReadDigital(vrInput, h.MenuClick, sourceHandle),
            SystemClick: ReadDigital(vrInput, h.SystemClick, sourceHandle),
            ThumbRestTouch: ReadDigital(vrInput, h.ThumbRestTouch, sourceHandle),
            ThumbCurl: skel.flFingerCurl0,
            IndexCurl: skel.flFingerCurl1,
            MiddleCurl: skel.flFingerCurl2,
            RingCurl: skel.flFingerCurl3,
            PinkyCurl: skel.flFingerCurl4);
    }

    private void PumpSceneInputProbe(SceneInputHandles handles)
    {
        if (_inputProbe is null) return;
        CVRInput? vrInput = OpenVR.Input;
        if (vrInput is null) return;

        EVRInputError err = vrInput.UpdateActionState(
            handles.ActiveSets,
            (uint)Marshal.SizeOf<VRActiveActionSet_t>());
        if (err != EVRInputError.None)
        {
            return;
        }

        SceneHandInputSample left = SampleHand(vrInput, handles, handles.LeftSource, handles.SkeletonLeft);
        SceneHandInputSample right = SampleHand(vrInput, handles, handles.RightSource, handles.SkeletonRight);
        _inputProbe.RecordSample(in left, in right, MonocleSharedMemory.GetMonotonicMicroseconds());
    }

    private void PumpLoop()
    {
        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        ID3D11Texture2D? backdrop = null;
        ID3D11RenderTargetView? rtv = null;
        string? tempManifestDir = null;
        SceneInputHandles? inputHandles = null;

        try
        {
            FeatureLevel[] featureLevels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
            D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                featureLevels,
                out device,
                out _,
                out context).CheckError();

            backdrop = device!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_width,
                Height = (uint)_height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.R8G8B8A8_UNorm_SRgb,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.None,
            });

            rtv = device.CreateRenderTargetView(backdrop);
            context!.ClearRenderTargetView(rtv, new Color4(0x14 / 255f, 0x1A / 255f, 0x22 / 255f, 1.0f));
            context.Flush();

            if (_inputProbe is not null)
            {
                inputHandles = TryInitializeSceneInputProbe(out tempManifestDir);
                _inputProbe.SetActive(inputHandles is not null);
            }

            var texture = new Texture_t
            {
                handle = backdrop.NativePointer,
                eType = ETextureType.DirectX,
                eColorSpace = EColorSpace.Auto,
            };
            var bounds = new VRTextureBounds_t
            {
                uMin = 0f,
                vMin = 0f,
                uMax = 1f,
                vMax = 1f,
            };

            long lastFrameTicks = Stopwatch.GetTimestamp();

            while (_running)
            {
                CVRCompositor? compositor = _compositorAccessor();
                if (compositor is null)
                {
                    Thread.Sleep(50);
                    continue;
                }

                EVRCompositorError waitErr;
                try
                {
                    waitErr = compositor.WaitGetPoses(_renderPoses, _gamePoses);
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                    continue;
                }

                if (!_running) break;

                long nowTicks = Stopwatch.GetTimestamp();
                double frameIntervalMs = (nowTicks - lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
                lastFrameTicks = nowTicks;

                bool shouldDropFrame = false;
                if (_perfSimulator is not null)
                {
                    _perfSimulator.ExecuteD3D11Frame(device!, context!, frameIntervalMs, _targetHz, out shouldDropFrame);
                }

                if (inputHandles is not null)
                {
                    try
                    {
                        PumpSceneInputProbe(inputHandles);
                    }
                    catch
                    {
                        // Non-fatal: continue scene pumping even if an individual input frame query fails.
                    }
                }

                if (waitErr == EVRCompositorError.None && compositor.CanRenderScene())
                {
                    if (!shouldDropFrame)
                    {
                        try
                        {
                            compositor.Submit(EVREye.Eye_Left, ref texture, ref bounds, EVRSubmitFlags.Submit_Default);
                            compositor.Submit(EVREye.Eye_Right, ref texture, ref bounds, EVRSubmitFlags.Submit_Default);
                        }
                        catch
                        {
                            if (!_running) break;
                            Thread.Sleep(25);
                        }
                    }
                }
                else
                {
                    Thread.Sleep(16);
                }
            }
        }
        catch
        {
            // Ignore D3D11 or OpenVR teardown exceptions during headless exit.
        }
        finally
        {
            _inputProbe?.SetActive(false);
            if (!string.IsNullOrEmpty(tempManifestDir))
            {
                try { Directory.Delete(tempManifestDir, recursive: true); } catch { }
            }
            rtv?.Dispose();
            backdrop?.Dispose();
            context?.Dispose();
            device?.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try
        {
            _thread?.Join(600);
        }
        catch
        {
            // Best-effort shutdown join.
        }
        _thread = null;
    }
}
