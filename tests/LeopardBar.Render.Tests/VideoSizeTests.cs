using System.Runtime.InteropServices;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

/// <summary>The renderer asks the decoder for the size a video covers on the canvas, not the size in the file.</summary>
public class VideoSizeTests
{
    /// <summary>A video that hands out solid frames at whatever size was last requested.</summary>
    private sealed class FakeVideo : IVideoFrames
    {
        public FakeVideo(int nativeWidth, int nativeHeight)
        {
            NativeWidth = Width = nativeWidth;
            NativeHeight = Height = nativeHeight;
        }

        public List<(int Width, int Height)> Requests { get; } = [];

        public int Width { get; private set; }

        public int Height { get; private set; }

        public int NativeWidth { get; }

        public int NativeHeight { get; }

        public long Version => 1;

        public void RequestSize(int width, int height)
        {
            Requests.Add((width, height));
            (Width, Height) = width > 0 ? (width, height) : (NativeWidth, NativeHeight);
        }

        public bool UseLatest(VideoFrameAction draw)
        {
            byte[] pixels = new byte[Width * Height * 4];
            pixels.AsSpan().Fill(0xFF);
            GCHandle pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                draw(pin.AddrOfPinnedObject(), Width, Height, Width * 4);
            }
            finally
            {
                pin.Free();
            }

            return true;
        }

        public void Dispose()
        {
        }
    }

    private static FakeVideo Draw(LbTheme theme, FakeVideo video)
    {
        using var bitmap = new SKBitmap(theme.Width, theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath(), _ => video);
        renderer.Draw(canvas, new AppState(), DateTimeOffset.UnixEpoch);
        return video;
    }

    [Fact]
    public void Background_WiderThanThePanel_IsRequestedAtTheDrawnSize()
    {
        // Theme Xp8G: a 2520x1080 video, crop 56.189 % tall from 30.36 %: drawn 1920 wide, 1920 * 1080 / 2520 = 822.9 tall.
        var theme = new LbTheme
        {
            Width = 1920,
            Height = 462,
            Background = new ThemeBackground { Media = "bg.mp4", Crop = new ThemeCrop { Y = 30.356655f, Height = 56.189f } },
        };

        FakeVideo video = Draw(theme, new FakeVideo(2520, 1080));

        Assert.Equal((1920, 823), video.Requests[^1]);
    }

    [Fact]
    public void Background_FourAndAHalfK_IsRequestedAtPanelSize()
    {
        // Theme BkuN: 4488x1080 shown 1920 wide is 462.03 tall.
        var theme = new LbTheme
        {
            Width = 1920,
            Height = 462,
            Background = new ThemeBackground { Media = "bg.mp4", Crop = new ThemeCrop { Height = 99.5797f } },
        };

        FakeVideo video = Draw(theme, new FakeVideo(4488, 1080));

        Assert.Equal((1920, 462), video.Requests[^1]);
    }

    [Fact]
    public void VideoLayer_IsRequestedAtItsCoverSize_IncludingScale()
    {
        // A 400x100 box scaled 0.5 shows 200x50 pixels; a 16:9 video covering that is 200x112.5 (rounded to even: 112).
        var layer = new ThemeLayer { Id = "v", Type = LayerType.Video, Media = "clip.mp4", X = 0, Y = 0, Width = 400, Height = 100, ScaleX = 0.5f, ScaleY = 0.5f };
        var theme = new LbTheme { Width = 1920, Height = 462, Layers = [layer] };

        FakeVideo video = Draw(theme, new FakeVideo(1920, 1080));

        Assert.Equal((200, 112), video.Requests[^1]);
    }

    [Fact]
    public void SameFileTwice_StaysAtNativeSize()
    {
        var a = new ThemeLayer { Id = "a", Type = LayerType.Video, Media = "clip.mp4", Width = 400, Height = 100 };
        var b = new ThemeLayer { Id = "b", Type = LayerType.Video, Media = "clip.mp4", X = 500, Width = 100, Height = 50 };
        var theme = new LbTheme { Width = 1920, Height = 462, Layers = [a, b] };

        FakeVideo video = Draw(theme, new FakeVideo(1920, 1080));

        Assert.All(video.Requests, r => Assert.Equal((0, 0), r));
    }
}
