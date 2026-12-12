#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.GStreamer;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// Textures shared between an OpenGL ES context of the test's own and the pipeline, in both directions. The context is a
/// surfaceless EGL one, so no window system is needed; which renderer draws is Mesa's choice.
/// </summary>
[SupportedOSPlatform("linux")]
public unsafe partial class GStreamerGlTests
{
    private const int Width = 64;
    private const int Height = 48;
    private const string GlCaps = "video/x-raw(memory:GLMemory),format=RGBA,width=64,height=48,framerate=30/1,texture-target=2D";
    private static readonly (byte, byte, byte, byte) Green = (10, 200, 30, 255);

    [GStreamerOnlyFact]
    public void AFrameOfThePipelineIsATextureInTheApplicationsContext()
    {
        using var egl = new Egl();
        using var gl = GStreamerGlContext.FromCurrentEgl(egl.Display);
        using var pipeline = GStreamerPipeline.Parse(
            "videotestsrc num-buffers=1 pattern=red ! video/x-raw,format=RGBA,width=64,height=48 ! glupload " +
            "! appsink name=sink caps=video/x-raw(memory:GLMemory),format=RGBA sync=false");
        pipeline.UseGl(gl);
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        var seen = default((int, int, TimeSpan?, (byte, byte, byte, byte)));
        sink.TryPullGlTexture(gl, TimeSpan.FromSeconds(5), t => seen = (t.Width, t.Height, t.Timestamp, egl.FirstPixel(t.Id)))
            .Should().BeTrue();

        seen.Should().Be((Width, Height, TimeSpan.Zero, ((byte)255, (byte)0, (byte)0, (byte)255)));
        sink.TryPullGlTexture(gl, TimeSpan.FromSeconds(5), _ => { }).Should().BeFalse("the stream has ended");
    }

    [GStreamerOnlyFact]
    public void ATextureOfTheApplicationIsReadByThePipelineAndGivenBack()
    {
        using var egl = new Egl();
        using var gl = GStreamerGlContext.FromCurrentEgl(egl.Display);
        var texture = egl.Texture(Width, Height, Green);
        var released = 0;
        using var pipeline = GStreamerPipeline.Parse(
            $"appsrc name=src caps={GlCaps} ! gldownload ! video/x-raw,format=RGBA ! appsink name=sink sync=false");
        pipeline.UseGl(gl);
        var source = pipeline.GetSource("src");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        source.PushGlTexture(gl, texture, TimeSpan.Zero, released: () => Interlocked.Increment(ref released)).Should().BeTrue();
        source.EndOfStream();

        var seen = default((byte, byte, byte, byte));
        sink.TryPullData(TimeSpan.FromSeconds(5), (in GStreamerData d) => seen = (d.Bytes[0], d.Bytes[1], d.Bytes[2], d.Bytes[3]))
            .Should().BeTrue();
        seen.Should().Be(Green);

        pipeline.Stop();
        SpinWait.SpinUntil(() => Volatile.Read(ref released) == 1, TimeSpan.FromSeconds(3))
            .Should().BeTrue("the texture is given back once nothing uses it");
    }

    [GStreamerOnlyFact]
    public void TheSameTextureComesOutThatWentIn()
    {
        using var egl = new Egl();
        using var gl = GStreamerGlContext.FromCurrentEgl(egl.Display);
        var texture = egl.Texture(Width, Height, Green);
        using var pipeline = GStreamerPipeline.Parse($"appsrc name=src caps={GlCaps} ! queue ! appsink name=sink sync=false");
        pipeline.UseGl(gl);
        var source = pipeline.GetSource("src");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        source.PushGlTexture(gl, texture, TimeSpan.FromSeconds(1)).Should().BeTrue();

        uint seen = 0;
        sink.TryPullGlTexture(gl, TimeSpan.FromSeconds(5), t => seen = t.Id).Should().BeTrue();
        seen.Should().Be(texture, "nothing was copied on the way");
    }

    [GStreamerOnlyFact]
    public void WhatIsNoGlMemoryIsRefused()
    {
        using var egl = new Egl();
        using var gl = GStreamerGlContext.FromCurrentEgl(egl.Display);
        using var pipeline = GStreamerPipeline.Parse(
            "appsrc name=src caps=video/x-raw,format=RGBA,width=64,height=48,framerate=30/1 ! appsink name=sink sync=false");
        var source = pipeline.GetSource("src");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        var push = () => source.PushGlTexture(gl, 1, TimeSpan.Zero);
        push.Should().Throw<InvalidOperationException>().WithMessage("*GLMemory*");

        source.PushNoCopy((nint)1, 1, TimeSpan.Zero);
        var pull = () => sink.TryPullGlTexture(gl, TimeSpan.FromSeconds(5), _ => { });
        pull.Should().Throw<InvalidOperationException>().WithMessage("*GLMemory*");
    }

    [GStreamerOnlyFact]
    public void WithoutACurrentContextThereIsNothingToShare()
    {
        using var egl = new Egl();
        egl.Release();

        var share = () => GStreamerGlContext.FromCurrentEgl(egl.Display);

        share.Should().Throw<MediaToolkitNet.Abstractions.MediaToolkitNetException>().WithMessage("*current*");
    }

    // A surfaceless OpenGL ES 2 context, current on the thread that made it.
    private sealed partial class Egl : IDisposable
    {
        private const uint Surfaceless = 0x31DD;
        private const uint OpenGlEs = 0x30A0;
        private const uint Texture2D = 0x0DE1;
        private const uint Rgba = 0x1908;
        private const uint UnsignedByte = 0x1401;
        private const uint Framebuffer = 0x8D40;
        private const uint ColorAttachment = 0x8CE0;
        private readonly nint _context;

        public Egl()
        {
            Display = GetPlatformDisplay(Surfaceless, 0, null);
            Initialize(Display, null, null).Should().Be(1u);
            BindApi(OpenGlEs).Should().Be(1u);
            var wanted = stackalloc int[] { 0x3040, 4, 0x3033, 0, 0x3038 };
            nint config;
            int count;
            ChooseConfig(Display, wanted, &config, 1, &count).Should().Be(1u);
            var version = stackalloc int[] { 0x3098, 2, 0x3038 };
            _context = CreateContext(Display, config, 0, version);
            MakeCurrent(Display, 0, 0, _context).Should().Be(1u);
        }

        public nint Display { get; }

        public void Release() => MakeCurrent(Display, 0, 0, 0);

        public uint Texture(int width, int height, (byte R, byte G, byte B, byte A) colour)
        {
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = colour;
            }

            uint texture;
            GenTextures(1, &texture);
            BindTexture(Texture2D, texture);
            fixed (byte* p = pixels)
            {
                TexImage2D(Texture2D, 0, (int)Rgba, width, height, 0, Rgba, UnsignedByte, p);
            }

            Finish();
            return texture;
        }

        public (byte, byte, byte, byte) FirstPixel(uint texture)
        {
            uint framebuffer;
            GenFramebuffers(1, &framebuffer);
            BindFramebuffer(Framebuffer, framebuffer);
            FramebufferTexture2D(Framebuffer, ColorAttachment, Texture2D, texture, 0);
            var pixel = stackalloc byte[4];
            ReadPixels(0, 0, 1, 1, Rgba, UnsignedByte, pixel);
            BindFramebuffer(Framebuffer, 0);
            DeleteFramebuffers(1, &framebuffer);
            return (pixel[0], pixel[1], pixel[2], pixel[3]);
        }

        public void Dispose()
        {
            Release();
            DestroyContext(Display, _context);
        }

        [LibraryImport("libEGL.so.1", EntryPoint = "eglGetPlatformDisplay")]
        private static partial nint GetPlatformDisplay(uint platform, nint native, nint* attributes);

        [LibraryImport("libEGL.so.1", EntryPoint = "eglInitialize")]
        private static partial uint Initialize(nint display, int* major, int* minor);

        [LibraryImport("libEGL.so.1", EntryPoint = "eglBindAPI")]
        private static partial uint BindApi(uint api);

        [LibraryImport("libEGL.so.1", EntryPoint = "eglChooseConfig")]
        private static partial uint ChooseConfig(nint display, int* wanted, nint* configs, int size, int* count);

        [LibraryImport("libEGL.so.1", EntryPoint = "eglCreateContext")]
        private static partial nint CreateContext(nint display, nint config, nint share, int* attributes);

        [LibraryImport("libEGL.so.1", EntryPoint = "eglMakeCurrent")]
        private static partial uint MakeCurrent(nint display, nint draw, nint read, nint context);

        [LibraryImport("libEGL.so.1", EntryPoint = "eglDestroyContext")]
        private static partial uint DestroyContext(nint display, nint context);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glGenTextures")]
        private static partial void GenTextures(int count, uint* textures);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glBindTexture")]
        private static partial void BindTexture(uint target, uint texture);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glTexImage2D")]
        private static partial void TexImage2D(
            uint target, int level, int internalFormat, int width, int height, int border, uint format, uint type, byte* pixels);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glFinish")]
        private static partial void Finish();

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glGenFramebuffers")]
        private static partial void GenFramebuffers(int count, uint* framebuffers);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glBindFramebuffer")]
        private static partial void BindFramebuffer(uint target, uint framebuffer);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glFramebufferTexture2D")]
        private static partial void FramebufferTexture2D(uint target, uint attachment, uint textureTarget, uint texture, int level);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glReadPixels")]
        private static partial void ReadPixels(int x, int y, int width, int height, uint format, uint type, byte* pixels);

        [LibraryImport("libGLESv2.so.2", EntryPoint = "glDeleteFramebuffers")]
        private static partial void DeleteFramebuffers(int count, uint* framebuffers);
    }
}
