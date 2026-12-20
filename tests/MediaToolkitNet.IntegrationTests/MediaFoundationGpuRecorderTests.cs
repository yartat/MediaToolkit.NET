#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// A Media Foundation recorder on a Direct3D 11 device. The encoder is the hardware one of the device's adapter, so the
/// tests run only with <c>MEDIATOOLKITNET_GPU_TESTS=1</c>, one run at a time.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("Gpu")]
public class MediaFoundationGpuRecorderTests
{
    private const int Width = 640;
    private const int Height = 360;

    private static readonly Rational Rate = new(25, 1);
    private static readonly VideoFormat Nv12 = new(Width, Height, PixelFormat.Nv12, Rate);

    [GraphicsCardFact]
    public unsafe void ADeviceRecorderEncodesWithItsAdaptersEncoder()
    {
        using var media = new TestMedia();
        var path = media.PathTo("device.mp4");
        using var device = new GpuDevice();
        var picture = new byte[Width * Height * 3 / 2];
        using (var recorder = new MediaFoundationRecorder(device, path))
        {
            var stream = recorder.AddVideoStream(new VideoEncodingSettings(Nv12, MediaCodec.H264));
            recorder.VideoEncoder.Should().NotBeNull();
            MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, MediaCodec.H264)
                .Single(e => e.Name == recorder.VideoEncoder).IsHardware.Should().BeTrue();
            recorder.Start();
            fixed (byte* p = picture)
            {
                for (var i = 0; i < 50; i++)
                {
                    recorder.WriteVideo(stream, new VideoFrame(Nv12, TimeSpan.Zero, p, Width));
                }
            }

            recorder.Stop();
        }

        FfmpegProgram.Count(path, string.Empty).Should().Be(50);
    }

    [NvidiaFact]
    public void AnAdapterWithoutAUsableEncoderIsRefused()
    {
        using var media = new TestMedia();
        using var device = new GpuDevice(GpuDevice.GetAdapters().First(a => a.VendorId == NvidiaFactAttribute.Vendor));
        using var recorder = new MediaFoundationRecorder(device, media.PathTo("nvidia.mp4"));

        var act = () => recorder.AddVideoStream(new VideoEncodingSettings(Nv12, MediaCodec.H264));

        // NVIDIA's transform does not activate on this machine; where it does, this test has nothing to say.
        act.Should().Throw<MediaToolkitNetException>().WithMessage($"*{device.Adapter.Name}*");
    }

    [NvidiaFact]
    public void AnEncoderOfAnotherAdapterIsRefused()
    {
        using var media = new TestMedia();
        using var device = new GpuDevice();
        using var recorder = new MediaFoundationRecorder(device, media.PathTo("other.mp4"));
        var other = MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, MediaCodec.H264)
            .First(e => e.Name.Contains("NVIDIA", StringComparison.Ordinal)).Name;

        var act = () => recorder.AddVideoStream(new VideoEncodingSettings(Nv12, MediaCodec.H264) { EncoderName = other });

        act.Should().Throw<ArgumentException>().WithMessage($"*{device.Adapter.Name}*");
    }

    [GraphicsCardTheory]
    [InlineData(MediaCodec.H264, PixelFormat.Nv12)]
    [InlineData(MediaCodec.Hevc, PixelFormat.Nv12)]
    [InlineData(MediaCodec.H264, PixelFormat.Bgra32)]
    public void TextureFramesAreRecorded(MediaCodec codec, PixelFormat format)
    {
        using var media = new TestMedia();
        var path = media.PathTo("texture.mp4");
        using var device = new GpuDevice();
        using (var recorder = new MediaFoundationRecorder(device, path))
        {
            Record(recorder, device, new VideoEncodingSettings(Nv12 with { PixelFormat = format }, codec), 50);
        }

        FfmpegProgram.Count(path, string.Empty).Should().Be(50);
        var raw = media.PathTo("frame.raw");
        FfmpegProgram.Run($"-i \"{path}\" -frames:v 1 -f rawvideo -pix_fmt bgr24 \"{raw}\"");
        var picture = File.ReadAllBytes(raw);
        picture.Length.Should().Be(Width * Height * 3);
        foreach (var (channel, value) in new[] { (0, 30), (1, 100), (2, 200) })
        {
            picture.Where((_, i) => i % 3 == channel).Average(b => (double)b).Should().BeApproximately(value, 4);
        }
    }

    [GraphicsCardFact]
    public void TheKeyFrameIntervalIsHonouredWithTextures()
    {
        using var media = new TestMedia();
        var path = media.PathTo("keys.mp4");
        using var device = new GpuDevice();
        using (var recorder = new MediaFoundationRecorder(device, path))
        {
            Record(recorder, device, new VideoEncodingSettings(Nv12, MediaCodec.H264, 1_000_000, 10), 100);
        }

        FfmpegProgram.Count(path, "-skip_frame nokey").Should().BeInRange(9, 11);
    }

    [GraphicsCardFact]
    public void AFrameOfAnotherDeviceSizeOrFormatIsRefused()
    {
        using var media = new TestMedia();
        using var device = new GpuDevice();
        using var other = new GpuDevice();
        using var recorder = new MediaFoundationRecorder(device, media.PathTo("refused.mp4"));
        var stream = recorder.AddVideoStream(new VideoEncodingSettings(Nv12, MediaCodec.H264));
        recorder.Start();

        Action Write(GpuDevice on, VideoFormat format) => () => Textures(on, format, 1, (in GpuFrame f) => recorder.WriteVideo(stream, f));

        Write(other, Nv12).Should().Throw<ArgumentException>().WithMessage("*device*");
        Write(device, Nv12 with { Width = 320 }).Should().Throw<ArgumentException>().WithMessage("*320x360*640x360*");
        Write(device, Nv12 with { PixelFormat = PixelFormat.Bgra32 }).Should().Throw<ArgumentException>().WithMessage("*Bgra32*Nv12*");
    }

    [GraphicsCardFact]
    public void ARecorderWithoutADeviceRefusesTextures()
    {
        using var media = new TestMedia();
        using var device = new GpuDevice();
        using var recorder = new MediaFoundationRecorder(media.PathTo("memory.mp4"));
        var stream = recorder.AddVideoStream(new VideoEncodingSettings(Nv12, MediaCodec.H264));
        recorder.Start();

        var act = () => Textures(device, Nv12, 1, (in GpuFrame f) => recorder.WriteVideo(stream, f));

        act.Should().Throw<InvalidOperationException>().WithMessage("*GpuDevice*");
    }

    [GraphicsCardFact]
    public void ADisposedDeviceIsReported()
    {
        using var media = new TestMedia();
        var device = new GpuDevice();
        using var recorder = new MediaFoundationRecorder(device, media.PathTo("disposed.mp4"));
        var stream = recorder.AddVideoStream(new VideoEncodingSettings(Nv12, MediaCodec.H264));
        recorder.Start();

        var act = () => Textures(device, Nv12, 1, (in GpuFrame f) =>
        {
            device.Dispose();
            recorder.WriteVideo(stream, f);
        });

        act.Should().Throw<ObjectDisposedException>();
    }

    [GraphicsCardFact]
    public void AFragmentedDeviceRecordingHasFragments()
    {
        using var media = new TestMedia();
        var path = media.PathTo("fragmented.mp4");
        using var device = new GpuDevice();
        using (var recorder = new MediaFoundationRecorder(device, path, fragmented: true))
        {
            Record(recorder, device, new VideoEncodingSettings(Nv12, MediaCodec.H264), 50);
        }

        File.ReadAllBytes(path).AsSpan().IndexOf("moof"u8).Should().BePositive();
    }

    private static void Record(MediaFoundationRecorder recorder, GpuDevice device, VideoEncodingSettings settings, int frames)
    {
        var stream = recorder.AddVideoStream(settings);
        recorder.Start();
        Textures(device, settings.Format, frames, (in GpuFrame f) => recorder.WriteVideo(stream, f));
        recorder.Stop();
    }

    // An orange picture (R200 G100 B30) converted on the card into texture frames of the format.
    private static unsafe void Textures(GpuDevice device, VideoFormat format, int frames, GpuFrameHandler handler)
    {
        var source = new VideoFormat(format.Width, format.Height, PixelFormat.Bgra32, format.FrameRate);
        var pixels = new byte[source.Width * source.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (30, 100, 200, 255);
        }

        using var converter = new D3D11VideoConverter(device, source, format);
        fixed (byte* p = pixels)
        {
            for (var i = 0; i < frames; i++)
            {
                converter.Convert(new VideoFrame(source, TimeSpan.Zero, p, source.Width * 4), handler);
            }
        }
    }
}
