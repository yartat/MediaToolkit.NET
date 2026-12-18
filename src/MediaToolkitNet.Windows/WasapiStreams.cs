#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>Opening a client for exclusive and for low-latency shared mode, for capture and render alike.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WasapiStreams
{
    // AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED.
    private const int BufferSizeNotAligned = unchecked((int)0x88890019);

    /// <summary>WAVEFORMATEXTENSIBLE; most drivers take only this form in exclusive mode.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct Extensible
    {
        public WaveFormatEx Format;
        public ushort ValidBitsPerSample;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    /// <summary>
    /// Opens the device alone, event driven: the buffer and the period are the same, and each event hands over one whole
    /// buffer. A <paramref name="duration"/> shorter than the device's minimum becomes the minimum. Returns the buffer's frames.
    /// </summary>
    public static uint InitializeExclusive(
        IMMDevice device, ref ComRef<IAudioClient> client, AudioFormat format, TimeSpan duration, nint ready, WasapiStreamOptions options = default)
    {
        MediaToolkitNetException Refused() => new(
            WasapiDeviceEnumerator.BackendName,
            $"the device does not take {format.SampleRate} Hz, {format.Channels} channels, {format.SampleFormat} in exclusive mode",
            Wasapi.UnsupportedFormat);

        if (!TryExclusiveFormat(client.Value, format, out var wave))
        {
            throw Refused();
        }

        HResult.ThrowIfFailed(Wasapi.GetDevicePeriod(client.Value, out _, out var minimum), "IAudioClient::GetDevicePeriod");
        var period = Math.Max(duration.Ticks, minimum);
        var hr = Wasapi.Initialize(client.Value, AudioShareMode.Exclusive, Wasapi.StreamFlagsEventCallback, period, period, &wave.Format);

        if (hr == BufferSizeNotAligned)
        {
            // The documented way: ask what size the driver rounds to, and start over with a new client and that duration.
            HResult.ThrowIfFailed(Wasapi.GetBufferSize(client.Value, out var aligned), "IAudioClient::GetBufferSize");
            period = (long)Math.Round(10_000_000d * aligned / format.SampleRate);
            client.Dispose();
            HResult.ThrowIfFailed(Wasapi.Activate(device, out client), "IMMDevice::Activate(IAudioClient)");
            SetOptions(client.Value, options);
            hr = Wasapi.Initialize(client.Value, AudioShareMode.Exclusive, Wasapi.StreamFlagsEventCallback, period, period, &wave.Format);
        }

        // A driver may answer yes to IsFormatSupported and still refuse here.
        if (hr == Wasapi.UnsupportedFormat)
        {
            throw Refused();
        }

        HResult.ThrowIfFailed(hr, "IAudioClient::Initialize in exclusive mode (another stream may hold the device, or its settings forbid it)");
        HResult.ThrowIfFailed(client.Value.SetEventHandle(ready), "IAudioClient::SetEventHandle");
        HResult.ThrowIfFailed(Wasapi.GetBufferSize(client.Value, out var frames), "IAudioClient::GetBufferSize");
        return frames;
    }

    /// <summary>
    /// Opens a shared stream with a period of IAudioClient3's, in the mix format. The period is the one nearest to
    /// <paramref name="duration"/> that the engine offers, and the shortest for zero. Returns the period's frames.
    /// </summary>
    public static uint InitializeLowLatency(IAudioClient client, WaveFormatEx* mix, TimeSpan duration, nint ready)
    {
        var client3 = AsClient3(client);
        var periods = Periods(client3, mix);

        var wanted = duration <= TimeSpan.Zero ? periods.Minimum : (uint)Math.Round(duration.TotalSeconds * mix->SamplesPerSec);
        var step = periods.Fundamental;
        var period = Math.Clamp((wanted + (step / 2)) / step * step, periods.Minimum, periods.Maximum);

        HResult.ThrowIfFailed(
            client3.InitializeSharedAudioStream(Wasapi.StreamFlagsEventCallback, period, mix, null),
            "IAudioClient3::InitializeSharedAudioStream");
        HResult.ThrowIfFailed(client.SetEventHandle(ready), "IAudioClient::SetEventHandle");
        return period;
    }

    /// <summary>The periods IAudioClient3 offers for <paramref name="mix"/>, in frames.</summary>
    public static AudioEnginePeriods EnginePeriods(IAudioClient client, WaveFormatEx* mix) => Periods(AsClient3(client), mix);

    // The same object under another interface: a cast asks Windows for it, and the wrapper keeps hold of the answer until it is
    // disposed with the client.
    private static IAudioClient3 AsClient3(IAudioClient client) =>
        client as IAudioClient3 ?? throw new NotSupportedException("IAudioClient3 needs Windows 10");

    private static AudioEnginePeriods Periods(IAudioClient3 client3, WaveFormatEx* mix)
    {
        uint usual, step, shortest, longest;
        HResult.ThrowIfFailed(
            client3.GetSharedModeEnginePeriod(mix, &usual, &step, &shortest, &longest), "IAudioClient3::GetSharedModeEnginePeriod");
        return new AudioEnginePeriods(usual, step, shortest, longest);
    }

    // AudioClientProperties is cbSize, bIsOffload, eCategory, Options.
    private const int StreamOptionsRaw = 1;

    /// <summary>Tells Windows what the stream is for. It must come before <c>Initialize</c>; the defaults send nothing.</summary>
    public static void SetOptions(IAudioClient client, WasapiStreamOptions options)
    {
        if (options.Category == AudioStreamCategory.Other && !options.Raw)
        {
            return;
        }

        var client2 = client as IAudioClient2 ?? throw new NotSupportedException("IAudioClient2 needs Windows 8.1");

        var properties = stackalloc int[4];
        properties[0] = 16;
        properties[1] = 0;
        properties[2] = (int)options.Category;
        properties[3] = options.Raw ? StreamOptionsRaw : 0;
        HResult.ThrowIfFailed(
            client2.SetClientProperties(properties),
            $"IAudioClient2::SetClientProperties (category {options.Category}, raw {options.Raw})");
    }

    /// <summary>Opts the session of an initialised client out of ducking, when <paramref name="options"/> ask for it.</summary>
    public static void OptOutOfDucking(IAudioClient client, WasapiStreamOptions options)
    {
        if (!options.DisableDucking)
        {
            return;
        }

        HResult.ThrowIfFailed(Wasapi.GetService<IAudioSessionControl>(client, out var control), "IAudioClient::GetService(IAudioSessionControl)");
        using (control)
        {
            using var control2 = control.As<IAudioSessionControl2>();
            HResult.ThrowIfFailed(control2.Value.SetDuckingPreference(1), "IAudioSessionControl2::SetDuckingPreference");
        }
    }

    /// <summary>The IAudioClock of an initialised client.</summary>
    public static ComRef<IAudioClock> OpenClock(IAudioClient client)
    {
        HResult.ThrowIfFailed(Wasapi.GetService<IAudioClock>(client, out var clock), "IAudioClient::GetService(IAudioClock)");
        return clock;
    }

    /// <summary>How many sample frames the device has played since the stream was started or reset.</summary>
    public static ulong PlayedFrames(IAudioClock clock, int sampleRate)
    {
        ulong frequency, position;
        HResult.ThrowIfFailed(clock.GetFrequency(&frequency), "IAudioClock::GetFrequency");
        HResult.ThrowIfFailed(clock.GetPosition(&position, null), "IAudioClock::GetPosition");
        return (ulong)((double)position * sampleRate / frequency);
    }

    /// <summary>The frames of the engine's usual period, which is what a plain shared stream runs at.</summary>
    public static uint SharedPeriod(IAudioClient client, int sampleRate)
    {
        HResult.ThrowIfFailed(Wasapi.GetDevicePeriod(client, out var usual, out _), "IAudioClient::GetDevicePeriod");
        return (uint)Math.Round(usual * (double)sampleRate / 10_000_000d);
    }

    /// <summary>The description of <paramref name="format"/> the device takes in exclusive mode, if it takes it at all.</summary>
    public static bool TryExclusiveFormat(IAudioClient client, AudioFormat format, out Extensible wave)
    {
        var plain = WaveFormatEx.From(format);
        wave = new Extensible
        {
            Format = plain,
            ValidBitsPerSample = plain.BitsPerSample,
            ChannelMask = format.Channels switch
            {
                1 => 0x4,
                2 => 0x3,
                _ => (1u << format.Channels) - 1,
            },
            SubFormat = format.SampleFormat.IsFloat() ? WinGuids.AudioFloat : WinGuids.AudioPcm,
        };
        wave.Format.FormatTag = WaveFormatEx.Extensible;
        wave.Format.Size = 22;

        fixed (Extensible* extensible = &wave)
        {
            if (Wasapi.IsFormatSupported(client, AudioShareMode.Exclusive, &extensible->Format, null) == 0)
            {
                return true;
            }
        }

        // The plain form: the extension is then not read, since Size says there is none.
        wave.Format = plain;
        return Wasapi.IsFormatSupported(client, AudioShareMode.Exclusive, &plain, null) == 0;
    }
}
