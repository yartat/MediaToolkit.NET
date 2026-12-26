#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>One synchronous Media Foundation transform with one input and one output, in memory.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class MfTransform : IDisposable
{
    // mftransform.h: MFT_MESSAGE_TYPE and MFT_OUTPUT_STREAM_INFO_FLAGS.
    private const int MessageFlush = 0;
    private const int MessageDrain = 1;
    private const int MessageBeginStreaming = 0x10000000;
    private const int MessageStartOfStream = 0x10000003;
    private const int MessageEndOfStream = 0x10000002;
    private const uint ProvidesSamples = 0x100;
    private const int NeedMoreInput = unchecked((int)0xC00D6D72);

    private readonly ComRef<IMFTransform> _transform;
    private OutputStreamInfo _output;

    /// <summary>Creates the transform of a class and leaves it ready for input.</summary>
    /// <param name="clsid">The class of the transform.</param>
    /// <param name="inputType">The input media type; the caller keeps its reference.</param>
    /// <param name="outputType">The output media type; the caller keeps its reference.</param>
    /// <param name="what">The conversion, named in the message when the transform refuses it.</param>
    public MfTransform(in Guid clsid, void* inputType, void* outputType, string what)
    {
        using (var created = Ole32.CreateInstance(clsid, typeof(IMFTransform).GUID))
        {
            _transform = ComRef<IMFTransform>.Borrow(created.Pointer);
        }

        try
        {
            Check(_transform.Value.SetInputType(0, inputType, 0), $"the transform refuses the input of {what}");
            Check(_transform.Value.SetOutputType(0, outputType, 0), $"the transform refuses the output of {what}");

            OutputStreamInfo info;
            Check(_transform.Value.GetOutputStreamInfo(0, &info), "IMFTransform::GetOutputStreamInfo");
            _output = info;

            Message(MessageBeginStreaming);
            Message(MessageStartOfStream);
        }
        catch
        {
            _transform.Dispose();
            throw;
        }
    }

    /// <summary>Throws <see cref="MediaToolkitNetException"/> when a call failed.</summary>
    public static void Check(int hr, string what)
    {
        if (HResult.Failed(hr))
        {
            throw new MediaToolkitNetException("windows", what, (uint)hr);
        }
    }

    /// <summary>Hands a sample to the transform, which takes its own reference.</summary>
    public void Push(void* sample) => Check(_transform.Value.ProcessInput(0, sample, 0), "IMFTransform::ProcessInput");

    /// <summary>
    /// The next output sample, which the caller releases; false when the transform needs more input first.
    /// </summary>
    /// <param name="bytes">The room to give a sample made here; the transform's own minimum when that is larger.</param>
    /// <param name="sample">The sample produced.</param>
    public bool TryPull(int bytes, out void* sample)
    {
        var buffer = default(OutputDataBuffer);
        if ((_output.Flags & ProvidesSamples) == 0)
        {
            buffer.Sample = CreateSample(Math.Max(bytes, (int)_output.Size));
        }

        uint status;
        var hr = _transform.Value.ProcessOutput(0, 1, &buffer, &status);
        if (buffer.Events is not null)
        {
            Com.Release(buffer.Events);
        }

        if (HResult.Succeeded(hr))
        {
            sample = buffer.Sample;
            return sample is not null;
        }

        if (buffer.Sample is not null)
        {
            Com.Release(buffer.Sample);
        }

        sample = null;
        if (hr != NeedMoreInput)
        {
            Check(hr, "IMFTransform::ProcessOutput");
        }

        return false;
    }

    /// <summary>Tells the transform to hand out what it holds; pull until there is no more, then <see cref="Restart"/>.</summary>
    public void Drain()
    {
        Message(MessageEndOfStream);
        Message(MessageDrain);
    }

    /// <summary>Drops whatever is held and starts a new stream.</summary>
    public void Restart()
    {
        Message(MessageFlush);
        Message(MessageStartOfStream);
    }

    /// <inheritdoc />
    public void Dispose() => _transform.Dispose();

    /// <summary>An empty sample with one memory buffer of a size; the caller releases it.</summary>
    public static void* CreateSample(int bytes)
    {
        void* memory;
        Check(MfApi.MFCreateMemoryBuffer((uint)bytes, &memory), "MFCreateMemoryBuffer");
        try
        {
            void* sample;
            Check(MfApi.MFCreateSample(&sample), "MFCreateSample");
            var hr = Mf.AddBuffer(sample, memory);
            if (HResult.Failed(hr))
            {
                Com.Release(sample);
                Check(hr, "IMFSample::AddBuffer");
            }

            return sample;
        }
        finally
        {
            Com.Release(memory);
        }
    }

    private void Message(int message) =>
        Check(_transform.Value.ProcessMessage(message, 0), $"IMFTransform::ProcessMessage(0x{message:X})");

    /// <summary>Mirrors <c>MFT_OUTPUT_STREAM_INFO</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct OutputStreamInfo
    {
        public uint Flags;
        public uint Size;
        public uint Alignment;
    }

    /// <summary>Mirrors <c>MFT_OUTPUT_DATA_BUFFER</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct OutputDataBuffer
    {
        public uint StreamId;
        public void* Sample;
        public uint Status;
        public void* Events;
    }
}
